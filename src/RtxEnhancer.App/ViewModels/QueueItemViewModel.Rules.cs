using System.Globalization;
using System.IO;
using System.Windows.Input;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;
using Engine = RtxEnhancer.Engine;
using QualityPreset = RtxEnhancer.Engine.QualityPreset;

namespace RtxEnhancer.App.ViewModels;

// The rules behind the options of one row: which choices exist, the output size, the suggested name and what blocks a run. The caller holds the gate.
public sealed partial class QueueItemViewModel
{
    // ---------- Internals (caller holds the gate) ----------

    private void ApplyMedia(MediaInfo info)
    {
        _media = info;
        _state = QueueItemState.Queued;
        ClearError();
        _selectedScale = _scale2x;
        _cleanImage = true;
        _selectedQuality = _qualityDefault;
        _selectedFps = _fpsOriginal;
        Export.Reset();
        _selectedFormat = _formatSame;
        _selectedMethod = _methodVsr;
        _imageQuality = DefaultImageQuality;
        _mixIntensity = DefaultMixIntensity;
        _hdr = false;
        _hdrContrast = DefaultHdrContrast;
        _hdrSaturation = DefaultHdrSaturation;
        _hdrMiddleGray = DefaultHdrMiddleGray;
        _hdrMaxNits = DefaultHdrMaxNits;
        _lossless = false;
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
        SyncHdrAvailability();
        SyncCodecOptions();
        if (_media is null)
        {
            HideOptions();
        }
        else
        {
            RefreshMethodOptions();
            RefreshScaleOptions();
            RefreshFpsOptions();
            RefreshSize();
            RefreshCodecOptions();
            RefreshFormatOptions();
        }
        RefreshSuggestedName();
        OnAllPropertiesChanged();
        Export.Refresh();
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
        foreach (var option in MethodOptions)
        {
            option.Update(false, null, visible: false);
        }
        foreach (var option in PresetOptions)
        {
            option.Update(false, null, visible: false);
        }
        foreach (var option in FpsOptions)
        {
            option.Update(false, null, visible: false);
        }
        Export.HideCodecs();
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
            return L["Header_Starting"];
        }
        return _host.Startup.VsrAvailable ? null : _host.Startup.VsrReason ?? L["Msg_VsrUnavailable"];
    }

    // What blocks the service as a whole: the startup is not done, or it failed.
    private string? StartupBlock()
    {
        if (_host.StartupError is not null)
        {
            return _host.StartupError;
        }
        if (_host.Startup is null)
        {
            return L["Header_Starting"];
        }
        return null;
    }

    // Why the generative method cannot be used for this row, or null. The size rule is the service's own.
    private string? GenerativeBlock()
    {
        if (StartupBlock() is { } startupBlock)
        {
            return startupBlock;
        }
        if (!_host.Startup!.GenerativeAvailable)
        {
            return L.Format("Msg_GenerativeUnavailable", _host.Startup.GenerativeReason ?? L["Err_Unknown"]);
        }
        try
        {
            // Input size check only: a 1x size is always allowed when the input is.
            _host.Service.ComputeSize(_media!, new ScaleChoice(ScaleKind.Factor, 1), MethodChoice.Generative);
            return null;
        }
        catch (ServiceException ex)
        {
            return ex.Message;
        }
    }

    private string? FrucBlock()
    {
        if (_host.StartupError is not null)
        {
            return _host.StartupError;
        }
        if (_host.Startup is null)
        {
            return L["Header_Starting"];
        }
        return _host.Startup.FrucAvailable ? null : _host.Startup.FrucReason ?? L["Msg_FrucUnavailable"];
    }

    // True for the only choice where "Limpiar imagen" can be changed: 1x of a video.
    private bool CleanImageApplies => IsVideo && _selectedScale.Value is { Kind: ScaleKind.Factor, Factor: 1 };

    // The scale the engine gets. Unticked 1x of a video means no VSR (ScaleKind.None); otherwise the selected scale.
    private ScaleChoice EffectiveScale() =>
        CleanImageApplies && !_cleanImage ? new ScaleChoice(ScaleKind.None) : _selectedScale.Value;

    // The method the engine gets: none is used when nothing is scaled, so the request carries VSR then.
    private MethodChoice EffectiveMethod() =>
        EffectiveScale().Kind == ScaleKind.None ? MethodChoice.Vsr : _selectedMethod.Value;

    // The engine's method of a method choice. Same mapping as the service's request (EnhancerService.ToEngineMethod).
    private static Engine.UpscaleMethod EngineMethod(MethodChoice method) => method switch
    {
        MethodChoice.Generative => Engine.UpscaleMethod.Generative,
        MethodChoice.Mixed => Engine.UpscaleMethod.Mixed,
        _ => Engine.UpscaleMethod.Vsr,
    };

    // The scale choices need VSR, unless the generative method is the one in use: then only the startup must be done.
    private string? ScaleBlock() =>
        EffectiveMethod() == MethodChoice.Generative ? StartupBlock() : VsrBlock();

    private void RefreshMethodOptions()
    {
        _methodVsr.Update(true, null, visible: true);
        string? generativeBlock = GenerativeBlock();
        _methodGenerative.Update(generativeBlock is null, generativeBlock, visible: true);
        // Mixed runs the generative model and VSR: its reason is the generative one when that blocks it, else the VSR one.
        string? mixedBlock = generativeBlock ?? VsrBlock();
        _methodMixed.Update(mixedBlock is null, mixedBlock, visible: true);

        // Each preset follows the method it sets: Fast the VSR one, Balanced the mixed one, Quality the generative one.
        _presetFast.Update(_methodVsr.IsEnabled, _methodVsr.DisabledReason, visible: true);
        _presetBalanced.Update(_methodMixed.IsEnabled, _methodMixed.DisabledReason, visible: true);
        _presetQuality.Update(_methodGenerative.IsEnabled, _methodGenerative.DisabledReason, visible: true);

    }

    private void RefreshScaleOptions()
    {
        string? block = ScaleBlock();
        foreach (var option in ScaleOptions)
        {
            switch (option.Value.Kind)
            {
                case ScaleKind.Factor:
                    if (block is not null)
                    {
                        option.Update(false, block, visible: true);
                    }
                    else
                    {
                        try
                        {
                            _host.Service.ComputeSize(_media!, option.Value, EffectiveMethod());
                            option.Update(true, null, visible: true);
                        }
                        catch (ServiceException ex)
                        {
                            option.Update(false, ex.Message, visible: true);
                        }
                    }
                    break;

                case ScaleKind.Exact:
                    option.Update(block is null, block, visible: true);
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

        if (EffectiveScale().Kind != ScaleKind.None && !_selectedScale.IsEnabled)
        {
            _outputSizeText = _selectedScale.DisabledReason ?? L["Msg_ExactInvalid"];
            _outputSizeIsError = true;
            return;
        }

        var scale = CurrentScaleChoice();
        if (scale is null)
        {
            _outputSizeText = L["Msg_ExactInvalid"];
            _outputSizeIsError = true;
            return;
        }

        try
        {
            var size = _host.Service.ComputeSize(_media, scale, EffectiveMethod());
            _size = size;
            _outputSizeText = L.Format("Settings_OutputSize", size.Width, size.Height);
        }
        catch (ServiceException ex)
        {
            _outputSizeText = ex.Message;
            _outputSizeIsError = true;
        }
    }

    // The codec list holds AV1 only while the service offers it. A row on AV1 whose AV1 went away returns to HEVC.
    // The list is replaced, not edited, so the binding of the codec choice sees the new list.
    private void SyncCodecOptions() => Export.SetAv1Offered(_host.Av1Available);

    // The H.264 limit and the kind of the file reach the codec choices of the export (see VideoExportOptions.SetSource).
    private void RefreshCodecOptions()
    {
        // An unknown size is 0 x 0: it never passes the size limit, and HDR still blocks H.264.
        (int Width, int Height) size = _size ?? (0, 0);
        Export.SetSource(IsVideo, _media?.AudioCodec is not null, size.Width, size.Height, HdrApplies);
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
            return EffectiveScale();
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
        if (EffectiveScale().Kind != ScaleKind.None && !_selectedScale.IsEnabled)
        {
            return _selectedScale.DisabledReason ?? L["Msg_ExactInvalid"];
        }
        if ((EffectiveMethod() is MethodChoice.Generative or MethodChoice.Mixed) && !_selectedMethod.IsEnabled)
        {
            return _selectedMethod.DisabledReason ?? L["Err_Unknown"];
        }
        if (_outputSizeIsError)
        {
            return _outputSizeText;
        }
        // Unticked 1x with no frame rate has nothing to do, unless HDR is the job.
        if (_selectedFps.Value is null && EffectiveScale().Kind == ScaleKind.None && !HdrApplies)
        {
            return L["Msg_NoUpscaleNeedsFps"];
        }
        if (IsVideo && !_selectedFps.IsEnabled)
        {
            return _selectedFps.DisabledReason ?? L["Msg_NoUpscaleNeedsFps"];
        }
        if (!Export.SelectedCodec.IsEnabled)
        {
            return Export.SelectedCodec.DisabledReason ?? L["Msg_H264TooBig"];
        }
        return null;
    }

    // Why this row cannot be processed as configured, or null. A row without media gives its state reason.
    private string? ValidationReason()
    {
        if (_state == QueueItemState.Probing)
        {
            return L["Msg_Analyzing"];
        }
        if (_media is null)
        {
            return CurrentErrorText() ?? L["Msg_NotSupported"];
        }
        if (OptionsBlockReason() is { } optionsReason)
        {
            return optionsReason;
        }
        return NameProblem(_outputName);
    }

    private string? NameProblem(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return L["Msg_OutputNameEmpty"];
        }
        return name.IndexOfAny(ForbiddenNameChars) >= 0 ? L["Msg_OutputNameInvalid"] : null;
    }

    private string? PreviewBlockReasonNow()
    {
        if (_stopped || _host.Disposed)
        {
            return L["Msg_Busy"];
        }
        if (_host.StartupError is not null)
        {
            return L.Format("Msg_NotReady", _host.StartupError);
        }
        if (_host.Startup is null)
        {
            return L["Header_Starting"];
        }
        if (_host.Busy)
        {
            return L["Msg_PreviewBlockedByRun"];
        }
        // An export of the Edit tab holds the GPU: the preview waits for it (the rows are refreshed when it ends).
        if (_host.Gpu.EditExporting)
        {
            return L["Queue_EditExporting"];
        }
        if (_media is null)
        {
            return CurrentErrorText() ?? L["Msg_Analyzing"];
        }
        // A preview is never HDR: a row whose only job is HDR has no preview to show, and the reason says so.
        if (HdrApplies && EffectiveScale().Kind == ScaleKind.None && _selectedFps.Value is null)
        {
            return L["Msg_HdrNoPreview"];
        }
        return OptionsBlockReason();
    }

    // HDR is the job of a video row: the request carries its settings, and the output name gets "_hdr".
    private bool HdrApplies => IsVideo && _hdr;

    // Whether the service offers the conversion: the startup says so. Caller holds the gate.
    private bool HdrOffered => _host.Startup?.HdrAvailable == true;

    // Why the conversion cannot be used now, or null. The service's reason is its own text. Caller holds the gate.
    private string? HdrBlock()
    {
        if (StartupBlock() is { } startupBlock)
        {
            return startupBlock;
        }
        return _host.Startup!.HdrAvailable ? null : _host.Startup.HdrReason ?? L["Msg_HdrUnavailable"];
    }

    // A row ticked when the service stops offering the conversion loses the tick. Caller holds the gate.
    private void SyncHdrAvailability()
    {
        if (_hdr && !HdrOffered)
        {
            _hdr = false;
        }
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

    // The export options of a video (EncodeQuality, audio) and the lossless flag of a WebP picture reach the request
    // only where they apply; elsewhere the request carries the defaults of the service.
    private JobRequest BuildRequest(ScaleChoice scale, string outputPath) =>
        new(
            _media!,
            outputPath,
            scale,
            _selectedQuality.Value,
            _selectedFormat.Value,
            _imageQuality,
            Export.SelectedCodec.Value,
            IsVideo ? _selectedFps.Value : null,
            Overwrite: false,
            Method: EffectiveMethod(),
            EncodeQuality: IsVideo ? Export.EncodeQuality : VideoExportOptions.DefaultEncodeQuality,
            MixIntensity: EffectiveMethod() == MethodChoice.Mixed ? _mixIntensity : DefaultMixIntensity,
            Lossless: IsLosslessVisible && _lossless,
            Audio: IsVideo ? Export.SelectedAudio.Value : AudioChoice.Original,
            AudioBitrateKbps: IsVideo ? Export.SelectedAudioBitrate.Value : VideoExportOptions.DefaultAudioBitrateKbps,
            Hdr: HdrApplies ? new HdrChoice(_hdrContrast, _hdrSaturation, _hdrMiddleGray, _hdrMaxNits) : null);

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
        var scale = EffectiveScale();
        switch (scale.Kind)
        {
            case ScaleKind.Factor:
                parts.Add(L.Format("Option_Factor", scale.Factor));
                break;
            case ScaleKind.Exact:
                if (CurrentScaleChoice() is { } exact)
                {
                    parts.Add(L.Format("Option_Size", exact.Width, exact.Height));
                }
                break;
        }
        switch (EffectiveMethod())
        {
            case MethodChoice.Generative:
                parts.Add(L["Option_MethodGenerative"]);
                break;
            case MethodChoice.Mixed:
                parts.Add(L["Option_MethodMixed"]);
                break;
        }
        if (IsVideo && _selectedFps.Value is int fps)
        {
            parts.Add(L.Format("Option_FpsValue", fps));
        }
        if (HdrApplies)
        {
            parts.Add(L["Option_Hdr"]);
        }
        if (parts.Count == 0)
        {
            parts.Add(L["Option_NoScale"]);
        }
        return string.Join(L["Queue_Separator"], parts);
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
            ClearError();
            _resultPath = null;
            _serviceNotices = Array.Empty<string>();
            _repeatWarning = false;
            _progressFraction = 0;
            _progressKnown = false;
            Refresh();
        }
    }

    private bool CanRequeueNow() =>
        _state is QueueItemState.Done or QueueItemState.Failed or QueueItemState.Cancelled;
}
