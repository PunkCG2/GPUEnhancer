using System.Globalization;
using System.IO;
using System.Windows.Input;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;

namespace RtxEnhancer.App.ViewModels;

public enum QueueItemState { Probing, Queued, Processing, Done, Failed, Cancelled, Unsupported }

// One row of the queue: the rules of the former single-file view model (options, size, FPS, codec, format,
// compression, preview), applied to one file, plus the row's state, output name and result.
// Every field is guarded by the queue's gate (QueueHost.Gate). Methods marked "caller holds the gate" are only
// called by the queue, inside that lock.
public sealed partial class QueueItemViewModel : ObservableObject
{
    public const double MaxPreviewFraction = 0.15;
    public const double DefaultPreviewSeconds = 5.0;
    private const double RepeatWarningShare = 0.10;
    private const int DefaultQuality = 3;
    private const int DefaultEncodeQuality = 80;
    private const int DefaultImageQuality = 90;
    private const int DefaultAudioBitrateKbps = 192;
    public const int DefaultMixIntensity = 50;
    public const int DefaultHdrContrast = 100;
    public const int DefaultHdrSaturation = 100;
    public const int DefaultHdrMiddleGray = 50;
    public const int DefaultHdrMaxNits = 1000;
    private static readonly char[] ForbiddenNameChars =
        Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\' }).ToArray();

    private static readonly string[] QualityKeys =
        ["Option_QualityLow", "Option_QualityMedium", "Option_QualityHigh", "Option_QualityMax"];

    private static readonly string[] QualityTipKeys =
        ["Option_QualityLowTip", "Option_QualityMediumTip", "Option_QualityHighTip", "Option_QualityMaxTip"];

    private readonly QueueHost _host;
    private readonly string _inputPath;

    // Every text of the row comes from the queue's localizer, read when it is needed.
    private Localizer L => _host.Localizer;

    private readonly OptionViewModel<ScaleChoice> _scale2x;
    private readonly OptionViewModel<ScaleChoice> _scaleExact;
    private readonly OptionViewModel<int?> _fpsOriginal;
    private readonly OptionViewModel<CodecChoice> _codecHevc;
    private readonly OptionViewModel<CodecChoice> _codecH264;
    private readonly OptionViewModel<CodecChoice> _codecAv1;
    private readonly OptionViewModel<AudioChoice> _audioOriginal;
    private readonly OptionViewModel<AudioChoice> _audioAac;
    private readonly OptionViewModel<AudioChoice> _audioNone;
    private readonly OptionViewModel<int> _audioBitrateDefault;
    private readonly OptionViewModel<ImageFormatChoice> _formatSame;
    private readonly OptionViewModel<int> _qualityDefault;
    private readonly OptionViewModel<MethodChoice> _methodVsr;
    private readonly OptionViewModel<MethodChoice> _methodGenerative;
    private readonly OptionViewModel<MethodChoice> _methodMixed;

    private readonly RelayCommand _previewCommand;
    private readonly RelayCommand _resetNameCommand;
    private readonly RelayCommand _presetCommand;
    private readonly RelayCommand _requeueCommand;

    private MediaInfo? _media;
    private QueueItemState _state = QueueItemState.Probing;
    private string? _errorText;        // raw text written by the service: kept as it was
    private string? _errorKey;         // text of the app: read in the current language
    private string? _errorDetail;      // technical detail of the service
    private string? _resultPath;
    private IReadOnlyList<string> _serviceNotices = Array.Empty<string>();
    private bool _repeatWarning;
    private double _progressFraction;
    private bool _progressKnown;
    private bool _adjustedNotice;
    private bool _selected;
    private bool _stopped;
    private string _outputName = string.Empty;
    private bool _outputNameEdited;

    private OptionViewModel<ScaleChoice> _selectedScale;
    private bool _cleanImage = true;
    private OptionViewModel<int> _selectedQuality;
    private OptionViewModel<int?> _selectedFps;
    private OptionViewModel<CodecChoice> _selectedCodec;
    private OptionViewModel<ImageFormatChoice> _selectedFormat;
    private OptionViewModel<MethodChoice> _selectedMethod;
    private int _encodeQuality = DefaultEncodeQuality;
    private int _mixIntensity = DefaultMixIntensity;
    private bool _hdr;
    private int _hdrContrast = DefaultHdrContrast;
    private int _hdrSaturation = DefaultHdrSaturation;
    private int _hdrMiddleGray = DefaultHdrMiddleGray;
    private int _hdrMaxNits = DefaultHdrMaxNits;
    private int _imageQuality = DefaultImageQuality;
    private bool _lossless;
    private OptionViewModel<AudioChoice> _selectedAudio;
    private OptionViewModel<int> _selectedAudioBitrate;
    // The codec choices offered now: AV1 is in it only while the service has it (see SyncCodecOptions).
    private IReadOnlyList<OptionViewModel<CodecChoice>> _codecOptions;
    private string _exactWidthText = string.Empty;
    private string _exactHeightText = string.Empty;

    private (int Width, int Height)? _size;
    private string _outputSizeText = string.Empty;
    private bool _outputSizeIsError;

    private double _cursorSeconds;
    private PreviewResult? _preview;
    private string? _previewErrorText;
    private bool _isPreviewBusy;
    private double _dividerPosition = 0.5;
    private long _previewGeneration;
    private CancellationTokenSource? _previewCts;
    private CancellationTokenSource? _debounceCts;

    // Created in the Probing state; the probe finishes it as Queued or Unsupported.
    internal QueueItemViewModel(QueueHost host, string inputPath)
        : base(host.Context)
    {
        _host = host;
        _inputPath = inputPath;

        var scale = new List<OptionViewModel<ScaleChoice>>();
        foreach (double factor in new[] { 1.0, 1.5, 2.0, 3.0, 4.0 })
        {
            scale.Add(new OptionViewModel<ScaleChoice>(new ScaleChoice(ScaleKind.Factor, factor),
                () => L.Format("Option_Factor", factor)));
        }
        _scaleExact = new OptionViewModel<ScaleChoice>(new ScaleChoice(ScaleKind.Exact), () => L["Option_Exact"]);
        // No "no scaling" choice here: it is the 1x choice with "Limpiar imagen" unticked (see CleanImage).
        scale.Add(_scaleExact);
        ScaleOptions = scale;
        _scale2x = scale.Single(o => o.Value.Kind == ScaleKind.Factor && o.Value.Factor == 2);

        var quality = new List<OptionViewModel<int>>();
        for (int level = 1; level <= 4; level++)
        {
            int index = level - 1;
            quality.Add(new OptionViewModel<int>(level, () => L[QualityKeys[index]], () => L[QualityTipKeys[index]]));
        }
        QualityOptions = quality;
        _qualityDefault = quality.Single(o => o.Value == DefaultQuality);

        _fpsOriginal = new OptionViewModel<int?>(null, () => L["Option_OriginalFps"]);
        FpsOptions = new List<OptionViewModel<int?>>
        {
            _fpsOriginal,
            new(60, "60"),
            new(120, "120"),
        };

        _codecHevc = new OptionViewModel<CodecChoice>(CodecChoice.Hevc, () => L["Option_Hevc"], () => L["Option_HevcTip"]);
        _codecH264 = new OptionViewModel<CodecChoice>(CodecChoice.H264, () => L["Option_H264"], () => L["Option_H264Tip"]);
        _codecAv1 = new OptionViewModel<CodecChoice>(CodecChoice.Av1, () => L["Option_Av1"], () => L["Option_Av1Tip"]);
        _codecOptions = new List<OptionViewModel<CodecChoice>> { _codecHevc, _codecH264 };

        _audioOriginal = new OptionViewModel<AudioChoice>(AudioChoice.Original, () => L["Option_AudioOriginal"],
            () => L["Option_AudioOriginalTip"]);
        _audioAac = new OptionViewModel<AudioChoice>(AudioChoice.Aac, () => L["Option_AudioAac"]);
        _audioNone = new OptionViewModel<AudioChoice>(AudioChoice.None, () => L["Option_AudioNone"]);
        AudioOptions = new List<OptionViewModel<AudioChoice>> { _audioOriginal, _audioAac, _audioNone };

        var bitrates = new List<OptionViewModel<int>>();
        foreach (int kbps in new[] { 96, 128, 160, 192, 256, 320 })
        {
            bitrates.Add(new OptionViewModel<int>(kbps, () => L.Format("Option_Kbps", kbps)));
        }
        AudioBitrateOptions = bitrates;
        _audioBitrateDefault = bitrates.Single(o => o.Value == DefaultAudioBitrateKbps);

        _formatSame = new OptionViewModel<ImageFormatChoice>(ImageFormatChoice.Same, () => L["Option_SameFormat"]);
        FormatOptions = new List<OptionViewModel<ImageFormatChoice>>
        {
            _formatSame,
            new(ImageFormatChoice.Png, "PNG"),
            new(ImageFormatChoice.Jpg, "JPG"),
            new(ImageFormatChoice.WebP, "WebP"),
        };

        // VSR is the default. Generative is an optional model, enabled only when the service has it. Mixed blends both.
        _methodVsr = new OptionViewModel<MethodChoice>(MethodChoice.Vsr, () => L["Option_MethodVsr"], () => MethodTip);
        _methodGenerative = new OptionViewModel<MethodChoice>(MethodChoice.Generative, () => L["Option_MethodGenerative"], () => MethodTip);
        _methodMixed = new OptionViewModel<MethodChoice>(MethodChoice.Mixed, () => L["Option_MethodMixed"], () => MethodTip);
        MethodOptions = new List<OptionViewModel<MethodChoice>> { _methodVsr, _methodGenerative, _methodMixed };

        _selectedScale = _scale2x;
        _selectedQuality = _qualityDefault;
        _selectedFps = _fpsOriginal;
        _selectedCodec = _codecHevc;
        _selectedFormat = _formatSame;
        _selectedMethod = _methodVsr;
        _selectedAudio = _audioOriginal;
        _selectedAudioBitrate = _audioBitrateDefault;

        _previewCommand = new RelayCommand(_ => _ = StartPreviewAsync(null), _ => CanGeneratePreview);
        _resetNameCommand = new RelayCommand(_ => ResetOutputName(), _ => CanResetOutputName);
        _presetCommand = new RelayCommand(p => ApplyPreset(p as string), _ => CanApplyPreset);
        _requeueCommand = new RelayCommand(_ => Requeue(), _ => CanRequeue);

        PresetCommand = _presetCommand;
        GeneratePreviewCommand = _previewCommand;
        ResetOutputNameCommand = _resetNameCommand;
        RequeueCommand = _requeueCommand;

        lock (_host.Gate)
        {
            Refresh();
        }
        ProbeTask = ProbeAsync();
    }

    // Completes when the probe has finished (the row is Queued or Unsupported by then). A probe again (Reprobe) replaces it.
    internal Task ProbeTask { get; private set; }

    // ---------- Row identity and state ----------

    public string InputPath => _inputPath;

    public string DisplayName => Path.GetFileName(_inputPath);

    public MediaInfo? Media
    {
        get
        {
            lock (_host.Gate)
            {
                return _media;
            }
        }
    }

    public bool IsImage => _media?.Kind == MediaKind.Image;

    public bool IsVideo => _media?.Kind == MediaKind.Video;

    // Icon of the row (Segoe Fluent Icons): a video camera, a picture, or a blank page while the kind is not known.
    public string KindGlyph => _media?.Kind switch
    {
        MediaKind.Video => "\uE714",
        MediaKind.Image => "\uEB9F",
        _ => "\uE7C3",
    };

    public QueueItemState State
    {
        get
        {
            lock (_host.Gate)
            {
                return _state;
            }
        }
    }

    public string StateText
    {
        get
        {
            lock (_host.Gate)
            {
                return _state switch
                {
                    QueueItemState.Probing => L["Msg_Analyzing"],
                    QueueItemState.Queued => L["State_Queued"],
                    QueueItemState.Processing => _progressKnown
                        ? L.Format("State_ProcessingPercent", (int)Math.Floor(_progressFraction * 100))
                        : L["State_Processing"],
                    QueueItemState.Done => L["State_Done"],
                    QueueItemState.Failed => L["State_Failed"],
                    QueueItemState.Cancelled => L["State_Cancelled"],
                    _ => L["State_Unsupported"],
                };
            }
        }
    }

    // Icon of the state (Segoe Fluent Icons), shown beside its text.
    public string StateGlyph
    {
        get
        {
            lock (_host.Gate)
            {
                return _state switch
                {
                    QueueItemState.Probing => "\uE721",      // search
                    QueueItemState.Queued => "\uE823",       // clock
                    QueueItemState.Processing => "\uE768",   // play
                    QueueItemState.Done => "\uE73E",         // check mark
                    QueueItemState.Failed => "\uEA39",       // error badge
                    QueueItemState.Cancelled => "\uE711",    // cancel
                    _ => "\uE7BA",                           // warning
                };
            }
        }
    }

    public string? ErrorText
    {
        get
        {
            lock (_host.Gate)
            {
                return CurrentErrorText();
            }
        }
    }

    // Technical detail of the last failure, when the service gave one: shown on a line of its own.
    public string? ErrorDetail
    {
        get
        {
            lock (_host.Gate)
            {
                return _errorDetail;
            }
        }
    }

    public string SummaryText
    {
        get
        {
            lock (_host.Gate)
            {
                return ComputeSummary();
            }
        }
    }

    public double ProgressFraction => _progressFraction;

    // Options and the output name can change only while the row is Queued.
    public bool IsEditable => _state == QueueItemState.Queued;

    // Set when "Aplicar a todos" had to adapt a setting of this row; cleared when the row is selected.
    public bool AdjustedNotice => _adjustedNotice;

    public string? ResultPath => _resultPath;

    // Notices of the last successful run (audio re-encoded, fluidity warning...). The service's notices stay as the
    // service wrote them; the fluidity warning is the app's own and is read in the current language.
    public IReadOnlyList<string> Notices
    {
        get
        {
            lock (_host.Gate)
            {
                return _repeatWarning
                    ? _serviceNotices.Append(L["Msg_FluidityWarning"]).ToArray()
                    : _serviceNotices;
            }
        }
    }

    public string? InvalidReason
    {
        get
        {
            lock (_host.Gate)
            {
                return ValidationReason();
            }
        }
    }

    public bool IsValid => InvalidReason is null;

    public ICommand RequeueCommand { get; }

    // ---------- Output name ----------

    // File name only. Follows the options until the user edits it.
    public string OutputName
    {
        get => _outputName;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable)
                {
                    return;
                }
                _outputName = value ?? string.Empty;
                _outputNameEdited = true;
                Refresh();
            }
        }
    }

    public bool OutputNameEdited => _outputNameEdited;

    public ICommand ResetOutputNameCommand { get; }

    // ---------- Helpers ----------

    private static bool RepeatWarning(ProcessResult result) =>
        result.InterpolatedFrames > 0 && result.RepeatedFrames > result.InterpolatedFrames * RepeatWarningShare;

    private static string FormatClock(TimeSpan time) =>
        time.TotalHours >= 1
            ? $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes:00}:{time.Seconds:00}";

    private static bool TryParsePositive(string text, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;

    private static int LinkedSide(int known, int knownSource, int otherSource)
    {
        long linked = Math.Max(1, (long)Math.Round((double)known * otherSource / knownSource, MidpointRounding.AwayFromZero));
        return (int)Math.Min(int.MaxValue, linked);
    }
}
