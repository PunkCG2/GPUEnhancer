using System.Globalization;
using System.Windows.Input;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;
using Engine = RtxEnhancer.Engine;

namespace RtxEnhancer.App.ViewModels;

// One slow section as the list of the Edit tab shows it. Built from a snapshot: the list is rebuilt after every change.
public sealed class SlowItemViewModel
{
    private readonly Action<int, bool> _setCpuFrames;

    internal SlowItemViewModel(int index, SlowMark mark, Action<int, bool> setCpuFrames)
    {
        Index = index;
        StartText = FormatTime(mark.Range.Start);
        EndText = FormatTime(mark.Range.End);
        Factor = mark.Factor;
        _cpuFrames = mark.CpuFrames;
        _setCpuFrames = setCpuFrames;
    }

    private bool _cpuFrames;

    public int Index { get; }

    public string StartText { get; }

    public string EndText { get; }

    public int Factor { get; }

    // The factor as the list shows it: "2x" or "4x".
    public string FactorText => $"{Factor}x";

    // The section as the list shows it: start and end in file time.
    public string RangeText => $"{StartText} – {EndText}";

    // Setting it changes the timeline, which rebuilds the list.
    public bool CpuFrames
    {
        get => _cpuFrames;
        set => _setCpuFrames(Index, value);
    }

    private static string FormatTime(TimeSpan time) => time.ToString(@"m\:ss\.f", CultureInfo.InvariantCulture);
}

// The Edit tab: one video, trimmed, with slow sections, a crop, a volume and an audio choice, exported as one file.
// Times are in file time. The export runs alone on the GPU: it takes the gate, and the Enhance queue is kept out while it runs.
public sealed class EditorViewModel : ObservableObject
{
    public const int DefaultVolume = 100;
    public const int MaxVolume = 200;
    private const int DefaultEncodeQuality = 80;
    private const int DefaultAudioBitrateKbps = 192;
    private const int DefaultSlowFactor = 4;
    private static readonly TimeSpan DefaultFrameDebounce = TimeSpan.FromMilliseconds(150);
    private static readonly int[] AudioBitrates = [96, 128, 160, 192, 256, 320];
    private const string TipSeparator = "\n\n";

    private readonly IEnhancerService _service;
    private readonly GpuWorkGate _gate;
    private readonly Localizer _localizer;
    private readonly Func<bool> _av1Available;
    private readonly Func<string, TimeSpan, CancellationToken, Task<string>> _frameAt;
    private readonly Func<string, bool> _confirm;
    private readonly TimeSpan _frameDebounce;
    private readonly Action<string>? _openFolder;
    private readonly Func<bool>? _getOpenWhenDone;
    private readonly Action<bool>? _setOpenWhenDone;

    private Localizer L => _localizer;

    private readonly OptionViewModel<CodecChoice> _codecHevc;
    private readonly OptionViewModel<CodecChoice> _codecH264;
    private readonly OptionViewModel<CodecChoice> _codecAv1;
    private readonly OptionViewModel<AudioChoice> _audioOriginal;
    private readonly OptionViewModel<AudioChoice> _audioAac;
    private readonly OptionViewModel<AudioChoice> _audioNone;
    private readonly OptionViewModel<int> _audioBitrateDefault;

    private readonly RelayCommand _markInCommand;
    private readonly RelayCommand _markOutCommand;
    private readonly RelayCommand _trimCommand;
    private readonly RelayCommand _undoTrimCommand;
    private readonly RelayCommand _addSlowCommand;
    private readonly RelayCommand _removeSlowCommand;
    private readonly RelayCommand _toggleCpuFramesCommand;
    private readonly RelayCommand _exportCommand;
    private readonly RelayCommand _cancelCommand;

    private MediaInfo? _media;
    private EditTimeline? _timeline;
    private double _cursorSeconds;
    private string? _framePath;
    private CropPreset _cropPreset = CropPreset.Original;
    private (int X, int Y, int W, int H) _cropRect;
    private int _volume = DefaultVolume;
    private SlowAudioChoice _slowAudio = SlowAudioChoice.Silence;
    private OptionViewModel<CodecChoice> _selectedCodec;
    private IReadOnlyList<OptionViewModel<CodecChoice>> _codecOptions;
    private int _encodeQuality = DefaultEncodeQuality;
    private OptionViewModel<AudioChoice> _selectedAudio;
    private OptionViewModel<int> _selectedAudioBitrate;
    private IReadOnlyList<SlowItemViewModel> _slowItems = Array.Empty<SlowItemViewModel>();
    private string? _noticeText;
    private string? _errorText;
    private string? _resultText;
    private string? _outputPath;
    private string? _progressText;
    private double _progress;
    private bool _isExporting;
    private CancellationTokenSource? _frameCts;
    private CancellationTokenSource? _exportCts;
    private int _openGeneration;

    // The timeline as the lists were last built: a change of the trim or the slow sections is told apart from a mark change.
    private TimeRange? _shownRange;
    private bool _shownCanUndoTrim;
    private List<SlowMark> _shownSlow = new();

    // A provider without a token: the frame is extracted to the end, and its result is not cancelled.
    public EditorViewModel(IEnhancerService service, GpuWorkGate gate, Localizer localizer, Func<bool> av1Available,
        Func<string, TimeSpan, Task<string>> frameAt, Func<string, bool> confirm, TimeSpan? frameDebounce = null,
        Action<string>? openFolder = null, Func<bool>? getOpenWhenDone = null, Action<bool>? setOpenWhenDone = null)
        : this(service, gate, localizer, av1Available, WithToken(frameAt), confirm, frameDebounce, openFolder,
            getOpenWhenDone, setOpenWhenDone)
    {
    }

    // openFolder opens a folder after a successful export; getOpenWhenDone and setOpenWhenDone are the shared
    // "open the folder when done" setting of the Enhance queue. frameAt gets the token of the debounce: a seek that
    // replaces the request cancels the extraction.
    public EditorViewModel(IEnhancerService service, GpuWorkGate gate, Localizer localizer, Func<bool> av1Available,
        Func<string, TimeSpan, CancellationToken, Task<string>> frameAt, Func<string, bool> confirm, TimeSpan? frameDebounce = null,
        Action<string>? openFolder = null, Func<bool>? getOpenWhenDone = null, Action<bool>? setOpenWhenDone = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(av1Available);
        ArgumentNullException.ThrowIfNull(frameAt);
        ArgumentNullException.ThrowIfNull(confirm);

        _service = service;
        _gate = gate;
        _localizer = localizer;
        _av1Available = av1Available;
        _frameAt = frameAt;
        _confirm = confirm;
        _frameDebounce = frameDebounce ?? DefaultFrameDebounce;
        _openFolder = openFolder;
        _getOpenWhenDone = getOpenWhenDone;
        _setOpenWhenDone = setOpenWhenDone;

        // The same choices, labels and tips as the queue rows (QueueItemViewModel).
        _codecHevc = new OptionViewModel<CodecChoice>(CodecChoice.Hevc, () => L["Option_Hevc"], () => L["Option_HevcTip"]);
        _codecH264 = new OptionViewModel<CodecChoice>(CodecChoice.H264, () => L["Option_H264"], () => L["Option_H264Tip"]);
        _codecAv1 = new OptionViewModel<CodecChoice>(CodecChoice.Av1, () => L["Option_Av1"], () => L["Option_Av1Tip"]);
        _codecOptions = new List<OptionViewModel<CodecChoice>> { _codecHevc, _codecH264 };
        _selectedCodec = _codecHevc;

        _audioOriginal = new OptionViewModel<AudioChoice>(AudioChoice.Original, () => L["Option_AudioOriginal"],
            () => L["Option_AudioOriginalTip"]);
        _audioAac = new OptionViewModel<AudioChoice>(AudioChoice.Aac, () => L["Option_AudioAac"]);
        _audioNone = new OptionViewModel<AudioChoice>(AudioChoice.None, () => L["Option_AudioNone"]);
        AudioOptions = new List<OptionViewModel<AudioChoice>> { _audioOriginal, _audioAac, _audioNone };
        _selectedAudio = _audioOriginal;

        var bitrates = new List<OptionViewModel<int>>();
        foreach (int kbps in AudioBitrates)
        {
            bitrates.Add(new OptionViewModel<int>(kbps, () => L.Format("Option_Kbps", kbps)));
        }
        AudioBitrateOptions = bitrates;
        _audioBitrateDefault = bitrates.Single(o => o.Value == DefaultAudioBitrateKbps);
        _selectedAudioBitrate = _audioBitrateDefault;

        SlowAudioOptions = new List<OptionViewModel<SlowAudioChoice>>
        {
            new(SlowAudioChoice.Silence, () => L["Edit_SlowAudioSilence"]),
            new(SlowAudioChoice.Pitch, () => L["Edit_SlowAudioPitch"]),
            new(SlowAudioChoice.Stretch, () => L["Edit_SlowAudioStretch"]),
        };

        CropPresetOptions = new List<OptionViewModel<CropPreset>>
        {
            new(CropPreset.Original, () => L["Edit_CropOriginal"]),
            new(CropPreset.Free, () => L["Edit_CropFree"]),
            new(CropPreset.R16x9, () => "16:9"),
            new(CropPreset.R9x16, () => "9:16"),
            new(CropPreset.R1x1, () => "1:1"),
            new(CropPreset.R4x3, () => "4:3"),
            new(CropPreset.R4x5, () => "4:5"),
            new(CropPreset.R21x9, () => "21:9"),
        };

        _markInCommand = new RelayCommand(_ => _timeline?.MarkIn = TimeSpan.FromSeconds(_cursorSeconds), _ => IsEditable);
        _markOutCommand = new RelayCommand(_ => _timeline?.MarkOut = TimeSpan.FromSeconds(_cursorSeconds), _ => IsEditable);
        _trimCommand = new RelayCommand(_ => _timeline?.Trim(), _ => IsEditable && _timeline is { CanTrim: true });
        _undoTrimCommand = new RelayCommand(_ => _timeline?.UndoTrim(), _ => IsEditable && _timeline is { CanUndoTrim: true });
        _addSlowCommand = new RelayCommand(AddSlow, _ => IsEditable && _timeline is { CanAddSlow: true });
        _removeSlowCommand = new RelayCommand(p => _timeline?.RemoveSlow(SlowIndex(p)), p => IsEditable && SlowIndex(p) >= 0);
        _toggleCpuFramesCommand = new RelayCommand(ToggleCpuFrames, p => IsEditable && SlowIndex(p) >= 0);
        _exportCommand = new RelayCommand(_ => StartExport(), _ => IsEditable && !_gate.QueueRunning);
        _cancelCommand = new RelayCommand(_ => _exportCts?.Cancel(), _ => _isExporting);

        // The queue starts or stops while the editor is open: the export is then allowed or blocked.
        _gate.Changed += (_, _) => Dispatch(RefreshAll);
        _localizer.Changed += (_, _) =>
        {
            RelabelOptions();
            RefreshAll();
        };
        RefreshCodecOptions();
    }

    // ---------- Opening ----------

    /// <summary>The video being edited, or null.</summary>
    public MediaInfo? Media => _media;

    /// <summary>The trim, marks and slow sections of <see cref="Media"/>, or null.</summary>
    public EditTimeline? Timeline => _timeline;

    /// <summary>Notice for the user, such as a refused file. Null when there is none.</summary>
    public string? NoticeText
    {
        get => _noticeText;
        private set => SetProperty(ref _noticeText, value);
    }

    /// <summary>Error of the last open, probe or frame, as the service wrote it.</summary>
    public string? ErrorText
    {
        get => _errorText;
        private set => SetProperty(ref _errorText, value);
    }

    /// <summary>
    /// Opens one video. More than one path, or a picture, is refused with a notice. When the open edit has changes,
    /// <c>confirm</c> is asked before it is replaced; a no keeps the current one.
    /// </summary>
    public async Task OpenAsync(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (_isExporting)
        {
            return;
        }

        // A newer open makes this one stale; so does an export that starts while the probe runs.
        int generation = ++_openGeneration;
        NoticeText = null;
        ErrorText = null;
        if (paths.Count == 0)
        {
            return;
        }

        if (paths.Count > 1)
        {
            NoticeText = L["Edit_OneVideoOnly"];
            return;
        }

        MediaInfo media;
        try
        {
            media = await _service.ProbeAsync(paths[0], CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (IsCurrentOpen(generation))
            {
                ErrorText = ex.Message;
            }
            return;
        }

        if (!IsCurrentOpen(generation))
        {
            return;
        }

        if (media.Kind != MediaKind.Video)
        {
            NoticeText = L["Edit_VideosOnly"];
            return;
        }

        if (media.Duration <= TimeSpan.Zero)
        {
            ErrorText = L["Msg_NotSupported"];
            return;
        }

        if (_media is not null && HasChanges && !_confirm(L["Edit_ReplaceConfirm"]))
        {
            return;
        }

        var timeline = new EditTimeline(media.Duration);
        timeline.Changed += (_, _) => OnTimelineChanged();

        _media = media;
        _timeline = timeline;
        _cursorSeconds = 0;
        _framePath = null;
        _cropPreset = CropPreset.Original;
        _cropRect = CropFrame.Largest(CropPreset.Original, media.Width, media.Height);
        _volume = DefaultVolume;
        _slowAudio = SlowAudioChoice.Silence;
        _selectedCodec = _codecHevc;
        _encodeQuality = DefaultEncodeQuality;
        _selectedAudio = _audioOriginal;
        _selectedAudioBitrate = _audioBitrateDefault;
        ResultText = null;
        OutputPath = null;
        ProgressText = null;
        _progress = 0;

        RefreshAll();
        ScheduleFrame();
    }

    // ---------- Timeline ----------

    /// <summary>Position of the cursor in file time, in seconds. Setting it asks for a new frame, after a short debounce.</summary>
    public double CursorSeconds
    {
        get => _cursorSeconds;
        set
        {
            if (_media is null)
            {
                return;
            }

            // With a timeline the cursor stays in the visible range (the trim); without one, in the whole video.
            (double low, double high) = _timeline is null ? (0, _media.Duration.TotalSeconds) : (RangeStart, RangeEnd);
            double clamped = Math.Clamp(value, low, high);
            if (!SetProperty(ref _cursorSeconds, clamped))
            {
                return;
            }

            OnPropertyChanged(nameof(CursorText));
            ScheduleFrame();
        }
    }

    /// <summary>PNG of the frame at the cursor, or null while none is ready.</summary>
    public string? FramePath
    {
        get => _framePath;
        private set => SetProperty(ref _framePath, value);
    }

    /// <summary>The cursor as text, minutes:seconds.hundredths.</summary>
    public string CursorText => TimeSpan.FromSeconds(_cursorSeconds).ToString(@"mm\:ss\.ff", CultureInfo.InvariantCulture);

    /// <summary>Start of the visible range of the timeline (the current trim), in seconds of the file.</summary>
    public double RangeStart => _timeline?.Current.Start.TotalSeconds ?? 0;

    /// <summary>End of the visible range of the timeline (the current trim), in seconds of the file.</summary>
    public double RangeEnd => _timeline?.Current.End.TotalSeconds ?? 0;

    /// <summary>The start mark in seconds, or null. Setting it moves the mark of the timeline.</summary>
    public double? MarkInSeconds
    {
        get => _timeline?.MarkIn?.TotalSeconds;
        set => SetMark(isIn: true, value);
    }

    /// <summary>The end mark in seconds, or null. Setting it moves the mark of the timeline.</summary>
    public double? MarkOutSeconds
    {
        get => _timeline?.MarkOut?.TotalSeconds;
        set => SetMark(isIn: false, value);
    }

    /// <summary>One line about the open video: name, picture size, frame rate and length. Null without a video.</summary>
    public string? FileInfoText => _media is { } media
        ? $"{System.IO.Path.GetFileName(media.Path)} · {media.Width}x{media.Height} · "
          + $"{media.Fps.ToString("0.##", CultureInfo.CurrentCulture)} fps · {media.Duration:mm\\:ss}"
        : null;

    /// <summary>The volume as text, for the panel (for example "100 %").</summary>
    public string VolumeText => L.Format("Edit_VolumeText", _volume);

    /// <summary>The crop presets of the panel, in the order they are shown.</summary>
    public IReadOnlyList<OptionViewModel<CropPreset>> CropPresetOptions { get; }

    public ICommand MarkInCommand => _markInCommand;

    public ICommand MarkOutCommand => _markOutCommand;

    public ICommand TrimCommand => _trimCommand;

    public ICommand UndoTrimCommand => _undoTrimCommand;

    /// <summary>Adds a slow section between the marks. The parameter is the factor, 2 or 4 (default 4).</summary>
    public ICommand AddSlowCommand => _addSlowCommand;

    /// <summary>The parameter is the index in <see cref="SlowItems"/>.</summary>
    public ICommand RemoveSlowCommand => _removeSlowCommand;

    /// <summary>The parameter is the index in <see cref="SlowItems"/>. Switches between CPU and GPU frames.</summary>
    public ICommand ToggleCpuFramesCommand => _toggleCpuFramesCommand;

    /// <summary>The slow sections in file time, not clipped to the trim (the list of the panel).</summary>
    public IReadOnlyList<SlowItemViewModel> SlowItems => _slowItems;

    /// <summary>The slow sections that the export uses: clipped to the trim.</summary>
    public IReadOnlyList<SlowMark> Sections => _timeline?.VisibleSlow ?? Array.Empty<SlowMark>();

    /// <summary>True when the edit changes the export: a trim, a slow section, a crop, or a volume other than 100.</summary>
    public bool HasChanges =>
        _timeline is { CanUndoTrim: true } || SlowCount > 0 || _cropPreset != CropPreset.Original || EffectiveVolume != DefaultVolume;

    // ---------- Crop ----------

    public CropPreset CropPreset
    {
        get => _cropPreset;
        set
        {
            var media = _media;
            if (media is null || _isExporting || value == _cropPreset)
            {
                return;
            }

            _cropPreset = value;
            _cropRect = CropFrame.Largest(value, media.Width, media.Height);
            RefreshAll();
        }
    }

    /// <summary>The crop frame in pixels of <see cref="Media"/>. Set, it is clamped to <see cref="CropPreset"/>.</summary>
    public (int X, int Y, int W, int H) CropRect
    {
        get => _cropRect;
        set
        {
            var media = _media;
            if (media is null || _isExporting)
            {
                return;
            }

            bool blockedBefore = H264Blocked();
            if (!SetProperty(ref _cropRect, CropFrame.Clamp(value, _cropPreset, media.Width, media.Height)))
            {
                return;
            }

            // Only a crop that crosses the H.264 limit changes the codec choices.
            if (blockedBefore != H264Blocked())
            {
                RefreshCodecs();
            }
        }
    }

    // ---------- Volume and slow audio ----------

    /// <summary>Volume in percent, 0 to 200 in steps of 10. 100 is the sound as it is.</summary>
    public int Volume
    {
        get => _volume;
        set
        {
            if (!IsVolumeEnabled)
            {
                return;
            }

            int snapped = SnapVolume(value);
            if (snapped == _volume)
            {
                return;
            }

            _volume = snapped;
            RefreshAll();
        }
    }

    /// <summary>How the audio of the slow sections is handled. Bind the choice with SelectedValue of <see cref="SlowAudioOptions"/>.</summary>
    public SlowAudioChoice SlowAudio
    {
        get => _slowAudio;
        set
        {
            if (!IsVolumeEnabled || value == _slowAudio)
            {
                return;
            }

            _slowAudio = value;
            RefreshAll();
        }
    }

    public IReadOnlyList<OptionViewModel<SlowAudioChoice>> SlowAudioOptions { get; }

    /// <summary>Volume and slow audio are editable with an audio track that is not dropped.</summary>
    public bool IsVolumeEnabled => IsEditable && AudioActive;

    // ---------- Export options ----------

    /// <summary>True while an edit is being exported: the panel is read-only.</summary>
    public bool IsEditable => _media is not null && !_isExporting;

    public IReadOnlyList<OptionViewModel<CodecChoice>> CodecOptions => _codecOptions;

    public OptionViewModel<CodecChoice> SelectedCodec
    {
        get => _selectedCodec;
        set
        {
            if (!IsEditable || ReferenceEquals(_selectedCodec, value) || !_codecOptions.Contains(value) || !value.IsEnabled)
            {
                return;
            }

            _selectedCodec = value;
            RefreshAll();
        }
    }

    public string CodecTip => JoinTips(CodecOptions);

    /// <summary>Video quality, 10 to 100 in steps of 10.</summary>
    public int EncodeQuality
    {
        get => _encodeQuality;
        set
        {
            if (!IsEditable)
            {
                return;
            }

            int snapped = SnapQuality(value);
            if (snapped == _encodeQuality)
            {
                return;
            }

            _encodeQuality = snapped;
            OnPropertyChanged(nameof(EncodeQuality));
        }
    }

    public IReadOnlyList<OptionViewModel<AudioChoice>> AudioOptions { get; }

    public OptionViewModel<AudioChoice> SelectedAudio
    {
        get => _selectedAudio;
        set
        {
            if (!IsEditable || ReferenceEquals(_selectedAudio, value))
            {
                return;
            }

            _selectedAudio = value;
            RefreshAll();
        }
    }

    // The audio controls are for a video that has an audio track; a silent video has nothing to choose.
    public bool IsAudioVisible => _media?.AudioCodec is not null;

    public IReadOnlyList<OptionViewModel<int>> AudioBitrateOptions { get; }

    public OptionViewModel<int> SelectedAudioBitrate
    {
        get => _selectedAudioBitrate;
        set
        {
            if (!IsEditable || ReferenceEquals(_selectedAudioBitrate, value))
            {
                return;
            }

            _selectedAudioBitrate = value;
            RefreshAll();
        }
    }

    // The bitrate only matters when the audio is re-encoded to AAC.
    public bool IsAudioBitrateVisible => IsAudioVisible && _selectedAudio.Value == AudioChoice.Aac;

    // Shown when the audio is kept as it is but the export must re-encode it (slow sections or another volume).
    public string? AudioNotice =>
        AudioActive && _selectedAudio.Value == AudioChoice.Original && (SlowCount > 0 || EffectiveVolume != DefaultVolume)
            ? L["Edit_AudioReencoded"]
            : null;

    // Shown when a slow section uses CPU frames: better quality, slower.
    public string? CpuNotice =>
        _timeline is not null && _timeline.Slow.Any(section => section.CpuFrames) ? L["Edit_CpuSlowNotice"] : null;

    // ---------- Export status ----------

    public bool IsExporting => _isExporting;

    /// <summary>Why the export cannot start now (the queue runs), or null.</summary>
    public string? ExportBlockReason => _gate.QueueRunning ? L["Edit_QueueRunning"] : null;

    /// <summary>Progress of the export, 0 to 1.</summary>
    public double Progress => _progress;

    public string? ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    public string? ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    /// <summary>Path of the last exported file, or null.</summary>
    public string? OutputPath
    {
        get => _outputPath;
        private set => SetProperty(ref _outputPath, value);
    }

    /// <summary>
    /// Folder of the export, or null for the folder of the source. The file name is the suggested one, made unique in this folder.
    /// </summary>
    public string? OutputFolder { get; set; }

    /// <summary>
    /// Open the folder of the export when it is done. It is the setting of the Enhance queue, shared with the Edit tab:
    /// setting it saves the setting for both.
    /// </summary>
    public bool OpenFolderWhenDone
    {
        get => _getOpenWhenDone?.Invoke() ?? false;
        set
        {
            _setOpenWhenDone?.Invoke(value);
            OnPropertyChanged(nameof(OpenFolderWhenDone));
        }
    }

    /// <summary>Called when the queue's setting changes, so the checkbox of the panel shows the new value.</summary>
    public void RefreshOpenFolderWhenDone() => OnPropertyChanged(nameof(OpenFolderWhenDone));

    public ICommand ExportCommand => _exportCommand;

    public ICommand CancelCommand => _cancelCommand;

    // ---------- Commands ----------

    // Sets one mark of the timeline from the panel, in seconds (null clears it). Ignored without a video or while exporting.
    private void SetMark(bool isIn, double? seconds)
    {
        var timeline = _timeline;
        if (timeline is null || !IsEditable)
        {
            return;
        }

        TimeSpan? time = seconds is { } value ? TimeSpan.FromSeconds(value) : null;
        if (isIn)
        {
            timeline.MarkIn = time;
        }
        else
        {
            timeline.MarkOut = time;
        }
    }

    private void AddSlow(object? parameter)
    {
        int factor = parameter switch
        {
            int value => value,
            string text when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) => parsed,
            _ => DefaultSlowFactor,
        };
        if (factor is 2 or 4)
        {
            _timeline?.AddSlow(factor);
        }
    }

    private void ToggleCpuFrames(object? parameter)
    {
        if (_timeline is null)
        {
            return;
        }

        int index = SlowIndex(parameter);
        if (index >= 0)
        {
            _timeline.SetCpuFrames(index, !_timeline.Slow[index].CpuFrames);
        }
    }

    // The index in Slow of a command parameter (int or numeric text), or -1 when it is not one.
    private int SlowIndex(object? parameter)
    {
        int index = parameter switch
        {
            int value => value,
            string text when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) => parsed,
            _ => -1,
        };
        return _timeline is not null && index >= 0 && index < _timeline.Slow.Count ? index : -1;
    }

    // ---------- Export ----------

    private void StartExport()
    {
        var media = _media;
        var timeline = _timeline;
        if (media is null || timeline is null || _isExporting || _gate.QueueRunning)
        {
            return;
        }

        // The request is built before the gate is taken: a failure here must not leave the edit gate held.
        EditRequest request;
        try
        {
            request = BuildRequest(media, timeline);
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
            return;
        }

        if (!_gate.TryBeginEdit())
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _exportCts = cts;
        _isExporting = true;
        ResultText = null;
        ErrorText = null;
        OutputPath = null;
        _progress = 0;
        ProgressText = L.Format("Edit_Progress", 0);
        RefreshAll();

        // Progress<T> captures the context of the UI, so the progress is reported there.
        var progress = new System.Progress<ProgressInfo>(OnExportProgress);
        _ = ExportAsync(request, progress, cts);
    }

    private async Task ExportAsync(EditRequest request, IProgress<ProgressInfo> progress, CancellationTokenSource cts)
    {
        try
        {
            ProcessResult result = await _service.EditAsync(request, progress, cts.Token);
            OutputPath = result.OutputPath;
            ResultText = L.Format("Edit_Done", result.OutputPath);
            if (OpenFolderWhenDone && _openFolder is not null)
            {
                try
                {
                    _openFolder(System.IO.Path.GetDirectoryName(result.OutputPath)!);
                }
                catch (Exception ex)
                {
                    ErrorText = ex.Message;
                }
            }
        }
        catch (OperationCanceledException)
        {
            ResultText = L["Edit_Cancelled"];
        }
        catch (ServiceException ex)
        {
            ErrorText = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
        }
        finally
        {
            _exportCts = null;
            _gate.EndEdit();
            _isExporting = false;
            ProgressText = null;
            RefreshAll();
        }
    }

    private void OnExportProgress(ProgressInfo info)
    {
        // A report that arrives after the export ended must not bring the text back.
        if (!_isExporting)
        {
            return;
        }

        _progress = info.Total > 0 ? Math.Clamp((double)info.Done / info.Total, 0, 1) : 0;
        ProgressText = L.Format("Edit_Progress", (int)Math.Floor(_progress * 100));
        OnPropertyChanged(nameof(Progress));
    }

    // Caller: the UI thread. The request is built from the state of the edit at the time of the click.
    private EditRequest BuildRequest(MediaInfo media, EditTimeline timeline)
    {
        TimeRange current = timeline.Current;
        var slow = timeline.VisibleSlow
            .Select(section => (section.Range.Start, section.Range.End, section.Factor, section.CpuFrames))
            .ToList();
        (int X, int Y, int W, int H)? crop = _cropPreset == CropPreset.Original ? null : _cropRect;

        // The suggested name, moved to OutputFolder when it is set (made unique there).
        string output = _service.SuggestEditPath(media.Path);
        if (OutputFolder is { Length: > 0 } folder)
        {
            output = Engine.OutputNaming.MakeUnique(System.IO.Path.Combine(folder, System.IO.Path.GetFileName(output)));
        }

        return new EditRequest(
            media,
            output,
            current.Start,
            current.End - current.Start,
            slow,
            _slowAudio,
            crop,
            EffectiveVolume,
            _selectedCodec.Value,
            _encodeQuality,
            _selectedAudio.Value,
            _selectedAudioBitrate.Value,
            false);
    }

    // ---------- Frame ----------

    // Each seek cancels the frame still waiting for its debounce, so only the last position is extracted.
    private void ScheduleFrame()
    {
        _frameCts?.Cancel();
        _frameCts = null;

        var media = _media;
        if (media is null)
        {
            FramePath = null;
            return;
        }

        var cts = new CancellationTokenSource();
        _frameCts = cts;
        _ = RefreshFrameAsync(media.Path, TimeSpan.FromSeconds(_cursorSeconds), cts.Token);
    }

    private async Task RefreshFrameAsync(string path, TimeSpan at, CancellationToken cancel)
    {
        try
        {
            await Task.Delay(_frameDebounce, cancel);
            string frame = await _frameAt(path, at, cancel);
            if (!cancel.IsCancellationRequested)
            {
                string? previous = FramePath;
                FramePath = frame;
                // The binding has read the new picture: the file it replaces is no longer needed.
                if (previous is not null && previous != frame)
                {
                    DeleteFrameFile(previous);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // A newer seek or an open replaced this request.
        }
        catch (ServiceException ex)
        {
            ErrorText = ex.Message;
        }
        catch (Exception ex)
        {
            // No frame for this position: the picture is cleared and the error says why.
            FramePath = null;
            ErrorText = ex.Message;
        }
    }

    // A frame file still open or already gone stays where it is: the next publish or the next start removes it.
    private static void DeleteFrameFile(string path)
    {
        try
        {
            System.IO.File.Delete(path);
        }
        catch (System.IO.IOException)
        {
            // Still in use, or already removed.
        }
    }

    private static Func<string, TimeSpan, CancellationToken, Task<string>> WithToken(Func<string, TimeSpan, Task<string>> frameAt)
    {
        ArgumentNullException.ThrowIfNull(frameAt);
        return (path, at, _) => frameAt(path, at);
    }

    // ---------- State ----------

    // Caller: the UI thread. True while an open with this generation may still replace the video.
    private bool IsCurrentOpen(int generation) => generation == _openGeneration && !_isExporting;

    private bool AudioActive => _media?.AudioCodec is not null && _selectedAudio.Value != AudioChoice.None;

    private int EffectiveVolume => AudioActive ? _volume : DefaultVolume;

    private int SlowCount => _timeline?.Slow.Count ?? 0;

    // Caller: the UI thread. The trim or the marks changed: the cursor moves into the visible range, then only what the
    // change touches is told. The slow list is rebuilt only when it changed.
    private void OnTimelineChanged()
    {
        CursorSeconds = _cursorSeconds;

        var timeline = _timeline;
        if (timeline is null)
        {
            RefreshAll();
            return;
        }

        bool trimChanged = timeline.Current != _shownRange || timeline.CanUndoTrim != _shownCanUndoTrim;
        bool slowChanged = !timeline.Slow.SequenceEqual(_shownSlow);
        if (slowChanged)
        {
            _slowItems = BuildSlowItems();
            OnPropertyChanged(nameof(SlowItems));
        }

        OnPropertyChanged(nameof(MarkInSeconds));
        OnPropertyChanged(nameof(MarkOutSeconds));
        if (trimChanged || slowChanged)
        {
            OnPropertyChanged(nameof(RangeStart));
            OnPropertyChanged(nameof(RangeEnd));
            OnPropertyChanged(nameof(Sections));
            OnPropertyChanged(nameof(HasChanges));
            OnPropertyChanged(nameof(AudioNotice));
            OnPropertyChanged(nameof(CpuNotice));
        }

        TakeTimelineSnapshot();
        RaiseTimelineCommands();
    }

    // Caller: the UI thread. The language changed: every option list shows its labels again.
    private void RelabelOptions()
    {
        foreach (var option in new[] { _codecHevc, _codecH264, _codecAv1 })
        {
            option.RelabelAll();
        }
        foreach (var option in AudioOptions)
        {
            option.RelabelAll();
        }
        foreach (var option in AudioBitrateOptions)
        {
            option.RelabelAll();
        }
        foreach (var option in SlowAudioOptions)
        {
            option.RelabelAll();
        }
        foreach (var option in CropPresetOptions)
        {
            option.RelabelAll();
        }
    }

    /// <summary>Called when the AV1 probe changed: the codec choices are rebuilt, so AV1 shows up when it is available.</summary>
    public void RefreshCodecs()
    {
        RefreshCodecOptions();
        OnPropertyChanged(nameof(CodecOptions));
        OnPropertyChanged(nameof(SelectedCodec));
        OnPropertyChanged(nameof(CodecTip));
        RaiseCommands();
    }

    // Caller: the UI thread. Rebuilds the derived lists, then tells the bindings and the commands.
    private void RefreshAll()
    {
        RefreshCodecOptions();
        _slowItems = BuildSlowItems();
        TakeTimelineSnapshot();
        OnAllPropertiesChanged();
        RaiseCommands();
    }

    // Caller: the UI thread. Remembers the trim and the slow sections the lists were built from.
    private void TakeTimelineSnapshot()
    {
        _shownRange = _timeline?.Current;
        _shownCanUndoTrim = _timeline?.CanUndoTrim ?? false;
        _shownSlow = _timeline?.Slow.ToList() ?? new List<SlowMark>();
    }

    // The commands whose CanExecute depends on the marks, the trim or the slow sections.
    private void RaiseTimelineCommands()
    {
        _trimCommand.RaiseCanExecuteChanged();
        _undoTrimCommand.RaiseCanExecuteChanged();
        _addSlowCommand.RaiseCanExecuteChanged();
        _removeSlowCommand.RaiseCanExecuteChanged();
        _toggleCpuFramesCommand.RaiseCanExecuteChanged();
    }

    // True when H.264 is off for the export size as it is now.
    private bool H264Blocked()
    {
        (int width, int height) = ExportSize();
        return CodecRules.H264Block(width, height, false, L) is not null;
    }

    private IReadOnlyList<SlowItemViewModel> BuildSlowItems()
    {
        var timeline = _timeline;
        if (timeline is null)
        {
            return Array.Empty<SlowItemViewModel>();
        }

        var items = new List<SlowItemViewModel>();
        for (int index = 0; index < timeline.Slow.Count; index++)
        {
            items.Add(new SlowItemViewModel(index, timeline.Slow[index], SetSlowCpuFrames));
        }
        return items;
    }

    private void SetSlowCpuFrames(int index, bool cpu)
    {
        if (_timeline is not null && index >= 0 && index < _timeline.Slow.Count)
        {
            _timeline.SetCpuFrames(index, cpu);
        }
    }

    private void RaiseCommands()
    {
        _markInCommand.RaiseCanExecuteChanged();
        _markOutCommand.RaiseCanExecuteChanged();
        _trimCommand.RaiseCanExecuteChanged();
        _undoTrimCommand.RaiseCanExecuteChanged();
        _addSlowCommand.RaiseCanExecuteChanged();
        _removeSlowCommand.RaiseCanExecuteChanged();
        _toggleCpuFramesCommand.RaiseCanExecuteChanged();
        _exportCommand.RaiseCanExecuteChanged();
        _cancelCommand.RaiseCanExecuteChanged();
    }

    // The codec choices as the queue rows offer them: H.264 is blocked by the export size and by HDR (never set here),
    // AV1 is listed only while the service has it.
    private void RefreshCodecOptions()
    {
        (int width, int height) = ExportSize();
        string? block = CodecRules.H264Block(width, height, false, L);
        _codecH264.Update(block is null, block, visible: true);
        _codecHevc.Update(true, null, visible: true);
        _codecAv1.Update(true, null, visible: true);

        bool offered = _av1Available();
        if (offered != _codecOptions.Contains(_codecAv1))
        {
            _codecOptions = offered
                ? new List<OptionViewModel<CodecChoice>> { _codecHevc, _codecH264, _codecAv1 }
                : new List<OptionViewModel<CodecChoice>> { _codecHevc, _codecH264 };
        }

        if (!_codecOptions.Contains(_selectedCodec) || !_selectedCodec.IsEnabled)
        {
            _selectedCodec = _codecHevc;
        }
    }

    // The export size: the crop when there is one, else the picture.
    private (int Width, int Height) ExportSize() =>
        _media is { } media && _cropPreset == CropPreset.Original
            ? (media.Width, media.Height)
            : (_cropRect.W, _cropRect.H);

    private static int SnapVolume(int value) =>
        Math.Clamp((int)Math.Round(value / 10.0, MidpointRounding.AwayFromZero) * 10, 0, MaxVolume);

    private static int SnapQuality(int value) =>
        Math.Clamp((int)Math.Round(value / 10.0, MidpointRounding.AwayFromZero) * 10, 10, 100);

    private static string JoinTips<T>(IEnumerable<OptionViewModel<T>> options) =>
        string.Join(TipSeparator, options.Where(option => option.IsVisible).Select(option => option.Tip));
}
