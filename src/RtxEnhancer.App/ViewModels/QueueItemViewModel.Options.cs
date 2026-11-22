using System.Globalization;
using System.IO;
using System.Windows.Input;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;

namespace RtxEnhancer.App.ViewModels;

// The options of one row as the settings panel reads and sets them.
public sealed partial class QueueItemViewModel
{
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

    // "Limpiar imagen": VSR cleans the frames of a video at 1x. Unticked, the frames are not touched and only the
    // FPS is added. Only 1x of a video can change it; every other choice always cleans.
    public bool CleanImage
    {
        get
        {
            lock (_host.Gate)
            {
                return !IsCleanImageEditable || _cleanImage;
            }
        }
        set
        {
            lock (_host.Gate)
            {
                if (!IsCleanImageEditable || _cleanImage == value)
                {
                    return;
                }
                _cleanImage = value;
                OptionChanged(affectsPreview: true);
            }
        }
    }

    public bool IsCleanImageEditable
    {
        get
        {
            lock (_host.Gate)
            {
                return IsEditable && CleanImageApplies;
            }
        }
    }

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

    // The tooltip of a group of choices explains every choice of the group, not only the selected one, so the user
    // can compare them without opening the list.
    public string QualityTip => JoinTips(QualityOptions);

    public string CodecTip => JoinTips(CodecOptions);

    public string MethodTip =>
        L["Option_MethodVsrTip"] + TipSeparator + L["Option_MethodGenerativeTip"] + TipSeparator + L["Option_MethodMixedTip"];

    private const string TipSeparator = "\n\n";

    private static string JoinTips<T>(IEnumerable<OptionViewModel<T>> options) =>
        string.Join(TipSeparator, options.Where(option => option.IsVisible).Select(option => option.Tip));

    // The generative method has no quality levels: its result does not depend on them. The mixed method is the one
    // exception: it sets the VSR half, which does take the quality.
    public bool IsQualityEnabled => EffectiveScale().Kind != ScaleKind.None && EffectiveMethod() != MethodChoice.Generative;

    public IReadOnlyList<OptionViewModel<MethodChoice>> MethodOptions { get; }

    public OptionViewModel<MethodChoice> SelectedMethod
    {
        get => _selectedMethod;
        set
        {
            lock (_host.Gate)
            {
                // A choice that cannot be used for this row is not taken: its reason is shown on it.
                if (!IsEditable || ReferenceEquals(_selectedMethod, value) || !value.IsEnabled)
                {
                    return;
                }
                _selectedMethod = value;
                OptionChanged(affectsPreview: true);
            }
        }
    }

    // Unticked 1x of a video uses no method at all (see EffectiveScale), so there is nothing to choose.
    public bool IsMethodEditable
    {
        get
        {
            lock (_host.Gate)
            {
                return IsEditable && EffectiveScale().Kind != ScaleKind.None;
            }
        }
    }

    // The warning beside the method choice: the generative model is slower and changes details. The mixed method runs it too.
    public bool IsGenerativeModelSelected
    {
        get
        {
            lock (_host.Gate)
            {
                return EffectiveMethod() is MethodChoice.Generative or MethodChoice.Mixed;
            }
        }
    }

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
                // Unticked 1x only makes sense when frames are added; without them the image is cleaned again.
                if (value.Value is null && EffectiveScale().Kind == ScaleKind.None)
                {
                    _cleanImage = true;
                }
                OptionChanged(affectsPreview: true);
            }
        }
    }

    // HEVC, H.264, and AV1 when the service offers it. Rebuilt by SyncCodecOptions, which raises its PropertyChanged.
    public IReadOnlyList<OptionViewModel<CodecChoice>> CodecOptions => _codecOptions;

    public OptionViewModel<CodecChoice> SelectedCodec
    {
        get => _selectedCodec;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable || ReferenceEquals(_selectedCodec, value) || !_codecOptions.Contains(value))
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

    // The quality of the picture: JPG always has it; WebP has it unless it is lossless (then the encoding is exact).
    public bool IsImageQualityVisible
    {
        get
        {
            if (!IsImage)
            {
                return false;
            }
            var format = EffectiveImageFormat();
            return format == ImageFormatChoice.Jpg || (format == ImageFormatChoice.WebP && !_lossless);
        }
    }

    // Quality of the picture, 10..100 in steps of 10. Like the other sliders, the value is snapped to a step.
    public int ImageQuality
    {
        get => _imageQuality;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable)
                {
                    return;
                }
                _imageQuality = SnapQuality(value);
                OptionChanged(affectsPreview: false);
            }
        }
    }

    // "Sin pérdida": WebP pictures only. Ticked, the picture is encoded exactly and ImageQuality is not used.
    public bool IsLosslessVisible => IsImage && EffectiveImageFormat() == ImageFormatChoice.WebP;

    public bool Lossless
    {
        get => _lossless;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable)
                {
                    return;
                }
                _lossless = value;
                OptionChanged(affectsPreview: false);
            }
        }
    }

    // Quality of the video, 10..100 in steps of 10. Only the codecs that take a quality use it.
    public int EncodeQuality
    {
        get => _encodeQuality;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable)
                {
                    return;
                }
                _encodeQuality = SnapQuality(value);
                OptionChanged(affectsPreview: false);
            }
        }
    }

    // Mixed only: the share of the generative result, 10..90 in steps of 10. Like the other sliders, the value is snapped.
    public int MixIntensity
    {
        get => _mixIntensity;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable)
                {
                    return;
                }
                _mixIntensity = SnapMixIntensity(value);
                OptionChanged(affectsPreview: true);
            }
        }
    }

    // SDR to HDR10 conversion of a video, the last step of its job. Only a video can take it, and only while the
    // service offers it: a row ticked when it stops being offered is unticked (see SyncHdrAvailability).
    public bool Hdr
    {
        get => _hdr;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable || (value && !IsVideo) || (value && !HdrOffered))
                {
                    return;
                }
                _hdr = value;
                OptionChanged(affectsPreview: false);
            }
        }
    }

    // The four settings of the conversion. They do not change a preview: a preview is never HDR.
    public int HdrContrast
    {
        get => _hdrContrast;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable)
                {
                    return;
                }
                _hdrContrast = SnapHdr(value, 0, 200, 10);
                OptionChanged(affectsPreview: false);
            }
        }
    }

    public int HdrSaturation
    {
        get => _hdrSaturation;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable)
                {
                    return;
                }
                _hdrSaturation = SnapHdr(value, 0, 200, 10);
                OptionChanged(affectsPreview: false);
            }
        }
    }

    public int HdrMiddleGray
    {
        get => _hdrMiddleGray;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable)
                {
                    return;
                }
                _hdrMiddleGray = SnapHdr(value, 10, 100, 10);
                OptionChanged(affectsPreview: false);
            }
        }
    }

    public int HdrMaxNits
    {
        get => _hdrMaxNits;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable)
                {
                    return;
                }
                _hdrMaxNits = SnapHdr(value, 400, 2000, 100);
                OptionChanged(affectsPreview: false);
            }
        }
    }

    // The conversion is for a video; the choice is shown only for one. Disabled with its reason when the service lacks it.
    public bool IsHdrVisible => IsVideo;

    public bool IsHdrEnabled
    {
        get
        {
            lock (_host.Gate)
            {
                return HdrOffered;
            }
        }
    }

    public string? HdrDisabledReason
    {
        get
        {
            lock (_host.Gate)
            {
                return HdrBlock();
            }
        }
    }

    // The four sliders and the note about the preview: only while the conversion is ticked.
    public bool IsHdrSettingsVisible
    {
        get
        {
            lock (_host.Gate)
            {
                return HdrApplies;
            }
        }
    }

    // Snaps to the step and clamps to the range. The ranges and steps are the engine's (the same as its checks).
    private static int SnapHdr(int value, int min, int max, int step) =>
        Math.Clamp((int)Math.Round(value / (double)step, MidpointRounding.AwayFromZero) * step, min, max);

    // The intensity is only read by the mixed method: the slider is shown with it.
    public bool IsMixIntensityVisible
    {
        get
        {
            lock (_host.Gate)
            {
                return EffectiveMethod() == MethodChoice.Mixed;
            }
        }
    }

    public IReadOnlyList<OptionViewModel<AudioChoice>> AudioOptions { get; }

    public OptionViewModel<AudioChoice> SelectedAudio
    {
        get => _selectedAudio;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable || ReferenceEquals(_selectedAudio, value))
                {
                    return;
                }
                _selectedAudio = value;
                OptionChanged(affectsPreview: false);
            }
        }
    }

    // The audio controls are for a video that has an audio track; a picture or a silent video has nothing to choose.
    public bool IsAudioVisible => IsVideo && _media?.AudioCodec is not null;

    public IReadOnlyList<OptionViewModel<int>> AudioBitrateOptions { get; }

    public OptionViewModel<int> SelectedAudioBitrate
    {
        get => _selectedAudioBitrate;
        set
        {
            lock (_host.Gate)
            {
                if (!IsEditable || ReferenceEquals(_selectedAudioBitrate, value))
                {
                    return;
                }
                _selectedAudioBitrate = value;
                OptionChanged(affectsPreview: false);
            }
        }
    }

    // The bitrate only matters when the audio is re-encoded to AAC: Original and None do not use it.
    public bool IsAudioBitrateVisible => IsAudioVisible && _selectedAudio.Value == AudioChoice.Aac;

    private static int SnapQuality(int value) =>
        Math.Clamp((int)Math.Round(value / 10.0, MidpointRounding.AwayFromZero) * 10, 10, 100);

    private static int SnapMixIntensity(int value) =>
        Math.Clamp((int)Math.Round(value / 10.0, MidpointRounding.AwayFromZero) * 10, 10, 90);

    public string? AlphaWarning =>
        _media is { Kind: MediaKind.Image, HasAlpha: true } && EffectiveImageFormat() == ImageFormatChoice.Jpg
            ? L["Msg_AlphaWarning"]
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
            string size = L.Format("Option_Size", media.Width, media.Height);
            string separator = L["Queue_Separator"];
            if (media.Kind == MediaKind.Image)
            {
                var parts = new List<string> { name, size, media.FormatName };
                if (media.HasAlpha)
                {
                    parts.Add(L["Option_WithAlpha"]);
                }
                return string.Join(separator, parts);
            }

            string fps = media.IsVariableFps
                ? L.Format("Option_FpsVariable", media.Fps)
                : L.Format("Option_FpsValue", media.Fps);
            string audio = media.AudioCodec is { } codec ? L.Format("Option_Audio", codec) : L["Option_NoAudio"];
            var videoParts = new List<string> { name, size, fps };
            if (media.IsInterlaced)
            {
                videoParts.Add(L["Option_Interlaced"]);
            }
            videoParts.Add(media.FormatName);
            videoParts.Add(audio);
            return string.Join(separator, videoParts);
        }
    }
}
