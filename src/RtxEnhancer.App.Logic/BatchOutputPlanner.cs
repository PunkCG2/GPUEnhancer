namespace RtxEnhancer.App.Logic;

public enum OutputKind
{
    Image,
    Video,
}

/// <summary>
/// Plans output paths inside a batch folder: one subfolder per kind, unique names, never an input file.
/// File system access is injected so the rules can be tested without the disk.
/// </summary>
public sealed class BatchOutputPlanner
{
    public const string ImageFolder = "Img";
    public const string VideoFolder = "Video";

    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, bool> _directoryExists;
    private readonly Func<string, bool> _canWrite;
    private readonly Localizer? _localizer;

    // The reasons returned by ValidateBatchFolder follow the localizer's language; without one they are Spanish.
    public BatchOutputPlanner(Func<string, bool> fileExists, Func<string, bool> directoryExists,
        Func<string, bool> canWrite, Localizer? localizer = null)
    {
        _localizer = localizer;
        _fileExists = fileExists ?? throw new ArgumentNullException(nameof(fileExists));
        _directoryExists = directoryExists ?? throw new ArgumentNullException(nameof(directoryExists));
        _canWrite = canWrite ?? throw new ArgumentNullException(nameof(canWrite));
    }

    private string T(string key) => _localizer is null ? Localizer.GetFor(AppLanguage.Es, key) : _localizer[key];

    public static string SubfolderFor(OutputKind kind) => kind switch
    {
        OutputKind.Image => ImageFolder,
        OutputKind.Video => VideoFolder,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>Null when the batch folder can be used; otherwise the reason, in Spanish.</summary>
    public string? ValidateBatchFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return T("Err_BatchFolderEmpty");
        }

        if (folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0
            || folder.IndexOfAny(['?', '*']) >= 0
            || !Path.IsPathRooted(folder))
        {
            return T("Err_BatchFolderInvalidPath");
        }

        string full;
        try
        {
            full = Path.GetFullPath(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return T("Err_BatchFolderInvalidPath");
        }

        if (_directoryExists(full))
        {
            return _canWrite(full) ? null : T("Err_BatchFolderNoWrite");
        }

        if (_fileExists(full))
        {
            return T("Err_BatchFolderIsFile");
        }

        // Missing folder: it will be created when processing, so the nearest existing ancestor must be writable.
        for (string? parent = Path.GetDirectoryName(full); parent is not null; parent = Path.GetDirectoryName(parent))
        {
            if (_directoryExists(parent))
            {
                return _canWrite(parent)
                    ? null
                    : T("Err_BatchFolderParentNoWrite");
            }
        }

        return T("Err_BatchFolderCannotCreate");
    }

    /// <summary>
    /// Full path <c>batchFolder\Img|Video\fileName</c> that is free on disk, not in <paramref name="reserved"/>
    /// and not an input path. Appends " (2)", " (3)"... before the extension when needed.
    /// </summary>
    public string Resolve(string batchFolder, OutputKind kind, string fileName,
        IReadOnlyCollection<string> reserved, IReadOnlyCollection<string> inputPaths)
    {
        ArgumentNullException.ThrowIfNull(reserved);
        ArgumentNullException.ThrowIfNull(inputPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(batchFolder);
        ValidateFileName(fileName);

        string directory = Path.Combine(batchFolder, SubfolderFor(kind));
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);

        var taken = new HashSet<string>(reserved.Select(NormalizePath), StringComparer.OrdinalIgnoreCase);
        taken.UnionWith(inputPaths.Select(NormalizePath));

        for (int n = 1; ; n++)
        {
            string candidateName = n == 1 ? fileName : $"{stem} ({n}){extension}";
            string candidate = NormalizePath(Path.Combine(directory, candidateName));

            if (taken.Contains(candidate) || _fileExists(candidate) || _directoryExists(candidate))
            {
                continue;
            }

            return candidate;
        }
    }

    private static void ValidateFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("The output file name is empty.", nameof(fileName));
        }

        if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("The output file name contains a path separator or an invalid character.",
                nameof(fileName));
        }

        if (string.IsNullOrEmpty(Path.GetFileNameWithoutExtension(fileName)))
        {
            throw new ArgumentException("The output file name has no base name.", nameof(fileName));
        }
    }

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }
}
