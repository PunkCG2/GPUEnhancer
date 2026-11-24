using System.Globalization;
using System.IO;
using System.Windows.Input;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;

namespace RtxEnhancer.App.ViewModels;

// What the queue does to one row: probe result, selection, run, result, removal. The caller holds the gate.
public sealed partial class QueueItemViewModel
{
    // ---------- Queue operations (caller holds the gate) ----------

    // Probes the file. The row becomes Queued (media known, options set) or Unsupported (with the reason).
    private async Task ProbeAsync()
    {
        MediaInfo? info = null;
        string? error = null;
        string? detail = null;
        try
        {
            info = await _host.Service.ProbeAsync(_inputPath, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            detail = (ex as ServiceException)?.TechnicalDetail;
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
                SetError(error, detail, "Msg_NotSupported");
                Refresh();
            }
        }
    }

    // Caller holds the gate. Probes the file again: a row that was Unsupported (for example while ffmpeg was missing) is
    // probed once more, and it becomes Queued or Unsupported as before. ProbeTask completes with that probe.
    internal void Reprobe()
    {
        _state = QueueItemState.Probing;
        ClearError();
        Refresh();
        ProbeTask = ProbeAsync();
    }

    // Caller holds the gate. The error is either the service's raw text, or the app's text under a key.
    private void SetError(string? raw, string? detail, string fallbackKey)
    {
        _errorText = raw;
        _errorKey = raw is null ? fallbackKey : null;
        _errorDetail = raw is null ? null : detail;
    }

    // Caller holds the gate.
    private void ClearError()
    {
        _errorText = null;
        _errorKey = null;
        _errorDetail = null;
    }

    // Caller holds the gate.
    private string? CurrentErrorText() => _errorKey is not null ? L[_errorKey] : _errorText;

    // Caller holds the gate.
    internal void RefreshState() => Refresh();

    // Caller holds the gate. The generative method changed: the options are read again. A row that had it selected (or
    // the mixed method, which runs it too) goes back to VSR with the notice of "Aplicar a todos" (the same as
    // ApplySettingsFrom does). A row being processed keeps its request as it is, and a finished row keeps showing the
    // method its file was made with.
    internal void GenerativeChanged()
    {
        Refresh();
        if (_state is QueueItemState.Processing or QueueItemState.Done || _selectedMethod.IsEnabled
            || _selectedMethod.Value == MethodChoice.Vsr)
        {
            return;
        }
        _selectedMethod = _methodVsr;
        _adjustedNotice = true;
        Refresh();
    }

    // Caller holds the gate. Starts the automatic preview of the selected image when it has none: a preview asked
    // for while the GPU was still being detected was blocked, and nothing else asks again.
    internal void ResumeImagePreview()
    {
        if (_selected && IsImage && _preview is null)
        {
            ScheduleImagePreview();
        }
    }

    // Caller holds the gate. The language changed: every text of the row is read again, and the options are relabelled.
    internal void RefreshLanguage()
    {
        foreach (var option in ScaleOptions)
        {
            option.RelabelAll();
        }
        foreach (var option in FpsOptions)
        {
            option.RelabelAll();
        }
        foreach (var option in QualityOptions)
        {
            option.RelabelAll();
        }
        foreach (var option in CodecOptions)
        {
            option.RelabelAll();
        }
        foreach (var option in FormatOptions)
        {
            option.RelabelAll();
        }
        foreach (var option in MethodOptions)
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
        // The row is gone: its preview files go with it.
        SetPreview(null);
    }

    // Caller holds the gate. Copies the options of the source row, adapting what is not allowed here
    // (in this order: generative, FPS, unticked 1x with Original FPS, scale, H.264, AV1). Returns true when anything was
    // adapted. The export options (quality, lossless, audio) are copied as they are.
    internal bool ApplySettingsFrom(QueueItemViewModel source)
    {
        bool video = IsVideo;
        _selectedScale = ScaleOptions.Single(o => o.Value == source._selectedScale.Value);
        // The choice as the source shows it: a source at 2x shows it ticked, so the copy is ticked too.
        _cleanImage = source.CleanImage;
        _selectedMethod = MethodOptions.Single(o => o.Value == source._selectedMethod.Value);
        _exactWidthText = source._exactWidthText;
        _exactHeightText = source._exactHeightText;
        _selectedQuality = QualityOptions.Single(o => o.Value == source._selectedQuality.Value);
        _imageQuality = source._imageQuality;
        _mixIntensity = source._mixIntensity;
        // HDR is copied to a video where the service offers it. Where it does not, the copy is unticked and counts as
        // adapted (the same as the other choices the row cannot take).
        _hdr = video && source._hdr && HdrOffered;
        _hdrContrast = source._hdrContrast;
        _hdrSaturation = source._hdrSaturation;
        _hdrMiddleGray = source._hdrMiddleGray;
        _hdrMaxNits = source._hdrMaxNits;
        _encodeQuality = source._encodeQuality;
        _lossless = source._lossless;
        _selectedAudio = AudioOptions.Single(o => o.Value == source._selectedAudio.Value);
        _selectedAudioBitrate = AudioBitrateOptions.Single(o => o.Value == source._selectedAudioBitrate.Value);
        if (video)
        {
            _selectedFps = FpsOptions.Single(o => o.Value == source._selectedFps.Value);
            // AV1 is not offered here when the service lacks it: the choice falls back to HEVC (see step 5).
            _selectedCodec = CodecOptions.FirstOrDefault(o => o.Value == source._selectedCodec.Value) ?? _codecHevc;
        }
        else
        {
            _selectedFormat = FormatOptions.Single(o => o.Value == source._selectedFormat.Value);
        }
        bool wantsH264 = video && source._selectedCodec.Value == CodecChoice.H264;
        bool wantsAv1 = video && source._selectedCodec.Value == CodecChoice.Av1;

        bool adapted = video && source._hdr && !_hdr;
        Refresh();

        // 0. Generative or mixed not allowed here (input too large, or not available, or VSR blocked for mixed): VSR.
        if (_selectedMethod.Value != MethodChoice.Vsr && !_selectedMethod.IsEnabled)
        {
            _selectedMethod = _methodVsr;
            adapted = true;
            Refresh();
        }

        // 1. FPS that the source of this row already reaches: Original.
        if (video && _selectedFps.Value is not null && !_selectedFps.IsEnabled)
        {
            _selectedFps = _fpsOriginal;
            adapted = true;
            Refresh();
        }

        // 2. Unticked 1x needs added frames: with Original FPS the image is cleaned (1x stays).
        if (EffectiveScale().Kind == ScaleKind.None && _selectedFps.Value is null)
        {
            _cleanImage = true;
            adapted = true;
            Refresh();
        }

        // 3. Factor or exact size not allowed here: the largest allowed factor.
        if (EffectiveScale().Kind != ScaleKind.None && (!_selectedScale.IsEnabled || _outputSizeIsError))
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

        // 5. AV1 not offered here: HEVC (the choice was already replaced when it was copied).
        if (wantsAv1 && _selectedCodec.Value != CodecChoice.Av1)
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
            throw new InvalidOperationException(L["Err_RowNotQueued"]);
        }
        if (CurrentScaleChoice() is not { } scale)
        {
            throw new InvalidOperationException(L["Msg_ExactInvalid"]);
        }
        _state = QueueItemState.Processing;
        _progressFraction = 0;
        _progressKnown = false;
        ClearError();
        _serviceNotices = Array.Empty<string>();
        _repeatWarning = false;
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
        _serviceNotices = result.Notices.ToArray();
        _repeatWarning = RepeatWarning(result);
        _progressFraction = 0;
        _progressKnown = false;
        Refresh();
    }

    // Caller holds the gate.
    internal void FailProcessing(string? message, string? detail = null)
    {
        _state = QueueItemState.Failed;
        SetError(message, detail, "Err_Unknown");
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
    internal string RemainingClock(ProgressInfo info)
    {
        double fps = info.FramesPerSecond;
        if (double.IsNaN(fps) || double.IsInfinity(fps) || fps <= 0)
        {
            return L["Preview_UnknownClock"];
        }
        double seconds = Math.Max(0, info.Total - info.Done) / fps;
        return FormatClock(TimeSpan.FromSeconds(Math.Floor(seconds)));
    }
}
