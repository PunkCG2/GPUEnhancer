using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class VerifiedDownloadTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rtxenh-dl-" + Guid.NewGuid().ToString("N"));
    private readonly string _target;

    public VerifiedDownloadTests()
    {
        Directory.CreateDirectory(_root);
        _target = Path.Combine(_root, "ffmpeg");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Leftover handles are not a test failure.
        }
    }

    // What the real archive looks like: a top folder, the three wanted entries and some others.
    private static readonly ArchiveEntry[] Wanted =
    [
        new("/bin/ffmpeg.exe", "ffmpeg.exe"),
        new("/bin/ffprobe.exe", "ffprobe.exe"),
        new("/LICENSE", "LICENSE.txt"),
    ];

    private static byte[] GoodZip() => MakeZip(
        ("pkg/bin/ffmpeg.exe", "FFMPEG-BYTES"),
        ("pkg/bin/ffprobe.exe", "FFPROBE-BYTES"),
        ("pkg/LICENSE", "LICENSE-TEXT"),
        ("pkg/doc/readme.txt", "not wanted"));

    private static byte[] MakeZip(params (string Name, string Text)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string text) in entries)
            {
                ZipArchiveEntry entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
        }
        return memory.ToArray();
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static DownloadSpec SpecFor(Uri url, byte[] zip, params ArchiveEntry[] entries) =>
        new(url, zip.Length, Sha256(zip), entries);

    /// Serves the zip with a given fault. Each fault breaks one rule the downloader must enforce.
    private enum Fault { None, LengthHeaderDiffers, BodyLongerThanAnnounced, BodyCutShort, ConnectionClosedMidway, NotFound }

    private static Func<HttpListenerContext, Task> Serve(byte[] zip, Fault fault) => async context =>
    {
        HttpListenerResponse response = context.Response;
        switch (fault)
        {
            case Fault.None:
                response.ContentLength64 = zip.Length;
                await response.OutputStream.WriteAsync(zip);
                break;
            case Fault.LengthHeaderDiffers:
                response.ContentLength64 = zip.Length + 7;
                await response.OutputStream.WriteAsync(zip);
                break;
            case Fault.BodyLongerThanAnnounced:
                response.SendChunked = true;
                await response.OutputStream.WriteAsync(zip);
                await response.OutputStream.WriteAsync(new byte[10]);
                break;
            case Fault.BodyCutShort:
                response.SendChunked = true;
                await response.OutputStream.WriteAsync(zip.AsMemory(0, zip.Length / 2));
                break;
            case Fault.ConnectionClosedMidway:
                response.ContentLength64 = zip.Length;
                await response.OutputStream.WriteAsync(zip.AsMemory(0, zip.Length / 2));
                await response.OutputStream.FlushAsync();
                response.Abort();
                break;
            case Fault.NotFound:
                response.StatusCode = 404;
                break;
        }
    };

    private Task FetchAsync(DownloadSpec spec, IProgress<DownloadProgress>? progress = null,
        CancellationToken cancel = default, HttpMessageHandler? handler = null, bool allowHttp = true) =>
        VerifiedDownload.FetchAsync(spec, _target, progress, cancel, handler, allowHttpForTests: allowHttp);

    /// Nothing of a failed download may remain: no target, no .partial, no staging or backup folder.
    private void AssertNoLeftovers()
    {
        Assert.False(Directory.Exists(_target));
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task Good_download_extracts_only_the_listed_files()
    {
        byte[] zip = GoodZip();
        using var server = new DownloadTestServer(Serve(zip, Fault.None));
        var progress = new List<DownloadProgress>();

        await FetchAsync(SpecFor(server.Url(), zip, Wanted), new Progress<DownloadProgress>(progress.Add));

        Assert.Equal(new[] { "LICENSE.txt", "ffmpeg.exe", "ffprobe.exe" },
            Directory.GetFiles(_target).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal("FFMPEG-BYTES", File.ReadAllText(Path.Combine(_target, "ffmpeg.exe")));
        Assert.Equal("LICENSE-TEXT", File.ReadAllText(Path.Combine(_target, "LICENSE.txt")));
        Assert.Equal(new[] { "ffmpeg" }, Directory.GetFileSystemEntries(_root).Select(Path.GetFileName));
        Assert.Equal(zip.Length, progress.Last().ReceivedBytes);
    }

    [Fact]
    public async Task Redirect_to_the_same_host_is_followed()
    {
        byte[] zip = GoodZip();
        using var server = new DownloadTestServer(async context =>
        {
            if (context.Request.Url?.AbsolutePath == "/start")
            {
                context.Response.StatusCode = 302;
                context.Response.AddHeader("Location", "/file.zip");
                return;
            }
            await Serve(zip, Fault.None)(context);
        });

        await FetchAsync(SpecFor(server.Url("start"), zip, Wanted));

        Assert.True(File.Exists(Path.Combine(_target, "ffmpeg.exe")));
    }

    [Fact]
    public async Task Wrong_hash_fails_and_nothing_is_left()
    {
        byte[] zip = GoodZip();
        using var server = new DownloadTestServer(Serve(zip, Fault.None));
        DownloadSpec spec = new(server.Url(), zip.Length, new string('0', 64), Wanted);

        await Assert.ThrowsAsync<EngineException>(() => FetchAsync(spec));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Content_length_different_from_size_fails_before_the_body()
    {
        byte[] zip = GoodZip();
        using var server = new DownloadTestServer(Serve(zip, Fault.LengthHeaderDiffers));

        await Assert.ThrowsAsync<EngineException>(() => FetchAsync(SpecFor(server.Url(), zip, Wanted)));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Body_longer_than_announced_fails_at_the_cap()
    {
        byte[] zip = GoodZip();
        using var server = new DownloadTestServer(Serve(zip, Fault.BodyLongerThanAnnounced));

        await Assert.ThrowsAsync<EngineException>(() => FetchAsync(SpecFor(server.Url(), zip, Wanted)));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Body_cut_short_fails()
    {
        byte[] zip = GoodZip();
        using var server = new DownloadTestServer(Serve(zip, Fault.BodyCutShort));

        await Assert.ThrowsAsync<EngineException>(() => FetchAsync(SpecFor(server.Url(), zip, Wanted)));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Connection_closed_midway_fails()
    {
        byte[] zip = GoodZip();
        using var server = new DownloadTestServer(Serve(zip, Fault.ConnectionClosedMidway));

        await Assert.ThrowsAsync<EngineException>(() => FetchAsync(SpecFor(server.Url(), zip, Wanted)));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Not_found_fails()
    {
        byte[] zip = GoodZip();
        using var server = new DownloadTestServer(Serve(zip, Fault.NotFound));

        await Assert.ThrowsAsync<EngineException>(() => FetchAsync(SpecFor(server.Url(), zip, Wanted)));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Redirect_to_another_scheme_fails()
    {
        byte[] zip = GoodZip();
        using var server = new DownloadTestServer(context =>
        {
            context.Response.StatusCode = 302;
            context.Response.AddHeader("Location", "ftp://127.0.0.1/file.zip");
            return Task.CompletedTask;
        });

        await Assert.ThrowsAsync<EngineException>(() => FetchAsync(SpecFor(server.Url(), zip, Wanted)));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Https_redirect_to_http_is_refused()
    {
        // A scripted handler stands in for the HTTPS host: the request never leaves this process.
        byte[] zip = GoodZip();
        var handler = new ScriptedHandler(request => new HttpResponseMessage(HttpStatusCode.Redirect)
        {
            RequestMessage = request,
            Headers = { Location = new Uri("http://127.0.0.1:9/file.zip") },
        });
        var spec = new DownloadSpec(new Uri("https://downloads.invalid/file.zip"), zip.Length, Sha256(zip), Wanted);

        await Assert.ThrowsAsync<EngineException>(() => FetchAsync(spec, handler: handler, allowHttp: false));
        Assert.Equal(1, handler.Requests);
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Plain_http_spec_is_refused_without_the_test_switch()
    {
        byte[] zip = GoodZip();
        var handler = new ScriptedHandler(request => new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request });
        var spec = new DownloadSpec(new Uri("http://127.0.0.1:9/file.zip"), zip.Length, Sha256(zip), Wanted);

        await Assert.ThrowsAsync<EngineException>(() => FetchAsync(spec, handler: handler, allowHttp: false));
        Assert.Equal(0, handler.Requests);
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Cancel_mid_download_throws_and_leaves_nothing()
    {
        byte[] zip = GoodZip();
        using var server = new DownloadTestServer(async context =>
        {
            context.Response.SendChunked = true;
            await context.Response.OutputStream.WriteAsync(zip.AsMemory(0, 16));
            await context.Response.OutputStream.FlushAsync();
            await Task.Delay(TimeSpan.FromSeconds(30)); // Stalls until the client gives up.
        });
        using var cancel = new CancellationTokenSource();
        var firstChunk = new TaskCompletionSource();
        var progress = new Progress<DownloadProgress>(p =>
        {
            if (p.ReceivedBytes > 0) firstChunk.TrySetResult();
        });

        Task fetch = FetchAsync(SpecFor(server.Url(), zip, Wanted), progress, cancel.Token);
        await firstChunk.Task.WaitAsync(TimeSpan.FromSeconds(20));
        cancel.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => fetch);
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Archive_with_escaping_entries_writes_only_the_wanted_targets()
    {
        byte[] zip = MakeZip(
            ("pkg/bin/ffmpeg.exe", "FFMPEG-BYTES"),
            ("pkg/bin/ffprobe.exe", "FFPROBE-BYTES"),
            ("pkg/LICENSE", "LICENSE-TEXT"),
            ("..\\evil.exe", "EVIL"),
            ("..\\..\\evil.exe", "EVIL"),
            ("C:\\evil.exe", "EVIL"),
            ("pkg/../../evil.exe", "EVIL"));
        using var server = new DownloadTestServer(Serve(zip, Fault.None));

        await FetchAsync(SpecFor(server.Url(), zip, Wanted));

        Assert.Equal(3, Directory.GetFiles(_target).Length);
        Assert.Empty(Directory.GetFiles(_root, "evil.exe", SearchOption.AllDirectories));
        Assert.Equal(new[] { "ffmpeg" }, Directory.GetFileSystemEntries(_root).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Entry_path_is_never_used_as_destination()
    {
        byte[] zip = MakeZip(("..\\..\\escape\\ffmpeg.exe", "X"), ("pkg/bin/ffmpeg.exe", "FFMPEG-BYTES"));
        using var server = new DownloadTestServer(Serve(zip, Fault.None));
        var entries = new[] { new ArchiveEntry("/bin/ffmpeg.exe", "ffmpeg.exe") };

        await FetchAsync(SpecFor(server.Url(), zip, entries));

        Assert.Equal(new[] { "ffmpeg.exe" }, Directory.GetFiles(_target).Select(Path.GetFileName));
        Assert.Equal("FFMPEG-BYTES", File.ReadAllText(Path.Combine(_target, "ffmpeg.exe")));
    }

    [Fact]
    public async Task Suffix_without_a_match_fails()
    {
        byte[] zip = GoodZip();
        using var server = new DownloadTestServer(Serve(zip, Fault.None));
        var entries = new[] { new ArchiveEntry("/bin/missing.exe", "missing.exe") };

        await Assert.ThrowsAsync<EngineException>(() => FetchAsync(SpecFor(server.Url(), zip, entries)));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Suffix_with_two_matches_fails()
    {
        byte[] zip = MakeZip(("a/bin/ffmpeg.exe", "A"), ("b/bin/ffmpeg.exe", "B"));
        using var server = new DownloadTestServer(Serve(zip, Fault.None));
        var entries = new[] { new ArchiveEntry("/bin/ffmpeg.exe", "ffmpeg.exe") };

        await Assert.ThrowsAsync<EngineException>(() => FetchAsync(SpecFor(server.Url(), zip, entries)));
        AssertNoLeftovers();
    }

    [Theory]
    [InlineData("..\\evil.exe")]
    [InlineData("sub\\ffmpeg.exe")]
    [InlineData("sub/ffmpeg.exe")]
    [InlineData("C:evil.exe")]
    [InlineData("..")]
    public async Task Target_name_must_be_a_plain_file_name(string targetName)
    {
        byte[] zip = GoodZip();
        var entries = new[] { new ArchiveEntry("/bin/ffmpeg.exe", targetName) };

        await Assert.ThrowsAnyAsync<ArgumentException>(() => FetchAsync(SpecFor(new Uri("http://127.0.0.1:9/x"), zip, entries)));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Existing_target_is_replaced_only_after_success()
    {
        Directory.CreateDirectory(_target);
        File.WriteAllText(Path.Combine(_target, "old.txt"), "old");
        byte[] zip = GoodZip();

        using (var bad = new DownloadTestServer(Serve(zip, Fault.NotFound)))
        {
            await Assert.ThrowsAsync<EngineException>(() => FetchAsync(SpecFor(bad.Url(), zip, Wanted)));
        }
        Assert.True(File.Exists(Path.Combine(_target, "old.txt")));
        Assert.Equal(new[] { "ffmpeg" }, Directory.GetFileSystemEntries(_root).Select(Path.GetFileName));

        using (var good = new DownloadTestServer(Serve(zip, Fault.None)))
        {
            await FetchAsync(SpecFor(good.Url(), zip, Wanted));
        }
        Assert.False(File.Exists(Path.Combine(_target, "old.txt")));
        Assert.True(File.Exists(Path.Combine(_target, "ffmpeg.exe")));
        Assert.Equal(new[] { "ffmpeg" }, Directory.GetFileSystemEntries(_root).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Second_fetch_after_a_failure_works()
    {
        byte[] zip = GoodZip();
        using (var broken = new DownloadTestServer(Serve(zip, Fault.BodyCutShort)))
        {
            await Assert.ThrowsAsync<EngineException>(() => FetchAsync(SpecFor(broken.Url(), zip, Wanted)));
        }
        AssertNoLeftovers();

        using var server = new DownloadTestServer(Serve(zip, Fault.None));
        await FetchAsync(SpecFor(server.Url(), zip, Wanted));

        Assert.True(File.Exists(Path.Combine(_target, "ffmpeg.exe")));
    }

    /// Answers each request with the response a delegate builds, and counts the requests it got.
    private sealed class ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(answer(request));
        }
    }
}
