using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace GpuEnhancer.Engine;

/// Bytes received so far and the size the download was announced with.
public readonly record struct DownloadProgress(long ReceivedBytes, long TotalBytes);

/// One file to extract: the archive entry whose path ends with EntrySuffix (exactly one must match) goes to TargetName.
public sealed record ArchiveEntry(string EntrySuffix, string TargetName);

public sealed record DownloadSpec(Uri Url, long SizeBytes, string Sha256Hex, IReadOnlyList<ArchiveEntry> Entries);

public static class VerifiedDownload
{
    // A connection that gets no byte for this long (or no response headers) counts as stalled.
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);
    private const int MaxRedirects = 5;
    private const int BufferSize = 81920;

    /// Downloads to "<targetDirectory>.partial", checks size and SHA-256, extracts only the listed entries into a
    /// staging folder and moves it to targetDirectory. Throws EngineException with a clear message on any failure;
    /// OperationCanceledException on cancel. Leaves no partial file or folder behind in either case.
    public static async Task FetchAsync(DownloadSpec spec, string targetDirectory, IProgress<DownloadProgress>? progress,
        CancellationToken cancel, HttpMessageHandler? handler = null, bool allowHttpForTests = false)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);
        ValidateSpec(spec);
        cancel.ThrowIfCancellationRequested();

        string target = Path.GetFullPath(targetDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string parent = Path.GetDirectoryName(target)
            ?? throw new ArgumentException("The target has no parent folder.", nameof(targetDirectory));
        string partial = target + ".partial";
        string staging = target + ".staging-" + Guid.NewGuid().ToString("N");
        string backup = target + ".old-" + Guid.NewGuid().ToString("N");

        try
        {
            Directory.CreateDirectory(parent);
            DeleteFileQuietly(partial);

            // One handle from the first byte written to the last byte extracted, shared with nobody: no other
            // process can change the file between the hash check and the extraction.
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                BufferSize, FileOptions.Asynchronous))
            {
                await DownloadToFileAsync(spec, file, progress, cancel, handler, allowHttpForTests);
                await VerifyHashAsync(spec, file, cancel);

                Directory.CreateDirectory(staging);
                Extract(file, spec.Entries, staging);
            }
            File.Delete(partial);

            // Last chance to cancel: from here the target is replaced.
            cancel.ThrowIfCancellationRequested();
            Replace(staging, target, backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be written, a file in use, a full disk: reported like any other failure.
            throw Failed(ex.Message);
        }
        finally
        {
            DeleteFileQuietly(partial);
            DeleteFolderQuietly(staging);
            DeleteFolderQuietly(backup);
        }
    }

    private static void ValidateSpec(DownloadSpec spec)
    {
        if (!spec.Url.IsAbsoluteUri) throw new ArgumentException("The URL must be absolute.", nameof(spec));
        if (spec.SizeBytes <= 0) throw new ArgumentException("The size must be positive.", nameof(spec));
        if (spec.Sha256Hex.Length != 64 || !spec.Sha256Hex.All(Uri.IsHexDigit))
            throw new ArgumentException("The SHA-256 must be 64 hexadecimal digits.", nameof(spec));
        if (spec.Entries.Count == 0) throw new ArgumentException("No archive entries are listed.", nameof(spec));
        foreach (ArchiveEntry entry in spec.Entries)
        {
            if (string.IsNullOrEmpty(entry.EntrySuffix))
                throw new ArgumentException("An entry suffix is empty.", nameof(spec));
            if (!IsPlainFileName(entry.TargetName))
                throw new ArgumentException($"Target name is not a plain file name: {entry.TargetName}", nameof(spec));
        }
    }

    /// A single file name: no folder separator, no drive, no "..", no invalid character.
    private static bool IsPlainFileName(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && name != "." && name != ".."
        && !name.Contains("..", StringComparison.Ordinal)
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name.IndexOfAny(['\\', '/', ':']) < 0
        && Path.GetFileName(name) == name;

    private static async Task DownloadToFileAsync(DownloadSpec spec, FileStream file, IProgress<DownloadProgress>? progress,
        CancellationToken cancel, HttpMessageHandler? handler, bool allowHttpForTests)
    {
        // Redirects are followed here, not by the handler, so that every hop's scheme is checked.
        using HttpMessageHandler? ownHandler = handler is null ? CreateHandler() : null;
        using var client = new HttpClient(handler ?? ownHandler!, disposeHandler: false)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        try
        {
            using HttpResponseMessage response = await SendFollowingRedirectsAsync(client, spec.Url, allowHttpForTests, cancel);
            if (!response.IsSuccessStatusCode)
                throw new EngineException(EngineText.Format("Err_DownloadFailed", $"HTTP {(int)response.StatusCode}"));

            // A wrong announced size is refused before a byte of the body is read.
            long? announced = response.Content.Headers.ContentLength;
            if (announced is not null && announced.Value != spec.SizeBytes)
                throw new EngineException(EngineText.Get("Err_DownloadWrongSize"));

            await using Stream body = await response.Content.ReadAsStreamAsync(cancel);
            var buffer = new byte[BufferSize];
            long received = 0;
            while (true)
            {
                int read = await ReadChunkAsync(body, buffer, cancel);
                if (read == 0) break;

                received += read;
                // One byte more than the size is a failure: the cap is hard.
                if (received > spec.SizeBytes)
                    throw new EngineException(EngineText.Get("Err_DownloadWrongSize"));

                await file.WriteAsync(buffer.AsMemory(0, read), cancel);
                progress?.Report(new DownloadProgress(received, spec.SizeBytes));
            }

            await file.FlushAsync(cancel);
            if (received != spec.SizeBytes)
                throw new EngineException(EngineText.Get("Err_DownloadWrongSize"));
        }
        catch (IOException ex)
        {
            throw Failed(ex.Message);
        }
    }

    private static HttpClientHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
    };

    /// Sends the request and follows at most MaxRedirects redirects. Every address must be https, except plain http
    /// to the same host as the first address when allowHttpForTests is true.
    private static async Task<HttpResponseMessage> SendFollowingRedirectsAsync(HttpClient client, Uri first,
        bool allowHttpForTests, CancellationToken cancel)
    {
        Uri url = first;
        for (int hop = 0; ; hop++)
        {
            if (!IsAllowed(url, first, allowHttpForTests))
                throw new EngineException(EngineText.Get("Err_DownloadInsecureAddress"));

            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("GpuEnhancer", UserAgentVersion()));

            HttpResponseMessage response = await SendAsync(client, request, cancel);
            if (!IsRedirect(response.StatusCode)) return response;

            Uri? next = response.Headers.Location is null ? null : new Uri(url, response.Headers.Location);
            response.Dispose();
            if (next is null) throw Failed("redirect without a Location header");
            if (hop + 1 > MaxRedirects) throw new EngineException(EngineText.Get("Err_DownloadRedirects"));
            url = next;
        }
    }

    private static bool IsAllowed(Uri url, Uri first, bool allowHttpForTests) =>
        url.Scheme == Uri.UriSchemeHttps
        || (allowHttpForTests && url.Scheme == Uri.UriSchemeHttp
            && string.Equals(url.Host, first.Host, StringComparison.OrdinalIgnoreCase));

    private static bool IsRedirect(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken cancel)
    {
        using var headersTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        headersTimeout.CancelAfter(IdleTimeout);
        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headersTimeout.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancel);
        }
        catch (OperationCanceledException)
        {
            throw Failed("the server did not answer in time");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw Failed(ex.Message);
        }
    }

    /// Reads one piece of the body. A piece that takes longer than IdleTimeout is a stalled connection.
    private static async Task<int> ReadChunkAsync(Stream body, byte[] buffer, CancellationToken cancel)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        idle.CancelAfter(IdleTimeout);
        try
        {
            return await body.ReadAsync(buffer.AsMemory(), idle.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancel);
        }
        catch (OperationCanceledException)
        {
            throw Failed("the connection stalled");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw Failed(ex.Message);
        }
    }

    private static async Task VerifyHashAsync(DownloadSpec spec, FileStream file, CancellationToken cancel)
    {
        file.Position = 0;
        byte[] hash = await SHA256.HashDataAsync(file, cancel);
        if (!Convert.ToHexString(hash).Equals(spec.Sha256Hex, StringComparison.OrdinalIgnoreCase))
            throw new EngineException(EngineText.Get("Err_DownloadWrongHash"));
    }

    /// Extracts the listed entries, each to Path.Combine(stagingFolder, TargetName). The entry's own path is never used.
    private static void Extract(FileStream archive, IReadOnlyList<ArchiveEntry> entries, string stagingFolder)
    {
        archive.Position = 0;
        using ZipArchive zip = OpenArchive(archive);
        foreach (ArchiveEntry wanted in entries)
        {
            ZipArchiveEntry[] matches = zip.Entries
                .Where(e => e.FullName.Replace('\\', '/').EndsWith(wanted.EntrySuffix, StringComparison.Ordinal))
                .ToArray();
            if (matches.Length != 1)
                throw new EngineException(EngineText.Format("Err_DownloadBadArchive", wanted.EntrySuffix));

            string destination = Path.Combine(stagingFolder, wanted.TargetName);
            using Stream source = matches[0].Open();
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            source.CopyTo(output);
        }
    }

    private static ZipArchive OpenArchive(FileStream archive)
    {
        try
        {
            return new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException ex)
        {
            throw Failed("the file is not a valid ZIP archive: " + ex.Message);
        }
    }

    /// Replaces the target folder with the staging folder. An existing target is moved aside first and put back
    /// if the move of the staging folder fails.
    private static void Replace(string staging, string target, string backup)
    {
        bool hadTarget = Directory.Exists(target);
        if (hadTarget) Directory.Move(target, backup);
        try
        {
            Directory.Move(staging, target);
        }
        catch
        {
            if (hadTarget) Directory.Move(backup, target);
            throw;
        }
    }

    private static EngineException Failed(string detail) =>
        new(EngineText.Format("Err_DownloadFailed", detail));

    private static string UserAgentVersion() =>
        (typeof(VerifiedDownload).Assembly.GetName().Version ?? new Version(0, 0, 0)).ToString(3);

    private static void DeleteFileQuietly(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // Left for the next attempt to replace.
        }
        catch (UnauthorizedAccessException)
        {
            // Left for the next attempt to replace.
        }
    }

    private static void DeleteFolderQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // Left for the next attempt to replace.
        }
        catch (UnauthorizedAccessException)
        {
            // Left for the next attempt to replace.
        }
    }
}
