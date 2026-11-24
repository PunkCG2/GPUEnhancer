using System.Globalization;
using System.IO;
using System.Windows.Input;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;

namespace RtxEnhancer.App.ViewModels;

// The preview of one row: what the panel binds to, and how a preview is started, cancelled and stored.
public sealed partial class QueueItemViewModel
{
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
                // No option, size, name or state depends on the cursor: only what the cursor shows is raised.
                OnPropertyChanged(nameof(CursorSeconds));
                OnPropertyChanged(nameof(CursorText));
                Dispatch(() => _previewCommand.RaiseCanExecuteChanged());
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
            return L.Format("Preview_Limit", seconds, (int)Math.Round(MaxPreviewFraction * 100));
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
            // A preview is never HDR: the request leaves the conversion out, whatever the row is set to.
            request = BuildRequest(CurrentScaleChoice()!, string.Empty) with { Hdr = null };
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
            bool publish;
            lock (_host.Gate)
            {
                // Only the newest request of this row may publish, and only while the row is still in its state.
                publish = generation == _previewGeneration && !token.IsCancellationRequested && !_stopped;
                if (publish)
                {
                    SetPreview(result);
                }
            }
            if (!publish)
            {
                // Nothing shows this result, so its files go now.
                DeletePreviewFiles(result);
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
                // The failure may be a generative model that cannot be opened: the method is asked about again.
                _host.RecheckGenerative();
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

    // Publishes a preview, or clears it. The files of the preview it replaces are deleted afterwards.
    private void SetPreview(PreviewResult? value)
    {
        PreviewResult? replaced = _preview;
        if (SetProperty(ref _preview, value, nameof(Preview)) && replaced is not null)
        {
            RetirePreview(replaced);
        }
    }

    // The view is told about the change through the context first; the files go on that context, after it, so the
    // view has stopped using them. A file that is still open elsewhere is kept (see DeletePreviewFiles).
    private void RetirePreview(PreviewResult preview) => Dispatch(() => DeletePreviewFiles(preview));

    // Files that could not be deleted yet because a reader (the media player) still held them. Every later deletion
    // retries them first, so they go as soon as the handle is released.
    private static readonly HashSet<string> PendingDeletes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object PendingDeletesLock = new();

    // Deletes the files of a preview. A picture preview has one file: its OriginalPath is the user's own photo and is
    // never deleted. A video preview has up to three clips, all made for the preview. A file still in use (the player
    // holds it) is kept in PendingDeletes and retried by the next call.
    internal static void DeletePreviewFiles(PreviewResult preview)
    {
        string?[] files = preview.IsVideo
            ? new[] { preview.OriginalPath, preview.ProcessedPath, preview.SideBySidePath }
            : new[] { preview.ProcessedPath };
        lock (PendingDeletesLock)
        {
            PendingDeletes.RemoveWhere(TryDeleteFile);
            foreach (string? file in files)
            {
                if (file is not null && !TryDeleteFile(file))
                {
                    PendingDeletes.Add(file);
                }
            }
        }
    }

    // True when the file is gone: deleted now or already missing. False when it is still in use or read-only.
    private static bool TryDeleteFile(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (IOException)
        {
            // Still in use: retried by the next deletion.
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            // Still in use or read-only: retried by the next deletion.
            return false;
        }
    }
}
