using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;

namespace RtxEnhancer.App.ViewModels;

// Which choice of a video export changed (see VideoExportOptions.Changed).
public enum VideoExportChange { Codec, Quality, Audio, AudioBitrate }

// The codec, quality, audio and audio bitrate of a video export. The queue rows and the Edit tab each own one and bind
// it as the DataContext of VideoExportControls. The owner gives what the choices depend on (the kind of the file, its
// size, HDR, AV1 and audio), and says when it changed the options in bulk (Refresh). The caller holds the gate that
// is passed in when it changes the options.
public sealed class VideoExportOptions : ObservableObject
{
    public const int DefaultEncodeQuality = 80;
    public const int DefaultAudioBitrateKbps = 192;
    private static readonly int[] AudioBitrates = [96, 128, 160, 192, 256, 320];

    private readonly Localizer _localizer;
    private readonly object _gate;
    private readonly Func<bool> _isEditable;

    private readonly OptionViewModel<CodecChoice> _codecHevc;
    private readonly OptionViewModel<CodecChoice> _codecH264;
    private readonly OptionViewModel<CodecChoice> _codecAv1;
    private readonly OptionViewModel<AudioChoice> _audioOriginal;
    private readonly OptionViewModel<AudioChoice> _audioAac;
    private readonly OptionViewModel<AudioChoice> _audioNone;
    private readonly OptionViewModel<int> _audioBitrateDefault;

    // The codec choices offered now: AV1 is in it only while the service has it (see SetAv1Offered).
    private IReadOnlyList<OptionViewModel<CodecChoice>> _codecOptions;
    private OptionViewModel<CodecChoice> _selectedCodec;
    private int _encodeQuality = DefaultEncodeQuality;
    private OptionViewModel<AudioChoice> _selectedAudio;
    private OptionViewModel<int> _selectedAudioBitrate;
    private bool _isVideo;
    private bool _hasAudio;

    // context: the context of the owner, so that the notifications reach the same thread as its own.
    // gate: the lock the owner takes when it changes the options. isEditable: whether the owner lets them change now.
    public VideoExportOptions(Localizer localizer, SynchronizationContext? context, object gate, Func<bool> isEditable)
        : base(context)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(isEditable);

        _localizer = localizer;
        _gate = gate;
        _isEditable = isEditable;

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
    }

    // Raised after the owner's choice changed, from the setters. The owner runs its own follow-up (refresh, preview...).
    public event Action<VideoExportChange>? Changed;

    private Localizer L => _localizer;

    // ---------- Codec ----------

    // HEVC, H.264, and AV1 when the service offers it.
    public IReadOnlyList<OptionViewModel<CodecChoice>> CodecOptions => _codecOptions;

    // A choice that cannot be used for this file is not taken: its reason is shown on it.
    public OptionViewModel<CodecChoice> SelectedCodec
    {
        get => _selectedCodec;
        set
        {
            lock (_gate)
            {
                if (!_isEditable() || ReferenceEquals(_selectedCodec, value) || !_codecOptions.Contains(value) || !value.IsEnabled)
                {
                    return;
                }
                _selectedCodec = value;
                Changed?.Invoke(VideoExportChange.Codec);
            }
        }
    }

    // The tip of the codec choices: each visible choice explains itself.
    public string CodecTip => JoinTips(_codecOptions);

    // ---------- Quality ----------

    // Video quality, 10..100 in steps of 10. Only the codecs that take a quality use it.
    public int EncodeQuality
    {
        get => _encodeQuality;
        set
        {
            lock (_gate)
            {
                if (!_isEditable())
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
                Changed?.Invoke(VideoExportChange.Quality);
            }
        }
    }

    // ---------- Audio ----------

    public IReadOnlyList<OptionViewModel<AudioChoice>> AudioOptions { get; }

    public OptionViewModel<AudioChoice> SelectedAudio
    {
        get => _selectedAudio;
        set
        {
            lock (_gate)
            {
                if (!_isEditable() || ReferenceEquals(_selectedAudio, value))
                {
                    return;
                }
                _selectedAudio = value;
                Changed?.Invoke(VideoExportChange.Audio);
            }
        }
    }

    // The audio controls are for a video that has an audio track; a picture or a silent video has nothing to choose.
    public bool IsAudioVisible => _isVideo && _hasAudio;

    public IReadOnlyList<OptionViewModel<int>> AudioBitrateOptions { get; }

    public OptionViewModel<int> SelectedAudioBitrate
    {
        get => _selectedAudioBitrate;
        set
        {
            lock (_gate)
            {
                if (!_isEditable() || ReferenceEquals(_selectedAudioBitrate, value))
                {
                    return;
                }
                _selectedAudioBitrate = value;
                Changed?.Invoke(VideoExportChange.AudioBitrate);
            }
        }
    }

    // The bitrate only matters when the audio is re-encoded to AAC: Original and None do not use it.
    public bool IsAudioBitrateVisible => IsAudioVisible && _selectedAudio.Value == AudioChoice.Aac;

    // ---------- Owner calls (caller holds the owner's gate) ----------

    // Lists AV1 only while the service offers it. A selected AV1 that goes away returns to HEVC.
    public void SetAv1Offered(bool offered)
    {
        lock (_gate)
        {
            if (offered == _codecOptions.Contains(_codecAv1))
            {
                return;
            }
            // The list is replaced, not edited, so the binding of the codec choice sees the new list.
            _codecOptions = offered
                ? new List<OptionViewModel<CodecChoice>> { _codecHevc, _codecH264, _codecAv1 }
                : new List<OptionViewModel<CodecChoice>> { _codecHevc, _codecH264 };
            if (SyncSelection())
            {
                OnPropertyChanged(nameof(SelectedCodec));
            }
            OnPropertyChanged(nameof(CodecOptions));
            OnPropertyChanged(nameof(CodecTip));
        }
    }

    // The kind, size and HDR choice of the file. H.264 is off for a size over its limit and with HDR (10 bits), and the
    // codec choices follow. The choices are told only when their state changed.
    public void SetSource(bool isVideo, bool hasAudio, int width, int height, bool hdr)
    {
        lock (_gate)
        {
            _isVideo = isVideo;
            _hasAudio = hasAudio;
            var before = CodecStates();

            string? block = CodecRules.H264Block(width, height, hdr, L);
            _codecH264.Update(block is null, block, visible: isVideo);
            _codecHevc.Update(true, null, visible: isVideo);
            // AV1 has no size limit below the one of HEVC: it is always enabled where it is offered.
            _codecAv1.Update(true, null, visible: isVideo);

            if (SyncSelection())
            {
                OnPropertyChanged(nameof(SelectedCodec));
            }
            if (!CodecStates().SequenceEqual(before))
            {
                OnPropertyChanged(nameof(CodecOptions));
                OnPropertyChanged(nameof(CodecTip));
            }
        }
    }

    // A row without a file: its codec choices are hidden and cannot be chosen.
    public void HideCodecs()
    {
        lock (_gate)
        {
            _isVideo = false;
            _hasAudio = false;
            foreach (var option in _codecOptions)
            {
                option.Update(false, null, visible: false);
            }
        }
    }

    // The defaults of a new file: HEVC, the default quality and bitrate. The audio goes back to Original.
    public void Reset()
    {
        lock (_gate)
        {
            _selectedCodec = _codecHevc;
            _encodeQuality = DefaultEncodeQuality;
            _selectedAudio = _audioOriginal;
            _selectedAudioBitrate = _audioBitrateDefault;
        }
    }

    // Copies the quality and the audio of the source; the codec too when withCodec. Nothing is announced: the owner refreshes.
    public void CopyFrom(VideoExportOptions source, bool withCodec)
    {
        lock (_gate)
        {
            _encodeQuality = source._encodeQuality;
            _selectedAudio = AudioOptions.Single(o => o.Value == source._selectedAudio.Value);
            _selectedAudioBitrate = AudioBitrateOptions.Single(o => o.Value == source._selectedAudioBitrate.Value);
            if (withCodec)
            {
                // AV1 is not offered here when the service lacks it: the choice falls back to HEVC.
                _selectedCodec = _codecOptions.FirstOrDefault(o => o.Value == source._selectedCodec.Value) ?? _codecHevc;
            }
        }
    }

    // The language changed: every label is read again and the choices tell it.
    public void Relabel()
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
        Refresh();
    }

    // Tells the bindings that every choice may have changed. The owner calls it after it changed the options in bulk.
    public void Refresh() => OnAllPropertiesChanged();

    // ---------- Helpers ----------

    // Caller holds the gate. A selected choice that is no longer listed, or is disabled, goes back to HEVC.
    // Returns true when the selection changed.
    private bool SyncSelection()
    {
        if (_codecOptions.Contains(_selectedCodec) && _selectedCodec.IsEnabled)
        {
            return false;
        }
        _selectedCodec = _codecHevc;
        return true;
    }

    private (bool Enabled, string? Reason, bool Visible)[] CodecStates() =>
        new[] { _codecHevc, _codecH264, _codecAv1 }.Select(o => (o.IsEnabled, o.DisabledReason, o.IsVisible)).ToArray();

    // Snaps to a step of ten within 10..100. The same snap as the rest of the sliders of the export.
    internal static int SnapQuality(int value) =>
        Math.Clamp((int)Math.Round(value / 10.0, MidpointRounding.AwayFromZero) * 10, 10, 100);

    // The tips of the visible choices of a group, one under the other. Used by the tooltips of the groups of the row.
    internal const string TipSeparator = "\n\n";

    internal static string JoinTips<T>(IEnumerable<OptionViewModel<T>> options) =>
        string.Join(TipSeparator, options.Where(option => option.IsVisible).Select(option => option.Tip));
}
