using System.Globalization;
using System.IO;
using System.Windows.Input;
using RtxEnhancer.App.Services;

namespace RtxEnhancer.App.ViewModels;

// State and rules of the main window. Every mutation happens under _gate; notifications go through the
// captured synchronization context (see ObservableObject). Late results of superseded previews are dropped
// by comparing a generation number.
public sealed class MainViewModel : ObservableObject, IAsyncDisposable
{
    public const double MaxPreviewFraction = 0.15;
    public const double DefaultPreviewSeconds = 5.0;
    private const int H264MaxSide = 4096;
    private const double RepeatWarningShare = 0.10;
    private const int DefaultQuality = 3;
    private const int DefaultCompression = 92;

    private readonly IEnhancerService _service;
    private readonly Func<string, bool> _fileExists;
    private readonly TimeSpan _previewDebounce;
    private readonly object _gate = new();
    private readonly List<Task> _background = new();

    private readonly OptionViewModel<ScaleChoice> _scale2x;
    private readonly OptionViewModel<ScaleChoice> _scaleExact;
    private readonly OptionViewModel<ScaleChoice> _scaleNone;
    private readonly OptionViewModel<int?> _fpsOriginal;
    private readonly OptionViewModel<CodecChoice> _codecHevc;
    private readonly OptionViewModel<CodecChoice> _codecH264;
    private readonly OptionViewModel<ImageFormatChoice> _formatSame;
    private readonly OptionViewModel<int> _qualityDefault;

    private readonly RelayCommand _processCommand;
    private readonly RelayCommand _cancelCommand;
    private readonly RelayCommand _previewCommand;
    private readonly RelayCommand _resetPathCommand;
    private readonly RelayCommand _presetCommand;

    private StartupInfo? _startup;
    private string? _startupError;
    private MediaInfo? _media;
    private long _openGeneration;
    private bool _disposed;

    private string? _messageText;
    private bool _messageIsError;

    private OptionViewModel<ScaleChoice> _selectedScale;
    private OptionViewModel<int> _selectedQuality;
    private OptionViewModel<int?> _selectedFps;
    private OptionViewModel<CodecChoice> _selectedCodec;
    private OptionViewModel<ImageFormatChoice> _selectedFormat;
    private int _compression = DefaultCompression;
    private string _exactWidthText = string.Empty;
    private string _exactHeightText = string.Empty;
    private string _outputPath = string.Empty;
    private bool _outputPathEdited;
    private bool _overwriteConfirmed;

    private (int Width, int Height)? _size;
    private string _outputSizeText = string.Empty;
    private bool _outputSizeIsError;

    private double _cursorSeconds;
    private PreviewResult? _preview;
    private bool _isPreviewBusy;
    private double _dividerPosition = 0.5;
    private long _previewGeneration;
    private CancellationTokenSource? _previewCts;
    private CancellationTokenSource? _debounceCts;

    private bool _isBusy;
    private double _progressFraction;
    private string _progressText = string.Empty;
    private CancellationTokenSource? _processCts;

    public MainViewModel(IEnhancerService service, Func<string, bool> fileExists, TimeSpan previewDebounce)
    {
        _service = service;
        _fileExists = fileExists;
        _previewDebounce = previewDebounce;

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

        _processCommand = new RelayCommand(_ => _ = StartProcess(), _ => CanProcess);
        _cancelCommand = new RelayCommand(_ => Cancel(), _ => IsBusy);
        _previewCommand = new RelayCommand(_ => _ = StartPreviewAsync(null), _ => IsVideo && PreviewBlockReason() is null);
        _resetPathCommand = new RelayCommand(_ => ResetOutputPath(), _ => OutputPathEdited);
        _presetCommand = new RelayCommand(p => ApplyPreset(p as string), _ => true);

        ProcessCommand = _processCommand;
        CancelCommand = _cancelCommand;
        GeneratePreviewCommand = _previewCommand;
        ResetOutputPathCommand = _resetPathCommand;
        PresetCommand = _presetCommand;

        lock (_gate)
        {
            Refresh();
        }
    }

    // ---------- Startup ----------

    public async Task InitializeAsync()
    {
        try
        {
            var info = await _service.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
            lock (_gate)
            {
                _startup = info;
                Refresh();
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _startupError = ex.Message;
                Refresh();
            }
        }
    }

    public string GpuStatusText
    {
        get
        {
            if (_startupError is not null)
            {
                return string.Empty;
            }
            if (_startup is null)
            {
                return UiText.Starting;
            }
            var parts = new List<string>
            {
                _startup.GpuName,
                _startup.VsrAvailable ? "VSR" : UiText.NoVsrShort,
                _startup.FrucAvailable ? "FRUC" : UiText.NoFrucShort,
            };
            return string.Join(" · ", parts);
        }
    }

    public string? StartupError => _startupError;

    public bool IsReady => _startup is not null && _startupError is null;

    // ---------- Input ----------

    public async Task OpenAsync(string path)
    {
        long generation;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            if (_isBusy)
            {
                SetMessage(UiText.OpenWhileBusy, true);
                return;
            }
            if (_startupError is not null)
            {
                SetMessage(UiText.NotReady(_startupError), true);
                return;
            }
            generation = ++_openGeneration;
        }

        MediaInfo info;
        try
        {
            info = await _service.ProbeAsync(path, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (generation == _openGeneration && !_disposed)
                {
                    SetMessage(ex.Message, true);
                }
            }
            return;
        }

        lock (_gate)
        {
            if (_disposed || generation != _openGeneration)
            {
                return;
            }
            if (_isBusy)
            {
                SetMessage(UiText.OpenWhileBusy, true);
                return;
            }
            ApplyMedia(info);
        }
    }

    public MediaInfo? Media => _media;

    public bool HasMedia => _media is not null;

    public bool IsImage => _media?.Kind == MediaKind.Image;

    public bool IsVideo => _media?.Kind == MediaKind.Video;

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

    public string? MessageText => _messageText;

    public bool MessageIsError => _messageIsError;

    // ---------- Scale ----------

    public IReadOnlyList<OptionViewModel<ScaleChoice>> ScaleOptions { get; }

    public OptionViewModel<ScaleChoice> SelectedScale
    {
        get => _selectedScale;
        set
        {
            lock (_gate)
            {
                if (ReferenceEquals(_selectedScale, value))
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
            lock (_gate)
            {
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
            lock (_gate)
            {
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
            lock (_gate)
            {
                if (ReferenceEquals(_selectedQuality, value))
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
            lock (_gate)
            {
                if (ReferenceEquals(_selectedFps, value))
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
            lock (_gate)
            {
                if (ReferenceEquals(_selectedCodec, value))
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
            lock (_gate)
            {
                if (ReferenceEquals(_selectedFormat, value))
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
            lock (_gate)
            {
                _compression = value;
                OptionChanged(affectsPreview: false);
            }
        }
    }

    public string? AlphaWarning =>
        IsImage && _media!.HasAlpha && EffectiveImageFormat() == ImageFormatChoice.Jpg
            ? UiText.AlphaWarning
            : null;

    public string OutputPath
    {
        get => _outputPath;
        set
        {
            lock (_gate)
            {
                _outputPath = value ?? string.Empty;
                _outputPathEdited = true;
                _overwriteConfirmed = false;
                Refresh();
            }
        }
    }

    public bool OutputPathEdited => _outputPathEdited;

    public ICommand ResetOutputPathCommand { get; }

    public bool NeedsOverwriteConfirmation =>
        _media is not null && !string.IsNullOrWhiteSpace(_outputPath) && _fileExists(_outputPath);

    public bool OverwriteConfirmed
    {
        get => _overwriteConfirmed;
        set
        {
            lock (_gate)
            {
                _overwriteConfirmed = value;
                Refresh();
            }
        }
    }

    // ---------- Preview ----------

    public double DurationSeconds => _media?.Duration.TotalSeconds ?? 0;

    public double CursorSeconds
    {
        get => _cursorSeconds;
        set
        {
            lock (_gate)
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

    public double DividerPosition
    {
        get => _dividerPosition;
        set
        {
            lock (_gate)
            {
                SetProperty(ref _dividerPosition, Math.Clamp(value, 0, 1));
            }
        }
    }

    // ---------- Run ----------

    public ICommand ProcessCommand { get; }

    public ICommand CancelCommand { get; }

    public bool CanProcess => ProcessBlockReason() is null;

    public string? CannotProcessReason => ProcessBlockReason();

    public bool IsBusy => _isBusy;

    public double ProgressFraction => _progressFraction;

    public string ProgressText => _progressText;

    public async ValueTask DisposeAsync()
    {
        Task[] pending;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            CancelDebounce();
            _processCts?.Cancel();
            _previewCts?.Cancel();
            pending = _background.ToArray();
        }

        try
        {
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Background work reports its own errors; disposal only waits for it to stop.
        }
        await _service.DisposeAsync().ConfigureAwait(false);
    }

    // ---------- Rules (caller holds _gate) ----------

    private void ApplyMedia(MediaInfo info)
    {
        CancelPreview();
        CancelDebounce();
        _media = info;
        _selectedScale = _scale2x;
        _selectedQuality = _qualityDefault;
        _selectedFps = _fpsOriginal;
        _selectedCodec = _codecHevc;
        _selectedFormat = _formatSame;
        _compression = DefaultCompression;
        _exactWidthText = info.Width.ToString(CultureInfo.InvariantCulture);
        _exactHeightText = info.Height.ToString(CultureInfo.InvariantCulture);
        _cursorSeconds = 0;
        _outputPath = string.Empty;
        _outputPathEdited = false;
        _overwriteConfirmed = false;
        SetPreview(null);
        SetMessage(null, false);
        Refresh();
        if (IsImage)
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

    // Recomputes option states, the output size, the suggested path and the commands.
    private void Refresh()
    {
        RefreshScaleOptions();
        RefreshFpsOptions();
        RefreshSize();
        RefreshCodecOptions();
        RefreshFormatOptions();
        RefreshSuggestedPath();
        OnAllPropertiesChanged();
        // Through the captured context, like PropertyChanged: WPF buttons react to CanExecuteChanged on
        // the thread that raises it, and Refresh also runs from background continuations.
        Dispatch(() =>
        {
            _processCommand.RaiseCanExecuteChanged();
            _cancelCommand.RaiseCanExecuteChanged();
            _previewCommand.RaiseCanExecuteChanged();
            _resetPathCommand.RaiseCanExecuteChanged();
        });
    }

    private string? VsrBlock()
    {
        if (_startupError is not null)
        {
            return _startupError;
        }
        if (_startup is null)
        {
            return UiText.Starting;
        }
        return _startup.VsrAvailable ? null : _startup.VsrReason ?? UiText.VsrUnavailable;
    }

    private string? FrucBlock()
    {
        if (_startupError is not null)
        {
            return _startupError;
        }
        if (_startup is null)
        {
            return UiText.Starting;
        }
        return _startup.FrucAvailable ? null : _startup.FrucReason ?? UiText.FrucUnavailable;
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
                    else if (_media is null)
                    {
                        option.Update(true, null, visible: true);
                    }
                    else
                    {
                        try
                        {
                            _service.ComputeSize(_media, option.Value);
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
                    _service.DescribeTargetFps(media, target);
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
            var size = _service.ComputeSize(_media, scale);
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

    private void RefreshSuggestedPath()
    {
        if (_outputPathEdited || _media is null)
        {
            return;
        }
        string? suggestion = SuggestPath();
        if (suggestion is not null && suggestion != _outputPath)
        {
            _outputPath = suggestion;
            _overwriteConfirmed = false;
        }
    }

    private string? SuggestPath()
    {
        var scale = CurrentScaleChoice();
        if (_media is null || scale is null)
        {
            return null;
        }
        try
        {
            return _service.SuggestOutputPath(BuildRequest(scale, string.Empty, overwrite: false));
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

    // Why an action on the options cannot be done now, or null. Shared by processing and previews.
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

    private string? PreviewBlockReason()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return UiText.Busy;
            }
            if (_startupError is not null)
            {
                return UiText.NotReady(_startupError);
            }
            if (_startup is null)
            {
                return UiText.Starting;
            }
            if (_media is null)
            {
                return UiText.NoMedia;
            }
            if (_isBusy)
            {
                return UiText.Busy;
            }
            return OptionsBlockReason();
        }
    }

    private string? ProcessBlockReason()
    {
        if (_startupError is not null)
        {
            return UiText.NotReady(_startupError);
        }
        if (_startup is null)
        {
            return UiText.Starting;
        }
        if (_media is null)
        {
            return UiText.NoMedia;
        }
        if (_isBusy)
        {
            return UiText.Busy;
        }
        if (OptionsBlockReason() is { } optionsReason)
        {
            return optionsReason;
        }
        if (string.IsNullOrWhiteSpace(_outputPath))
        {
            return UiText.OutputEmpty;
        }
        if (SamePath(_outputPath, _media.Path))
        {
            return UiText.SameAsInput;
        }
        if (_fileExists(_outputPath) && !_overwriteConfirmed)
        {
            return UiText.OverwriteNeeded;
        }
        return null;
    }

    private JobRequest BuildRequest(ScaleChoice scale, string outputPath, bool overwrite) =>
        new(
            _media!,
            outputPath,
            scale,
            _selectedQuality.Value,
            _selectedFormat.Value,
            _compression,
            _selectedCodec.Value,
            IsVideo ? _selectedFps.Value : null,
            overwrite);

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
        lock (_gate)
        {
            _selectedScale = _scaleExact;
            // The box is filled as given: the service fits the result inside it, keeping the aspect ratio.
            _exactWidthText = width.ToString(CultureInfo.InvariantCulture);
            _exactHeightText = height.ToString(CultureInfo.InvariantCulture);
            OptionChanged(affectsPreview: true);
        }
    }

    private void ResetOutputPath()
    {
        lock (_gate)
        {
            _outputPathEdited = false;
            _overwriteConfirmed = false;
            Refresh();
        }
    }

    // ---------- Messages, text ----------

    private void SetMessage(string? text, bool isError)
    {
        SetProperty(ref _messageText, text, nameof(MessageText));
        SetProperty(ref _messageIsError, isError, nameof(MessageIsError));
    }

    private void SetPreview(PreviewResult? value)
    {
        SetProperty(ref _preview, value, nameof(Preview));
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

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------- Preview (caller holds _gate unless noted) ----------

    // Cancels whatever preview is running or pending and bumps the generation so its late result is ignored.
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
        if (IsImage)
        {
            ScheduleImagePreview();
        }
    }

    private void ScheduleImagePreview()
    {
        CancelDebounce();
        if (_disposed || !IsImage || PreviewBlockReason() is not null)
        {
            return;
        }
        var cts = new CancellationTokenSource();
        _debounceCts = cts;
        TrackBackground(DebouncedPreviewAsync(cts.Token));
    }

    private async Task DebouncedPreviewAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(_previewDebounce, token).ConfigureAwait(false);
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

        lock (_gate)
        {
            if (debounceToken is { IsCancellationRequested: true } || PreviewBlockReason() is not null)
            {
                return Task.CompletedTask;
            }
            CancelPreview();
            var cts = new CancellationTokenSource();
            _previewCts = cts;
            token = cts.Token;
            generation = _previewGeneration;
            request = BuildRequest(CurrentScaleChoice()!, _outputPath, overwrite: false);
            cursor = IsVideo ? TimeSpan.FromSeconds(_cursorSeconds) : TimeSpan.Zero;
            SetProperty(ref _isPreviewBusy, true, nameof(IsPreviewBusy));
        }

        var task = RunPreviewAsync(request, cursor, token, generation);
        lock (_gate)
        {
            TrackBackground(task);
        }
        return task;
    }

    private async Task RunPreviewAsync(JobRequest request, TimeSpan cursor, CancellationToken token, long generation)
    {
        try
        {
            var result = await _service.PreviewAsync(request, cursor, token).ConfigureAwait(false);
            lock (_gate)
            {
                // Only the newest request may publish: options changed or a newer request started otherwise.
                if (generation == _previewGeneration && !token.IsCancellationRequested)
                {
                    SetPreview(result);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded or disposed: nothing to publish.
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (generation == _previewGeneration && !token.IsCancellationRequested)
                {
                    SetMessage(ex.Message, true);
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                if (generation == _previewGeneration)
                {
                    SetProperty(ref _isPreviewBusy, false, nameof(IsPreviewBusy));
                }
            }
        }
    }

    // ---------- Processing ----------

    private Task StartProcess()
    {
        JobRequest request;
        CancellationToken token;
        lock (_gate)
        {
            if (_disposed || ProcessBlockReason() is not null)
            {
                return Task.CompletedTask;
            }
            var cts = new CancellationTokenSource();
            _processCts = cts;
            token = cts.Token;
            request = BuildRequest(CurrentScaleChoice()!, _outputPath, _overwriteConfirmed);
            SetProperty(ref _isBusy, true, nameof(IsBusy));
            SetProperty(ref _progressFraction, 0, nameof(ProgressFraction));
            SetProperty(ref _progressText, IsImage ? UiText.Processing : string.Empty, nameof(ProgressText));
            SetMessage(null, false);
            Refresh();
        }

        var task = RunProcessAsync(request, token);
        lock (_gate)
        {
            TrackBackground(task);
        }
        return task;
    }

    private async Task RunProcessAsync(JobRequest request, CancellationToken token)
    {
        ProcessResult? result = null;
        string? error = null;
        try
        {
            result = await _service.ProcessAsync(request, new InlineProgress(OnProgress), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Cancelled by the user or by disposal.
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        lock (_gate)
        {
            if (token.IsCancellationRequested)
            {
                SetMessage(UiText.Cancelled, false);
            }
            else if (error is not null)
            {
                SetMessage(error, true);
            }
            else if (result is not null)
            {
                SetMessage(UiText.Ready(result.OutputPath, result.Notices.Concat(RepeatWarning(result))), false);
                _overwriteConfirmed = false;
            }

            SetProperty(ref _isBusy, false, nameof(IsBusy));
            SetProperty(ref _progressFraction, 0, nameof(ProgressFraction));
            SetProperty(ref _progressText, string.Empty, nameof(ProgressText));
            _processCts = null;
            Refresh();
        }
    }

    private static IEnumerable<string> RepeatWarning(ProcessResult result)
    {
        if (result.InterpolatedFrames > 0 &&
            result.RepeatedFrames > result.InterpolatedFrames * RepeatWarningShare)
        {
            yield return UiText.FluidityWarning;
        }
    }

    private void OnProgress(ProgressInfo info)
    {
        lock (_gate)
        {
            if (!_isBusy)
            {
                return;
            }
            double fraction = info.Total > 0 ? (double)info.Done / info.Total : 0;
            SetProperty(ref _progressFraction, fraction, nameof(ProgressFraction));
            SetProperty(ref _progressText, ProgressTextFor(info, fraction), nameof(ProgressText));
        }
    }

    private string ProgressTextFor(ProgressInfo info, double fraction)
    {
        if (IsImage)
        {
            return UiText.Processing;
        }
        int percent = (int)Math.Floor(fraction * 100);
        string done = info.Done.ToString("N0", UiText.Spanish);
        string total = info.Total.ToString("N0", UiText.Spanish);
        return $"{percent} % · {done} / {total} · {UiText.Remaining}{RemainingClock(info)}";
    }

    private static string RemainingClock(ProgressInfo info)
    {
        double fps = info.FramesPerSecond;
        if (double.IsNaN(fps) || double.IsInfinity(fps) || fps <= 0)
        {
            return UiText.UnknownClock;
        }
        double seconds = Math.Max(0, info.Total - info.Done) / fps;
        return FormatClock(TimeSpan.FromSeconds(Math.Floor(seconds)));
    }

    private void Cancel()
    {
        lock (_gate)
        {
            _processCts?.Cancel();
        }
    }

    // ---------- Background tracking ----------

    // Keeps the tasks that DisposeAsync has to wait for. Caller holds _gate.
    private void TrackBackground(Task task)
    {
        _background.RemoveAll(t => t.IsCompleted);
        _background.Add(task);
    }

    private sealed class InlineProgress(Action<ProgressInfo> report) : IProgress<ProgressInfo>
    {
        public void Report(ProgressInfo value) => report(value);
    }
}
