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
            return string.Join(separator, name, size, fps, media.FormatName, audio);
        }
    }
}
