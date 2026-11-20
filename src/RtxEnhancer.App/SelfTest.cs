using System.IO;
using System.Globalization;
using RtxEnhancer.App.Services;
using RtxEnhancer.App.ViewModels;

namespace RtxEnhancer.App;

// Command-line check of the batch below the window: no window, no Explorer, no saved settings.
//   RtxEnhancer.exe --selftest --out <carpeta> <entrada> [<entrada>...] [--fps 60|120] [--scale 1|1.5|2|3|4|none]
// The options are set on the first row of each kind (image, video) and copied with "Aplicar a todos".
// One line per file on stdout: "Listo: <salida>" or "Error: <archivo>: <motivo>".
// Exit code 0 when every file is ready; 1 when any failed; 2 for a usage error.
internal static class SelfTest
{
    private const int ExitOk = 0;
    private const int ExitFailure = 1;
    private const int ExitUsage = 2;
    private const string Usage =
        "Uso: RtxEnhancer.exe --selftest --out <carpeta> <entrada> [<entrada>...] [--fps 60|120] [--scale 1|1.5|2|3|4|none]";
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan PreviewDebounce = TimeSpan.FromMilliseconds(300);

    private sealed record Options(string Out, IReadOnlyList<string> Inputs, int? Fps, string Scale);

    public static async Task<int> RunAsync(IReadOnlyList<string> args)
    {
        if (!TryParse(args, out Options? options))
        {
            Console.Error.WriteLine(Usage);
            return ExitUsage;
        }

        try
        {
            return await RunBatchAsync(options!).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    private static async Task<int> RunBatchAsync(Options options)
    {
        // Created on a thread without a synchronization context, as the view model is used without a window.
        await using var queue = new QueueViewModel(new EnhancerService(), new OutputPlannerAdapter(),
            new MemorySettingsStore(), new SilentShell(), PreviewDebounce);

        queue.BatchFolder = options.Out;
        if (queue.BatchFolderError is { } folderError)
        {
            return Fail(folderError);
        }

        await queue.InitializeAsync().ConfigureAwait(false);
        if (queue.StartupError is { } startupError)
        {
            return Fail(startupError);
        }

        string[] missing = options.Inputs.Where(path => !File.Exists(path) && !Directory.Exists(path)).ToArray();
        foreach (string path in missing)
        {
            Console.WriteLine($"Error: {path}: no existe el archivo.");
        }
        await queue.AddAsync(options.Inputs.Except(missing).ToArray()).ConfigureAwait(false);

        if (!ApplyOptions(queue, options, out string? optionError))
        {
            return Fail(optionError ?? "No se pudieron aplicar las opciones.");
        }

        if (queue.CannotProcessReason is { } reason)
        {
            PrintRows(queue);
            return Fail(reason);
        }

        queue.ProcessCommand.Execute(null);
        await WaitUntilAsync(() => !queue.IsBusy).ConfigureAwait(false);

        bool allReady = PrintRows(queue) && missing.Length == 0;
        if (queue.MessageText is { Length: > 0 } message)
        {
            Console.WriteLine(message);
        }
        return allReady ? ExitOk : ExitFailure;
    }

    // Sets the options on the first row of each kind and copies them to the rows of that kind.
    private static bool ApplyOptions(QueueViewModel queue, Options options, out string? error)
    {
        error = null;
        foreach (MediaKind kind in new[] { MediaKind.Image, MediaKind.Video })
        {
            QueueItemViewModel[] rows = queue.Items.Where(row => row.Media?.Kind == kind).ToArray();
            if (rows.Length == 0)
            {
                continue;
            }

            QueueItemViewModel source = rows[0];
            queue.Selected = source;

            // The frame rate first: "Sin escalar" is only enabled when frames are added.
            if (kind == MediaKind.Video && options.Fps is { } fps)
            {
                OptionViewModel<int?> fpsOption = source.FpsOptions.Single(o => o.Value == fps);
                if (!fpsOption.IsEnabled)
                {
                    error = fpsOption.DisabledReason ?? "Esos fotogramas por segundo no están disponibles.";
                    return false;
                }
                source.SelectedFps = fpsOption;
            }

            OptionViewModel<ScaleChoice>? scale = ScaleOption(source, options.Scale, out error);
            if (scale is null)
            {
                return false;
            }
            source.SelectedScale = scale;

            if (rows.Length > 1 && queue.ApplyToAllCommand.CanExecute(null))
            {
                queue.ApplyToAllCommand.Execute(null);
            }
        }
        return true;
    }

    private static OptionViewModel<ScaleChoice>? ScaleOption(QueueItemViewModel row, string scale, out string? error)
    {
        error = null;
        OptionViewModel<ScaleChoice> option = scale == "none"
            ? row.ScaleOptions.Single(o => o.Value.Kind == ScaleKind.None)
            : row.ScaleOptions.Single(o => o.Value.Kind == ScaleKind.Factor
                                           && o.Value.Factor == double.Parse(scale, CultureInfo.InvariantCulture));
        if (!option.IsEnabled)
        {
            error = option.DisabledReason ?? "Esa escala no está disponible.";
            return null;
        }
        return option;
    }

    // One line per row. Returns true when every row is Done.
    private static bool PrintRows(QueueViewModel queue)
    {
        bool allReady = true;
        foreach (QueueItemViewModel row in queue.Items)
        {
            if (row.State == QueueItemState.Done && row.ResultPath is { } output)
            {
                Console.WriteLine("Listo: " + output);
            }
            else
            {
                allReady = false;
                Console.WriteLine($"Error: {row.DisplayName}: {row.ErrorText ?? row.StateText}");
            }
        }
        return allReady;
    }

    private static bool TryParse(IReadOnlyList<string> args, out Options? options)
    {
        options = null;
        string? outFolder = null;
        var inputs = new List<string>();
        int? fps = null;
        string scale = "2";

        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            switch (a)
            {
                case "--selftest":
                    break;
                case "--out":
                    if (i + 1 >= args.Count || outFolder is not null || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        return false;
                    }
                    outFolder = args[++i];
                    break;
                case "--fps":
                    if (i + 1 >= args.Count || !int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out int parsedFps)
                        || (parsedFps != 60 && parsedFps != 120))
                    {
                        return false;
                    }
                    fps = parsedFps;
                    break;
                case "--scale":
                    if (i + 1 >= args.Count)
                    {
                        return false;
                    }
                    scale = args[++i];
                    if (scale != "none" && !(scale is "1" or "1.5" or "2" or "3" or "4"))
                    {
                        return false;
                    }
                    break;
                default:
                    if (a.StartsWith("--", StringComparison.Ordinal))
                    {
                        return false;
                    }
                    inputs.Add(a);
                    break;
            }
        }

        if (outFolder is null || inputs.Count == 0)
        {
            return false;
        }
        options = new Options(Path.GetFullPath(outFolder), inputs.Select(Path.GetFullPath).ToArray(), fps, scale);
        return true;
    }

    private static async Task WaitUntilAsync(Func<bool> done)
    {
        while (!done())
        {
            await Task.Delay(Poll).ConfigureAwait(false);
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine("Error: " + message);
        return ExitFailure;
    }
}
