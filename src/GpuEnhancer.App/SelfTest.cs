using System.IO;
using System.Globalization;
using GpuEnhancer.App.Logic;
using GpuEnhancer.App.Services;
using GpuEnhancer.App.ViewModels;

namespace GpuEnhancer.App;

// Command-line check of the batch below the window: no window, no Explorer, no saved settings.
//   GpuEnhancer.exe --selftest --out <carpeta> <entrada> [<entrada>...] [--fps 60|120] [--scale 1|1.5|2|3|4|none] [--method vsr|generative|mixed] [--intensity 10|20|...|90] [--hdr [--hdr-contrast 0-200] [--hdr-saturation 0-200] [--hdr-middle-gray 10-100] [--hdr-max-nits 400-2000]] [--lang es|en|pt-BR]
// The options are set on the first row of each kind (image, video) and copied with "Aplicar a todos". The HDR options
// are set on the video rows only.
//   GpuEnhancer.exe --selftest --edit --out <carpeta> <video> [--lang es|en|pt-BR]
// The Edit tab with one fixed edit (trim 2-6 s, slow section 3-4 s at 2x with CPU frames, crop 9:16, volume 50 %,
// pitch-kept slow audio). The file goes to <carpeta>. Batch options are a usage error with --edit.
// One line per file on stdout: "Listo: <salida>" or "Error: <archivo>: <motivo>" (in the language of --lang; Spanish by default).
// Exit code 0 when every file is ready; 1 when any failed; 2 for a usage error.
public static class SelfTest
{
    private const int ExitOk = 0;
    private const int ExitFailure = 1;
    private const int ExitUsage = 2;
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan PreviewDebounce = TimeSpan.FromMilliseconds(300);

    // Intensity: null when --intensity is not given (the rows keep their default, 50).
    // Hdr: null when --hdr is not given; otherwise the four settings (the defaults unless given).
    private sealed record Options(string Out, IReadOnlyList<string> Inputs, int? Fps, string Scale, string Method,
        AppLanguage Language, int? Intensity, HdrChoice? Hdr);

    // --edit: one video and the output folder only.
    private sealed record EditOptions(string Out, string Input, AppLanguage Language);

    // createService is the seam of the tests: the real service is used when it is not given.
    public static async Task<int> RunAsync(IReadOnlyList<string> args, Func<Localizer, IEnhancerService>? createService = null)
    {
        // The language of the usage message is the one of --lang when it is valid, else Spanish.
        var usageLocalizer = new Localizer(LanguageArgument(args) ?? AppLanguage.Es);
        if (args.Contains("--edit", StringComparer.Ordinal))
        {
            if (!TryParseEdit(args, out EditOptions? edit))
            {
                Console.Error.WriteLine(usageLocalizer["Msg_SelfUsage"]);
                return ExitUsage;
            }

            try
            {
                return await RunEditAsync(edit!, createService).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return Fail(usageLocalizer, ex.Message);
            }
        }

        if (!TryParse(args, out Options? options))
        {
            Console.Error.WriteLine(usageLocalizer["Msg_SelfUsage"]);
            return ExitUsage;
        }

        try
        {
            return await RunBatchAsync(options!, createService).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return Fail(usageLocalizer, ex.Message);
        }
    }

    private static async Task<int> RunBatchAsync(Options options, Func<Localizer, IEnhancerService>? createService)
    {
        // The window's texts are not shown here: the localizer is forced to the language of --lang (never saved).
        var localizer = new Localizer(options.Language);

        // Created on a thread without a synchronization context, as the view model is used without a window.
        IEnhancerService service = createService?.Invoke(localizer) ?? new EnhancerService(localizer);
        await using var queue = new QueueViewModel(service, new OutputPlannerAdapter(localizer),
            new MemorySettingsStore(), new SilentShell(localizer), PreviewDebounce, localizer,
            CultureInfo.InvariantCulture, options.Language);

        queue.BatchFolder = options.Out;
        if (queue.BatchFolderError is { } folderError)
        {
            return Fail(localizer, folderError);
        }

        // The command line never downloads: a missing ffmpeg is reported below as the reason it cannot process.
        await queue.InitializeAsync(downloadMissingFfmpeg: false).ConfigureAwait(false);
        if (queue.StartupError is { } startupError)
        {
            return Fail(localizer, startupError);
        }

        string[] missing = options.Inputs.Where(path => !File.Exists(path) && !Directory.Exists(path)).ToArray();
        foreach (string path in missing)
        {
            Console.WriteLine(localizer.Format("Msg_SelfMissing", path));
        }
        await queue.AddAsync(options.Inputs.Except(missing).ToArray()).ConfigureAwait(false);

        if (!ApplyOptions(queue, options, localizer, out string? optionError))
        {
            return Fail(localizer, optionError ?? localizer["Msg_SelfOptionsFailed"]);
        }

        if (queue.CannotProcessReason is { } reason)
        {
            PrintRows(queue, localizer);
            return Fail(localizer, reason);
        }

        queue.ProcessCommand.Execute(null);
        await WaitUntilAsync(() => !queue.IsBusy).ConfigureAwait(false);

        bool allReady = PrintRows(queue, localizer) && missing.Length == 0;
        if (queue.MessageText is { Length: > 0 } message)
        {
            Console.WriteLine(message);
        }
        return allReady ? ExitOk : ExitFailure;
    }

    // Opens the video, makes the fixed edit and exports it to the output folder. Runs without a GPU gate of the queue.
    private static async Task<int> RunEditAsync(EditOptions options, Func<Localizer, IEnhancerService>? createService)
    {
        var localizer = new Localizer(options.Language);
        await using IEnhancerService service = createService?.Invoke(localizer) ?? new EnhancerService(localizer);

        // Same startup as the batch, without a download: a missing ffmpeg is the reason it cannot run.
        StartupInfo startup = await service.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
        if (startup.FfmpegMissing)
        {
            return Fail(localizer, localizer["Header_FfmpegMissing"]);
        }

        Directory.CreateDirectory(options.Out);
        // No frames are shown and the export is never blocked by a queue: the gate is the command line's own.
        var editor = new EditorViewModel(service, new GpuWorkGate(), localizer, () => false,
            (_, _) => Task.FromResult(string.Empty), _ => true, TimeSpan.Zero)
        {
            OutputFolder = options.Out,
        };

        await editor.OpenAsync([options.Input]).ConfigureAwait(false);
        if (editor.Timeline is not { } timeline)
        {
            return Fail(localizer, editor.ErrorText ?? editor.NoticeText ?? localizer["Msg_SelfOptionsFailed"]);
        }

        // The fixed edit: trim 2-6 s, then one slow section 3-4 s at 2x with CPU frames.
        timeline.MarkIn = TimeSpan.FromSeconds(2);
        timeline.MarkOut = TimeSpan.FromSeconds(6);
        bool edited = timeline.Trim();
        timeline.MarkIn = TimeSpan.FromSeconds(3);
        timeline.MarkOut = TimeSpan.FromSeconds(4);
        edited &= timeline.AddSlow(2);
        if (!edited)
        {
            return Fail(localizer, localizer["Msg_SelfOptionsFailed"]);
        }

        // Crop, volume and slow audio: refused without an audio track (the volume and the slow audio are then not set).
        editor.CropPreset = CropPreset.R9x16;
        editor.Volume = 50;
        editor.SlowAudio = SlowAudioChoice.Pitch;
        if (editor.CropPreset != CropPreset.R9x16 || editor.Volume != 50 || editor.SlowAudio != SlowAudioChoice.Pitch)
        {
            return Fail(localizer, localizer["Msg_SelfOptionsFailed"]);
        }

        if (!editor.ExportCommand.CanExecute(null))
        {
            return Fail(localizer, editor.ExportBlockReason ?? localizer["Msg_SelfOptionsFailed"]);
        }

        editor.ExportCommand.Execute(null);
        await WaitUntilAsync(() => !editor.IsExporting).ConfigureAwait(false);

        if (editor.OutputPath is { Length: > 0 } output)
        {
            Console.WriteLine(localizer.Format("Msg_SelfReady", output));
            return ExitOk;
        }
        return Fail(localizer, editor.ErrorText ?? localizer["Msg_SelfEditFailed"]);
    }

    // The command line of --edit: --out <carpeta> and exactly one input, plus --lang. Anything else is a usage error.
    private static bool TryParseEdit(IReadOnlyList<string> args, out EditOptions? options)
    {
        options = null;
        string? outFolder = null;
        var inputs = new List<string>();
        AppLanguage language = AppLanguage.Es;

        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            switch (a)
            {
                case "--selftest":
                case "--edit":
                    break;
                case "--out":
                    if (i + 1 >= args.Count || outFolder is not null || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        return false;
                    }
                    outFolder = args[++i];
                    break;
                case "--lang":
                    if (i + 1 >= args.Count || LanguageDetector.Parse(args[i + 1]) is not { } parsedLanguage)
                    {
                        return false;
                    }
                    language = parsedLanguage;
                    i++;
                    break;
                default:
                    // Every other option (--fps, --scale, --hdr...) belongs to the batch: a usage error here.
                    if (a.StartsWith("--", StringComparison.Ordinal))
                    {
                        return false;
                    }
                    inputs.Add(a);
                    break;
            }
        }

        if (outFolder is null || inputs.Count != 1)
        {
            return false;
        }
        options = new EditOptions(Path.GetFullPath(outFolder), Path.GetFullPath(inputs[0]), language);
        return true;
    }

    // Sets the options on the first row of each kind and copies them to the rows of that kind.
    private static bool ApplyOptions(QueueViewModel queue, Options options, Localizer localizer, out string? error)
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

            // The frame rate first: unticked 1x is only enabled when frames are added.
            if (kind == MediaKind.Video && options.Fps is { } fps)
            {
                OptionViewModel<int?> fpsOption = source.FpsOptions.Single(o => o.Value == fps);
                if (!fpsOption.IsEnabled)
                {
                    error = fpsOption.DisabledReason ?? localizer["Msg_SelfFpsUnavailable"];
                    return false;
                }
                source.SelectedFps = fpsOption;
            }

            // The method before the scale: the scale choices depend on it (generative does not need VSR).
            MethodChoice? method = options.Method switch
            {
                "vsr" => MethodChoice.Vsr,
                "generative" => MethodChoice.Generative,
                "mixed" => MethodChoice.Mixed,
                _ => null,
            };
            if (method is null)
            {
                // An unknown value is not an option that can be applied: the generic message.
                return false;
            }
            OptionViewModel<MethodChoice> methodOption = source.MethodOptions.Single(o => o.Value == method.Value);
            if (!methodOption.IsEnabled)
            {
                error = methodOption.DisabledReason ?? localizer["Msg_SelfOptionsFailed"];
                return false;
            }
            source.SelectedMethod = methodOption;
            // The intensity is read by the mixed method only; the row carries it for every method, as the default does.
            source.MixIntensity = options.Intensity ?? QueueItemViewModel.DefaultMixIntensity;

            OptionViewModel<ScaleChoice>? scale = ScaleOption(source, options.Scale, localizer, out error);
            if (scale is null)
            {
                return false;
            }
            source.SelectedScale = scale;
            // "none" is 1x with "Limpiar imagen" unticked. The row ignores it for an image or another scale.
            source.CleanImage = options.Scale != "none";

            // HDR is a video option: the row takes it and its four settings; the engine checks the ranges.
            if (kind == MediaKind.Video && options.Hdr is { } hdr)
            {
                source.Hdr = true;
                // The row refuses the conversion when the service does not offer it: the row says why.
                if (!source.Hdr)
                {
                    error = source.HdrDisabledReason ?? localizer["Msg_SelfOptionsFailed"];
                    return false;
                }
                source.HdrContrast = hdr.Contrast;
                source.HdrSaturation = hdr.Saturation;
                source.HdrMiddleGray = hdr.MiddleGray;
                source.HdrMaxNits = hdr.MaxNits;
                // The row snaps a setting to its step. A value that changed is not the one that was asked for.
                if (source.HdrContrast != hdr.Contrast || source.HdrSaturation != hdr.Saturation
                    || source.HdrMiddleGray != hdr.MiddleGray || source.HdrMaxNits != hdr.MaxNits)
                {
                    error = localizer["Msg_SelfOptionsFailed"];
                    return false;
                }
            }

            if (rows.Length > 1 && queue.ApplyToAllCommand.CanExecute(null))
            {
                queue.ApplyToAllCommand.Execute(null);
            }
        }
        return true;
    }

    private static OptionViewModel<ScaleChoice>? ScaleOption(QueueItemViewModel row, string scale, Localizer localizer,
        out string? error)
    {
        error = null;
        // "none" is 1x. Unticked, it does not use VSR, so a missing VSR does not block it.
        bool unticked = scale == "none";
        OptionViewModel<ScaleChoice> option = row.ScaleOptions.Single(o => o.Value.Kind == ScaleKind.Factor
            && o.Value.Factor == (unticked ? 1 : double.Parse(scale, CultureInfo.InvariantCulture)));
        if (!unticked && !option.IsEnabled)
        {
            error = option.DisabledReason ?? localizer["Msg_SelfScaleUnavailable"];
            return null;
        }
        return option;
    }

    // One line per row. Returns true when every row is Done.
    private static bool PrintRows(QueueViewModel queue, Localizer localizer)
    {
        bool allReady = true;
        foreach (QueueItemViewModel row in queue.Items)
        {
            if (row.State == QueueItemState.Done && row.ResultPath is { } output)
            {
                Console.WriteLine(localizer.Format("Msg_SelfReady", output));
            }
            else
            {
                allReady = false;
                Console.WriteLine(localizer.Format("Msg_SelfRowError", row.DisplayName, row.ErrorText ?? row.StateText));
                if (row.ErrorDetail is { Length: > 0 } detail)
                {
                    Console.WriteLine(detail);
                }
            }
        }
        return allReady;
    }

    // The value of --lang when it is valid ("es", "en", "pt-BR"); null otherwise.
    private static AppLanguage? LanguageArgument(IReadOnlyList<string> args)
    {
        int index = args.ToList().IndexOf("--lang");
        return index >= 0 && index + 1 < args.Count ? LanguageDetector.Parse(args[index + 1]) : null;
    }

    private static bool TryParse(IReadOnlyList<string> args, out Options? options)
    {
        options = null;
        string? outFolder = null;
        var inputs = new List<string>();
        int? fps = null;
        string scale = "2";
        string method = "vsr";
        int? intensity = null;
        AppLanguage language = AppLanguage.Es;
        bool hdrOn = false;
        int hdrContrast = 100;
        int hdrSaturation = 100;
        int hdrMiddleGray = 50;
        int hdrMaxNits = 1000;
        var hdrSettingsSeen = new List<string>();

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
                case "--method":
                    if (i + 1 >= args.Count)
                    {
                        return false;
                    }
                    // Checked when the options are applied: an unknown value fails there.
                    method = args[++i];
                    break;
                case "--intensity":
                    // 10, 20, ..., 90 only, as in the console. Without --method mixed it is refused after the loop.
                    if (i + 1 >= args.Count || !int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int parsedIntensity)
                        || parsedIntensity < 10 || parsedIntensity > 90 || parsedIntensity % 10 != 0)
                    {
                        return false;
                    }
                    intensity = parsedIntensity;
                    i++;
                    break;
                case "--lang":
                    if (i + 1 >= args.Count || LanguageDetector.Parse(args[i + 1]) is not { } parsedLanguage)
                    {
                        return false;
                    }
                    language = parsedLanguage;
                    i++;
                    break;
                case "--hdr":
                    hdrOn = true;
                    break;
                case "--hdr-contrast":
                    hdrSettingsSeen.Add(a);
                    if (!TryIntValue(args, ref i, 0, 200, out hdrContrast)) return false;
                    break;
                case "--hdr-saturation":
                    hdrSettingsSeen.Add(a);
                    if (!TryIntValue(args, ref i, 0, 200, out hdrSaturation)) return false;
                    break;
                case "--hdr-middle-gray":
                    hdrSettingsSeen.Add(a);
                    if (!TryIntValue(args, ref i, 10, 100, out hdrMiddleGray)) return false;
                    break;
                case "--hdr-max-nits":
                    hdrSettingsSeen.Add(a);
                    if (!TryIntValue(args, ref i, 400, 2000, out hdrMaxNits)) return false;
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
        // The intensity belongs to the mixed method: it is a usage error with any other method.
        if (intensity is not null && method != "mixed")
        {
            return false;
        }
        // The HDR settings need --hdr: a usage error without it.
        if (!hdrOn && hdrSettingsSeen.Count > 0)
        {
            return false;
        }
        HdrChoice? hdr = hdrOn ? new HdrChoice(hdrContrast, hdrSaturation, hdrMiddleGray, hdrMaxNits) : null;
        options = new Options(Path.GetFullPath(outFolder), inputs.Select(Path.GetFullPath).ToArray(), fps, scale, method, language,
            intensity, hdr);
        return true;
    }

    // The integer after the option at args[i], within min..max (NumberStyles.None: digits only). Moves i past it.
    private static bool TryIntValue(IReadOnlyList<string> args, ref int i, int min, int max, out int value)
    {
        value = 0;
        if (i + 1 >= args.Count || !int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out value)
            || value < min || value > max)
        {
            return false;
        }
        i++;
        return true;
    }

    private static async Task WaitUntilAsync(Func<bool> done)
    {
        while (!done())
        {
            await Task.Delay(Poll).ConfigureAwait(false);
        }
    }

    private static int Fail(Localizer localizer, string message)
    {
        Console.Error.WriteLine(localizer.Format("Msg_SelfError", message));
        return ExitFailure;
    }
}
