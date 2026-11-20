using System.Globalization;
using System.IO;
using System.Windows.Input;
using RtxEnhancer.App.Services;

namespace RtxEnhancer.App.ViewModels;

public enum QueueItemState { Probing, Queued, Processing, Done, Failed, Cancelled, Unsupported }

// One row of the queue: the rules of the former single-file view model (options, size, FPS, codec, format,
// compression, preview), applied to one file, plus the row's state, output name and result.
// Every field is guarded by the queue's gate (QueueHost.Gate). Methods marked "caller holds the gate" are only
// called by the queue, inside that lock.
public sealed class QueueItemViewModel : ObservableObject
{
    public const double MaxPreviewFraction = 0.15;
    public const double DefaultPreviewSeconds = 5.0;
    private const int H264MaxSide = 4096;
    private const double RepeatWarningShare = 0.10;
    private const int DefaultQuality = 3;
    private const int DefaultCompression = 92;
    private static readonly char[] ForbiddenNameChars =
        Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\' }).ToArray();

    private readonly QueueHost _host;
    private readonly string _inputPath;

    private readonly OptionViewModel<ScaleChoice> _scale2x;
    private readonly OptionViewModel<ScaleChoice> _scaleExact;
    private readonly OptionViewModel<ScaleChoice> _scaleNone;
    private readonly OptionViewModel<int?> _fpsOriginal;
    private readonly OptionViewModel<CodecChoice> _codecHevc;
    private readonly OptionViewModel<CodecChoice> _codecH264;
    private readonly OptionViewModel<ImageFormatChoice> _formatSame;
    private readonly OptionViewModel<int> _qualityDefault;

    private readonly RelayCommand _previewCommand;
    private readonly RelayCommand _resetNameCommand;
    private readonly RelayCommand _presetCommand;
    private readonly RelayCommand _requeueCommand;

    private MediaInfo? _media;
    private QueueItemState _state = QueueItemState.Probing;
    private string? _errorText;
    private string? _resultPath;
    private IReadOnlyList<string> _notices = Array.Empty<string>();
    private double _progressFraction;
    private bool _progressKnown;
    private bool _adjustedNotice;
    private bool _selected;
    private bool _stopped;
    private string _outputName = string.Empty;
    private bool _outputNameEdited;

    private OptionViewModel<ScaleChoice> _selectedScale;
    private OptionViewModel<int> _selectedQuality;
    private OptionViewModel<int?> _selectedFps;
    private OptionViewModel<CodecChoice> _selectedCodec;
    private OptionViewModel<ImageFormatChoice> _selectedFormat;
    private int _compression = DefaultCompression;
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
            scale.Add(new OptionViewModel<ScaleChoice>(new ScaleChoice(ScaleKind.Factor, factor), UiText.FactorLabel(factor)));
        }
        _scaleExact = new OptionViewModel<ScaleChoice>(new ScaleChoice(ScaleKind.Exact), UiText.ExactLabel);
        _scaleNone = new OptionViewModel<ScaleChoice>(new ScaleChoice(ScaleKind.None), UiText.NoScaleLabel);
        scale.Add(_scaleExact);
        scale.Add(_scaleNone);
        ScaleOptions = scale;
        _scale2x = scale.Single(o => o.Value.Kind == ScaleKind.Factor && o.Value.Factor == 2);

        var quality = new List<OptionViewModel<int>>();
        for (int level = 1; level <= 4; level++)
        {
            quality.Add(new OptionViewModel<int>(level, UiText.QualityLabels[level - 1]));
        }
        QualityOptions = quality;
        _qualityDefault = quality.Single(o => o.Value == DefaultQuality);

        _fpsOriginal = new OptionViewModel<int?>(null, UiText.OriginalFpsLabel);
        FpsOptions = new List<OptionViewModel<int?>>
        {
            _fpsOriginal,
            new(60, "60"),
            new(120, "120"),
        };

        _codecHevc = new OptionViewModel<CodecChoice>(CodecChoice.Hevc, UiText.HevcLabel);
        _codecH264 = new OptionViewModel<CodecChoice>(CodecChoice.H264, UiText.H264Label);
        CodecOptions = new List<OptionViewModel<CodecChoice>> { _codecHevc, _codecH264 };

        _formatSame = new OptionViewModel<ImageFormatChoice>(ImageFormatChoice.Same, UiText.SameFormatLabel);
        FormatOptions = new List<OptionViewModel<ImageFormatChoice>>
        {
            _formatSame,
            new(ImageFormatChoice.Png, "PNG"),
            new(ImageFormatChoice.Jpg, "JPG"),
            new(ImageFormatChoice.WebP, "WebP"),
        };

        _selectedScale = _scale2x;
        _selectedQuality = _qualityDefault;
        _selectedFps = _fpsOriginal;
        _selectedCodec = _codecHevc;
        _selectedFormat = _formatSame;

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

    // Completes when the probe has finished (the row is Queued or Unsupported by then).
    internal Task ProbeTask { get; }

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
                    QueueItemState.Probing => UiText.Analyzing,
                    QueueItemState.Queued => UiText.StateQueued,
                    QueueItemState.Processing => _progressKnown
                        ? UiText.ProcessingPercent((int)Math.Floor(_progressFraction * 100))
                        : UiText.Processing,
                    QueueItemState.Done => UiText.StateDone,
                    QueueItemState.Failed => UiText.StateFailed,
                    QueueItemState.Cancelled => UiText.StateCancelled,
                    _ => UiText.StateUnsupported,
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
                return _errorText;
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

    // Notices of the last successful run (audio re-encoded, fluidity warning...).
    public IReadOnlyList<string> Notices => _notices;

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

    // ---------- Options ----------

    public IReadOnlyList<OptionViewModel<ScaleChoice>> ScaleOptions { get; }

    public OptionViewModel<ScaleChoice> SelectedScale
    {
        get => _selectedScale;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable || ReferenceEquals(_selectedScale, value))
                {
                    return;
                }
                _selectedScale = value;
                OptionChanged(affectsPreview: true);
            }
        }
    }

    public bool IsExactScale => _selectedScale.Value.Kind == ScaleKind.Exact;

    public string ExactWidthText
    {
        get => _exactWidthText;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable)
                {
                    return;
                }
                _exactWidthText = value ?? string.Empty;
                // Link the height to the width with the source aspect ratio (only when the width is valid).
                if (_media is { } media && TryParsePositive(_exactWidthText, out int width))
                {
                    _exactHeightText = LinkedSide(width, media.Width, media.Height).ToString(CultureInfo.InvariantCulture);
                }
                OptionChanged(affectsPreview: IsExactScale);
            }
        }
    }

    public string ExactHeightText
    {
        get => _exactHeightText;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable)
                {
                    return;
                }
                _exactHeightText = value ?? string.Empty;
                if (_media is { } media && TryParsePositive(_exactHeightText, out int height))
                {
                    _exactWidthText = LinkedSide(height, media.Height, media.Width).ToString(CultureInfo.InvariantCulture);
                }
                OptionChanged(affectsPreview: IsExactScale);
            }
        }
    }

    public ICommand PresetCommand { get; }

    public string OutputSizeText => _outputSizeText;

    public bool OutputSizeIsError => _outputSizeIsError;

    public IReadOnlyList<OptionViewModel<int>> QualityOptions { get; }

    public OptionViewModel<int> SelectedQuality
    {
        get => _selectedQuality;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable || ReferenceEquals(_selectedQuality, value))
                {
                    return;
                }
                _selectedQuality = value;
                OptionChanged(affectsPreview: true);
            }
        }
    }

    public bool IsQualityEnabled => _selectedScale.Value.Kind != ScaleKind.None;

    public IReadOnlyList<OptionViewModel<int?>> FpsOptions { get; }

    public OptionViewModel<int?> SelectedFps
    {
        get => _selectedFps;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable || ReferenceEquals(_selectedFps, value))
                {
                    return;
                }
                _selectedFps = value;
                // "Sin escalar" only makes sense when frames are added; without them it reverts to 2x.
                if (value.Value is null && _selectedScale.Value.Kind == ScaleKind.None)
                {
                    _selectedScale = _scale2x;
                }
                OptionChanged(affectsPreview: true);
            }
        }
    }

    public IReadOnlyList<OptionViewModel<CodecChoice>> CodecOptions { get; }

    public OptionViewModel<CodecChoice> SelectedCodec
    {
        get => _selectedCodec;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable || ReferenceEquals(_selectedCodec, value))
                {
                    return;
                }
                _selectedCodec = value;
                OptionChanged(affectsPreview: false);
            }
        }
    }

    public IReadOnlyList<OptionViewModel<ImageFormatChoice>> FormatOptions { get; }

    public OptionViewModel<ImageFormatChoice> SelectedFormat
    {
        get => _selectedFormat;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable || ReferenceEquals(_selectedFormat, value))
                {
                    return;
                }
                _selectedFormat = value;
                OptionChanged(affectsPreview: false);
            }
        }
    }

    public bool IsCompressionVisible
    {
        get
        {
            if (!IsImage)
            {
                return false;
            }
            var format = EffectiveImageFormat();
            return format is ImageFormatChoice.Jpg or ImageFormatChoice.WebP;
        }
    }

    public int Compression
    {
        get => _compression;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable)
                {
                    return;
                }
                _compression = value;
                OptionChanged(affectsPreview: false);
            }
        }
    }

    public string? AlphaWarning =>
        _media is { Kind: MediaKind.Image, HasAlpha: true } && EffectiveImageFormat() == ImageFormatChoice.Jpg
            ? UiText.AlphaWarning
            : null;

    public string FileInfoText
    {
        get
        {
            var media = _media;
            if (media is null)
            {
                return string.Empty;
            }
            string name = Path.GetFileName(media.Path);
            string size = $"{media.Width}×{media.Height}";
            if (media.Kind == MediaKind.Image)
            {
                var parts = new List<string> { name, size, media.FormatName };
                if (media.HasAlpha)
                {
                    parts.Add(UiText.WithAlpha);
                }
                return string.Join(" · ", parts);
            }

            string fps = FormatFps(media.Fps) + (media.IsVariableFps ? " " + UiText.VariableFps : string.Empty);
            string audio = media.AudioCodec is { } codec ? "audio " + codec : UiText.NoAudio;
            return string.Join(" · ", name, size, fps + " fps", media.FormatName, audio);
        }
    }

    // ---------- Preview ----------

    public double DurationSeconds => _media?.Duration.TotalSeconds ?? 0;

    public double CursorSeconds
    {
        get => _cursorSeconds;
        set
        {
            lock (_host.Gate)
            {
                double max = Math.Max(0, DurationSeconds);
                double clamped = Math.Clamp(value, 0, max);
                if (clamped == _cursorSeconds)
                {
                    return;
                }
                _cursorSeconds = clamped;
                if (IsVideo)
                {
                    InvalidatePreview();
                }
                Refresh();
            }
        }
    }

    public string CursorText
    {
        get
        {
            if (!IsVideo)
            {
                return string.Empty;
            }
            return $"{FormatClock(TimeSpan.FromSeconds(Math.Floor(_cursorSeconds)))} / {FormatClock(_media!.Duration)}";
        }
    }

    public string PreviewLimitText
    {
        get
        {
            if (!IsVideo)
            {
                return string.Empty;
            }
            double seconds = Math.Min(DefaultPreviewSeconds, MaxPreviewFraction * DurationSeconds);
            return UiText.PreviewLimit(seconds, (int)Math.Round(MaxPreviewFraction * 100));
        }
    }

    public ICommand GeneratePreviewCommand { get; }

    public bool IsPreviewBusy => _isPreviewBusy;

    public PreviewResult? Preview => _preview;

    // Why a preview cannot be generated now, or null. Shown next to the preview button.
    public string? PreviewBlockReason
    {
        get
        {
            lock (_host.Gate)
            {
                return PreviewBlockReasonNow();
            }
        }
    }

    public string? PreviewErrorText => _previewErrorText;

    public double DividerPosition
    {
        get => _dividerPosition;
        set => SetProperty(ref _dividerPosition, Math.Clamp(value, 0, 1));
    }

    // ---------- Queue operations (caller holds the gate) ----------

    // Probes the file. The row becomes Queued (media known, options set) or Unsupported (with the reason).
    private async Task ProbeAsync()
    {
        MediaInfo? info = null;
        string? error = null;
        try
        {
            info = await _host.Service.ProbeAsync(_inputPath, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        lock (_host.Gate)
        {
            if (info is not null)
            {
                ApplyMedia(info);
            }
            else
            {
                _state = QueueItemState.Unsupported;
                _errorText = error ?? UiText.NotSupported;
                Refresh();
            }
        }
    }

    // Caller holds the gate.
    internal void RefreshState() => Refresh();

    // Caller holds the gate. Selection drives the automatic image preview and clears the adaptation notice.
    internal void SetSelected(bool selected)
    {
        if (_selected == selected)
        {
            return;
        }
        _selected = selected;
        if (selected)
        {
            _adjustedNotice = false;
            OnPropertyChanged(nameof(AdjustedNotice));
            if (IsImage && _preview is null)
            {
                ScheduleImagePreview();
            }
        }
        else
        {
            // The preview of a row that is no longer selected is not generated any more, but it is kept.
            CancelDebounce();
            CancelPreview();
        }
    }

    // Caller holds the gate. The row leaves the queue or the queue is disposed: nothing of it may publish again.
    internal void Stop()
    {
        _stopped = true;
        _selected = false;
        CancelDebounce();
        CancelPreview();
    }

    // Caller holds the gate. Copies the options of the source row, adapting what is not allowed here
    // (in this order: FPS, "Sin escalar" with Original FPS, scale, H.264). Returns true when anything was adapted.
    internal bool ApplySettingsFrom(QueueItemViewModel source)
    {
        bool video = IsVideo;
        _selectedScale = ScaleOptions.Single(o => o.Value == source._selectedScale.Value);
        _exactWidthText = source._exactWidthText;
        _exactHeightText = source._exactHeightText;
        _selectedQuality = QualityOptions.Single(o => o.Value == source._selectedQuality.Value);
        _compression = source._compression;
        if (video)
        {
            _selectedFps = FpsOptions.Single(o => o.Value == source._selectedFps.Value);
            _selectedCodec = CodecOptions.Single(o => o.Value == source._selectedCodec.Value);
        }
        else
        {
            _selectedFormat = FormatOptions.Single(o => o.Value == source._selectedFormat.Value);
        }
        bool wantsH264 = video && source._selectedCodec.Value == CodecChoice.H264;

        bool adapted = false;
        Refresh();

        // 1. FPS that the source of this row already reaches: Original.
        if (video && _selectedFps.Value is not null && !_selectedFps.IsEnabled)
        {
            _selectedFps = _fpsOriginal;
            adapted = true;
            Refresh();
        }

        // 2. "Sin escalar" needs added frames: with Original FPS it becomes 2x.
        if (_selectedScale.Value.Kind == ScaleKind.None && _selectedFps.Value is null)
        {
            _selectedScale = _scale2x;
            adapted = true;
            Refresh();
        }

        // 3. Factor or exact size not allowed here: the largest allowed factor.
        if (_selectedScale.Value.Kind != ScaleKind.None && (!_selectedScale.IsEnabled || _outputSizeIsError))
        {
            OptionViewModel<ScaleChoice>? fallback = new[] { 4.0, 3.0, 2.0, 1.5, 1.0 }
                .Select(f => ScaleOptions.Single(o => o.Value.Kind == ScaleKind.Factor && o.Value.Factor == f))
                .FirstOrDefault(o => o.IsEnabled);
            if (fallback is not null)
            {
                _selectedScale = fallback;
                adapted = true;
                Refresh();
            }
        }

        // 4. H.264 not allowed for the output size: HEVC (Refresh has already switched it).
        if (wantsH264 && _selectedCodec.Value == CodecChoice.Hevc)
        {
            adapted = true;
        }

        _adjustedNotice = adapted;
        Refresh();
        return adapted;
    }

    // Caller holds the gate. Starts this row: the planned output path is fixed here.
    internal JobRequest StartProcessing(string outputPath)
    {
        if (_state != QueueItemState.Queued || _media is null)
        {
            throw new InvalidOperationException("La fila no está en cola.");
        }
        if (CurrentScaleChoice() is not { } scale)
        {
            throw new InvalidOperationException(UiText.ExactInvalid);
        }
        _state = QueueItemState.Processing;
        _progressFraction = 0;
        _progressKnown = false;
        _errorText = null;
        _notices = Array.Empty<string>();
        var request = BuildRequest(scale, outputPath);
        Refresh();
        return request;
    }

    // Caller holds the gate.
    internal void ReportProgress(ProgressInfo info)
    {
        if (_state != QueueItemState.Processing)
        {
            return;
        }
        _progressKnown = true;
        double fraction = info.Total > 0 ? (double)info.Done / info.Total : 0;
        SetProperty(ref _progressFraction, fraction, nameof(ProgressFraction));
        OnPropertyChanged(nameof(StateText));
    }

    // Caller holds the gate.
    internal void CompleteProcessing(ProcessResult result)
    {
        _state = QueueItemState.Done;
        _resultPath = result.OutputPath;
        _notices = result.Notices.Concat(RepeatWarning(result)).ToArray();
        _progressFraction = 0;
        _progressKnown = false;
        Refresh();
    }

    // Caller holds the gate.
    internal void FailProcessing(string message)
    {
        _state = QueueItemState.Failed;
        _errorText = message;
        _progressFraction = 0;
        _progressKnown = false;
        Refresh();
    }

    // Caller holds the gate.
    internal void CancelProcessing()
    {
        _state = QueueItemState.Cancelled;
        _progressFraction = 0;
        _progressKnown = false;
        Refresh();
    }

    // Caller holds the gate. Stops the previews of the row before a run, which is the only consumer of the GPU.
    internal void CancelPreviewForRun()
    {
        CancelDebounce();
        CancelPreview();
    }

    // Caller holds the gate.
    internal MediaKind Kind => _media!.Kind;

    // Caller holds the gate.
    internal bool OptionsValid => OptionsBlockReason() is null;

    // Caller holds the gate.
    internal static string RemainingClock(ProgressInfo info)
    {
        double fps = info.FramesPerSecond;
        if (double.IsNaN(fps) || double.IsInfinity(fps) || fps <= 0)
        {
            return UiText.UnknownClock;
        }
        double seconds = Math.Max(0, info.Total - info.Done) / fps;
        return FormatClock(TimeSpan.FromSeconds(Math.Floor(seconds)));
    }

    // ---------- Internals (caller holds the gate) ----------

    private void ApplyMedia(MediaInfo info)
    {
        _media = info;
        _state = QueueItemState.Queued;
        _errorText = null;
        _selectedScale = _scale2x;
        _selectedQuality = _qualityDefault;
        _selectedFps = _fpsOriginal;
        _selectedCodec = _codecHevc;
        _selectedFormat = _formatSame;
        _compression = DefaultCompression;
        _exactWidthText = info.Width.ToString(CultureInfo.InvariantCulture);
        _exactHeightText = info.Height.ToString(CultureInfo.InvariantCulture);
        _cursorSeconds = 0;
        _outputName = string.Empty;
        _outputNameEdited = false;
        SetPreview(null);
        Refresh();
        if (_selected && IsImage)
        {
            ScheduleImagePreview();
        }
    }

    // Called after any option change. Recomputes everything that depends on the options.
    private void OptionChanged(bool affectsPreview)
    {
        Refresh();
        if (affectsPreview)
        {
            InvalidatePreview();
        }
    }

    // Recomputes option states, the output size, the suggested name and the commands.
    private void Refresh()
    {
        if (_media is null)
        {
            HideOptions();
        }
        else
        {
            RefreshScaleOptions();
            RefreshFpsOptions();
            RefreshSize();
            RefreshCodecOptions();
            RefreshFormatOptions();
        }
        RefreshSuggestedName();
        OnAllPropertiesChanged();
        // Through the captured context, like PropertyChanged: buttons react on the thread that raises it.
        Dispatch(() =>
        {
            _previewCommand.RaiseCanExecuteChanged();
            _resetNameCommand.RaiseCanExecuteChanged();
            _presetCommand.RaiseCanExecuteChanged();
            _requeueCommand.RaiseCanExecuteChanged();
        });
    }

    private void HideOptions()
    {
        foreach (var option in ScaleOptions)
        {
            option.Update(false, null, visible: false);
        }
        foreach (var option in FpsOptions)
        {
            option.Update(false, null, visible: false);
        }
        foreach (var option in CodecOptions)
        {
            option.Update(false, null, visible: false);
        }
        foreach (var option in FormatOptions)
        {
            option.Update(false, null, visible: false);
        }
    }

    private string? VsrBlock()
    {
        if (_host.StartupError is not null)
        {
            return _host.StartupError;
        }
        if (_host.Startup is null)
        {
            return UiText.Starting;
        }
        return _host.Startup.VsrAvailable ? null : _host.Startup.VsrReason ?? UiText.VsrUnavailable;
    }

    private string? FrucBlock()
    {
        if (_host.StartupError is not null)
        {
            return _host.StartupError;
        }
        if (_host.Startup is null)
        {
            return UiText.Starting;
        }
        return _host.Startup.FrucAvailable ? null : _host.Startup.FrucReason ?? UiText.FrucUnavailable;
    }

    private void RefreshScaleOptions()
    {
        string? vsrBlock = VsrBlock();
        bool video = IsVideo;
        foreach (var option in ScaleOptions)
        {
            switch (option.Value.Kind)
            {
                case ScaleKind.Factor:
                    if (vsrBlock is not null)
                    {
                        option.Update(false, vsrBlock, visible: true);
                    }
                    else
                    {
                        try
                        {
                            _host.Service.ComputeSize(_media!, option.Value);
                            option.Update(true, null, visible: true);
                        }
                        catch (ServiceException ex)
                        {
                            option.Update(false, ex.Message, visible: true);
                        }
                    }
                    break;

                case ScaleKind.Exact:
                    option.Update(vsrBlock is null, vsrBlock, visible: true);
                    break;

                case ScaleKind.None:
                    bool needsFps = _selectedFps.Value is null;
                    option.Update(!needsFps, needsFps ? UiText.NoUpscaleNeedsFps : null, visible: video);
                    break;
            }
        }
    }

    private void RefreshFpsOptions()
    {
        bool video = IsVideo;
        string? frucBlock = FrucBlock();
        _fpsOriginal.Update(true, null, visible: video);
        foreach (var option in FpsOptions)
        {
            if (option.Value is not int target)
            {
                continue;
            }
            bool enabled = true;
            string? reason = null;
            if (frucBlock is not null)
            {
                enabled = false;
                reason = frucBlock;
            }
            else if (_media is { Kind: MediaKind.Video } media)
            {
                try
                {
                    _host.Service.DescribeTargetFps(media, target);
                }
                catch (ServiceException ex)
                {
                    enabled = false;
                    reason = ex.Message;
                }
            }
            option.Update(enabled, reason, visible: video);
        }
    }

    private void RefreshSize()
    {
        _size = null;
        _outputSizeIsError = false;
        _outputSizeText = string.Empty;
        if (_media is null)
        {
            return;
        }

        if (!_selectedScale.IsEnabled)
        {
            _outputSizeText = _selectedScale.DisabledReason ?? UiText.ExactInvalid;
            _outputSizeIsError = true;
            return;
        }

        var scale = CurrentScaleChoice();
        if (scale is null)
        {
            _outputSizeText = UiText.ExactInvalid;
            _outputSizeIsError = true;
            return;
        }

        try
        {
            var size = _host.Service.ComputeSize(_media, scale);
            _size = size;
            _outputSizeText = UiText.OutputSize(size.Width, size.Height);
        }
        catch (ServiceException ex)
        {
            _outputSizeText = ex.Message;
            _outputSizeIsError = true;
        }
    }

    private void RefreshCodecOptions()
    {
        bool video = IsVideo;
        string? block = null;
        if (_size is { } size && (size.Width > H264MaxSide || size.Height > H264MaxSide))
        {
            block = UiText.H264TooBig;
        }
        _codecH264.Update(block is null, block, visible: video);
        _codecHevc.Update(true, null, visible: video);
        if (!_codecH264.IsEnabled && ReferenceEquals(_selectedCodec, _codecH264))
        {
            _selectedCodec = _codecHevc;
        }
    }

    private void RefreshFormatOptions()
    {
        foreach (var option in FormatOptions)
        {
            option.Update(true, null, visible: IsImage);
        }
    }

    // The name follows the options until the user edits it. A name that cannot be suggested keeps the last one.
    private void RefreshSuggestedName()
    {
        if (_outputNameEdited || _media is null)
        {
            return;
        }
        string? suggestion = SuggestName();
        if (suggestion is not null && suggestion != _outputName)
        {
            _outputName = suggestion;
        }
    }

    private string? SuggestName()
    {
        var scale = CurrentScaleChoice();
        if (_media is null || scale is null)
        {
            return null;
        }
        try
        {
            return _host.Service.SuggestOutputName(BuildRequest(scale, string.Empty));
        }
        catch (ServiceException)
        {
            return null;
        }
    }

    private ScaleChoice? CurrentScaleChoice()
    {
        if (_selectedScale.Value.Kind != ScaleKind.Exact)
        {
            return _selectedScale.Value;
        }
        if (!TryParsePositive(_exactWidthText, out int width) || !TryParsePositive(_exactHeightText, out int height))
        {
            return null;
        }
        return new ScaleChoice(ScaleKind.Exact, 1, width, height);
    }

    // Why an action on the options cannot be done now, or null.
    private string? OptionsBlockReason()
    {
        if (!_selectedScale.IsEnabled)
        {
            return _selectedScale.DisabledReason ?? UiText.ExactInvalid;
        }
        if (_outputSizeIsError)
        {
            return _outputSizeText;
        }
        if (_selectedFps.Value is null && _selectedScale.Value.Kind == ScaleKind.None)
        {
            return UiText.NoUpscaleNeedsFps;
        }
        if (IsVideo && !_selectedFps.IsEnabled)
        {
            return _selectedFps.DisabledReason ?? UiText.NoUpscaleNeedsFps;
        }
        if (!_selectedCodec.IsEnabled)
        {
            return _selectedCodec.DisabledReason ?? UiText.H264TooBig;
        }
        return null;
    }

    // Why this row cannot be processed as configured, or null. A row without media gives its state reason.
    private string? ValidationReason()
    {
        if (_state == QueueItemState.Probing)
        {
            return UiText.Analyzing;
        }
        if (_media is null)
        {
            return _errorText ?? UiText.NotSupported;
        }
        if (OptionsBlockReason() is { } optionsReason)
        {
            return optionsReason;
        }
        return NameProblem(_outputName);
    }

    private static string? NameProblem(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return UiText.OutputNameEmpty;
        }
        return name.IndexOfAny(ForbiddenNameChars) >= 0 ? UiText.OutputNameInvalid : null;
    }

    private string? PreviewBlockReasonNow()
    {
        if (_stopped || _host.Disposed)
        {
            return UiText.Busy;
        }
        if (_host.StartupError is not null)
        {
            return UiText.NotReady(_host.StartupError);
        }
        if (_host.Startup is null)
        {
            return UiText.Starting;
        }
        if (_host.Busy)
        {
            return UiText.PreviewBlockedByRun;
        }
        if (_media is null)
        {
            return _errorText ?? UiText.Analyzing;
        }
        return OptionsBlockReason();
    }

    private bool CanGeneratePreview
    {
        get
        {
            lock (_host.Gate)
            {
                return IsVideo && PreviewBlockReasonNow() is null;
            }
        }
    }

    private bool CanResetOutputName
    {
        get
        {
            lock (_host.Gate)
            {
                return _outputNameEdited && IsEditable;
            }
        }
    }

    private bool CanApplyPreset
    {
        get
        {
            lock (_host.Gate)
            {
                return IsEditable && _media is not null;
            }
        }
    }

    private bool CanRequeue
    {
        get
        {
            lock (_host.Gate)
            {
                return _state is QueueItemState.Done or QueueItemState.Failed or QueueItemState.Cancelled;
            }
        }
    }

    private JobRequest BuildRequest(ScaleChoice scale, string outputPath) =>
        new(
            _media!,
            outputPath,
            scale,
            _selectedQuality.Value,
            _selectedFormat.Value,
            _compression,
            _selectedCodec.Value,
            IsVideo ? _selectedFps.Value : null,
            Overwrite: false);

    private ImageFormatChoice EffectiveImageFormat()
    {
        if (_selectedFormat.Value != ImageFormatChoice.Same)
        {
            return _selectedFormat.Value;
        }
        return (_media?.FormatName ?? string.Empty).ToUpperInvariant() switch
        {
            "JPG" or "JPEG" => ImageFormatChoice.Jpg,
            "WEBP" => ImageFormatChoice.WebP,
            _ => ImageFormatChoice.Png,
        };
    }

    private string ComputeSummary()
    {
        if (_media is null)
        {
            return string.Empty;
        }
        var parts = new List<string>();
        switch (_selectedScale.Value.Kind)
        {
            case ScaleKind.Factor:
                parts.Add(UiText.FactorLabel(_selectedScale.Value.Factor));
                break;
            case ScaleKind.Exact:
                if (CurrentScaleChoice() is { } exact)
                {
                    parts.Add($"{exact.Width}×{exact.Height}");
                }
                break;
        }
        if (IsVideo && _selectedFps.Value is int fps)
        {
            parts.Add(fps.ToString(CultureInfo.InvariantCulture) + " fps");
        }
        if (parts.Count == 0)
        {
            parts.Add(UiText.NoScaleLabel);
        }
        return string.Join(" · ", parts);
    }

    private void ApplyPreset(string? name)
    {
        var (width, height) = name switch
        {
            "1080p" => (1920, 1080),
            "1440p" => (2560, 1440),
            "4K" => (3840, 2160),
            _ => (0, 0),
        };
        if (width == 0)
        {
            return;
        }
        lock (_host.Gate)
        {
            if (!IsEditable)
            {
                return;
            }
            _selectedScale = _scaleExact;
            // The box is filled as given: the service fits the result inside it, keeping the aspect ratio.
            _exactWidthText = width.ToString(CultureInfo.InvariantCulture);
            _exactHeightText = height.ToString(CultureInfo.InvariantCulture);
            OptionChanged(affectsPreview: true);
        }
    }

    private void ResetOutputName()
    {
        lock (_host.Gate)
        {
            _outputNameEdited = false;
            Refresh();
        }
    }

    private void Requeue()
    {
        lock (_host.Gate)
        {
            if (!CanRequeueNow())
            {
                return;
            }
            _state = QueueItemState.Queued;
            _errorText = null;
            _resultPath = null;
            _notices = Array.Empty<string>();
            _progressFraction = 0;
            _progressKnown = false;
            Refresh();
        }
    }

    private bool CanRequeueNow() =>
        _state is QueueItemState.Done or QueueItemState.Failed or QueueItemState.Cancelled;

    // ---------- Preview (caller holds the gate) ----------

    // Cancels whatever preview is running and bumps the generation, so that its late result is ignored.
    private void CancelPreview()
    {
        _previewCts?.Cancel();
        _previewCts = null;
        _previewGeneration++;
        SetProperty(ref _isPreviewBusy, false, nameof(IsPreviewBusy));
    }

    private void CancelDebounce()
    {
        _debounceCts?.Cancel();
        _debounceCts = null;
    }

    private void InvalidatePreview()
    {
        CancelDebounce();
        CancelPreview();
        SetPreview(null);
        if (_selected && IsImage)
        {
            ScheduleImagePreview();
        }
    }

    private void ScheduleImagePreview()
    {
        CancelDebounce();
        if (_stopped || !_selected || !IsImage || PreviewBlockReasonNow() is not null)
        {
            return;
        }
        var cts = new CancellationTokenSource();
        _debounceCts = cts;
        _host.Track(DebouncedPreviewAsync(cts.Token));
    }

    private async Task DebouncedPreviewAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(_host.PreviewDebounce, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await StartPreviewAsync(token).ConfigureAwait(false);
    }

    private Task StartPreviewAsync(CancellationToken? debounceToken)
    {
        JobRequest request;
        CancellationToken token;
        long generation;
        TimeSpan cursor;

        lock (_host.Gate)
        {
            if (debounceToken is { IsCancellationRequested: true } || PreviewBlockReasonNow() is not null)
            {
                return Task.CompletedTask;
            }
            CancelPreview();
            var cts = new CancellationTokenSource();
            _previewCts = cts;
            token = cts.Token;
            generation = _previewGeneration;
            _previewErrorText = null;
            request = BuildRequest(CurrentScaleChoice()!, string.Empty);
            cursor = IsVideo ? TimeSpan.FromSeconds(_cursorSeconds) : TimeSpan.Zero;
            SetProperty(ref _isPreviewBusy, true, nameof(IsPreviewBusy));
        }

        var task = RunPreviewAsync(request, cursor, token, generation);
        lock (_host.Gate)
        {
            _host.Track(task);
        }
        return task;
    }

    private async Task RunPreviewAsync(JobRequest request, TimeSpan cursor, CancellationToken token, long generation)
    {
        try
        {
            var result = await _host.Service.PreviewAsync(request, cursor, token).ConfigureAwait(false);
            lock (_host.Gate)
            {
                // Only the newest request of this row may publish, and only while the row is still in its state.
                if (generation == _previewGeneration && !token.IsCancellationRequested && !_stopped)
                {
                    SetPreview(result);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded, deselected or disposed: nothing to publish.
        }
        catch (Exception ex)
        {
            lock (_host.Gate)
            {
                if (generation == _previewGeneration && !token.IsCancellationRequested && !_stopped)
                {
                    SetProperty(ref _previewErrorText, ex.Message, nameof(PreviewErrorText));
                }
            }
        }
        finally
        {
            lock (_host.Gate)
            {
                if (generation == _previewGeneration)
                {
                    SetProperty(ref _isPreviewBusy, false, nameof(IsPreviewBusy));
                }
            }
        }
    }

    private void SetPreview(PreviewResult? value)
    {
        SetProperty(ref _preview, value, nameof(Preview));
    }

    // ---------- Helpers ----------

    private static IEnumerable<string> RepeatWarning(ProcessResult result)
    {
        if (result.InterpolatedFrames > 0 &&
            result.RepeatedFrames > result.InterpolatedFrames * RepeatWarningShare)
        {
            yield return UiText.FluidityWarning;
        }
    }

    private static string FormatFps(double fps) => fps.ToString("0.##", UiText.Spanish);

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
