using System.Diagnostics;
using System.Windows.Input;
using GpuEnhancer.App.Logic;
using GpuEnhancer.App.Services;

namespace GpuEnhancer.App.ViewModels;

public enum DownloadState { Idle, Downloading, Failed }

// The panel that covers the window while ffmpeg is downloaded: what is downloaded and from where, the progress, and
// the failure with the choice to retry or to close. Its state is guarded by the gate of the queue (QueueHost.Gate).
// The methods that change the state are called with the gate held; the getters take it themselves.
public sealed class DownloadViewModel : ObservableObject
{
    private const double MiB = 1024.0 * 1024.0;

    // Reports closer than this are not shown: the bar moves at most about ten times a second. The last one always is.
    private static readonly long NotifyInterval = Stopwatch.Frequency / 10;

    private readonly Localizer _localizer;
    private readonly object _gate;
    private readonly DownloadSource _source;
    private readonly RelayCommand _cancelCommand;
    private readonly RelayCommand _retryCommand;
    private readonly RelayCommand _closeCommand;

    private DownloadState _state = DownloadState.Idle;
    private long _received;
    private long _total;
    private string? _errorKey;     // a message of the app, read again in each language
    private string? _errorRaw;     // a text of the service, kept as it was written
    private long _lastNotified;    // Stopwatch timestamp of the last notification of the progress (0: none yet)

    // Cancel, retry and close are the queue's (they take the gate themselves).
    public DownloadViewModel(SynchronizationContext? context, Localizer localizer, object gate, DownloadSource source,
        Action cancel, Action retry, Action close)
        : base(context)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(source);
        _localizer = localizer;
        _gate = gate;
        _source = source;
        _total = source.SizeBytes;
        _cancelCommand = new RelayCommand(_ => cancel(), _ => State == DownloadState.Downloading);
        _retryCommand = new RelayCommand(_ => retry(), _ => State == DownloadState.Failed);
        _closeCommand = new RelayCommand(_ => close(), _ => State == DownloadState.Failed);
        CancelCommand = _cancelCommand;
        RetryCommand = _retryCommand;
        CloseCommand = _closeCommand;
    }

    public DownloadState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    // The panel is shown while the download runs and after it failed.
    public bool IsVisible
    {
        get
        {
            lock (_gate)
            {
                return _state != DownloadState.Idle;
            }
        }
    }

    public bool IsDownloading
    {
        get
        {
            lock (_gate)
            {
                return _state == DownloadState.Downloading;
            }
        }
    }

    public bool IsFailed
    {
        get
        {
            lock (_gate)
            {
                return _state == DownloadState.Failed;
            }
        }
    }

    public string TitleText
    {
        get
        {
            lock (_gate)
            {
                return _localizer[_state == DownloadState.Failed ? "Msg_DownloadTitleFailed" : "Msg_DownloadTitle"];
            }
        }
    }

    // The host name the file comes from, and its total size in MB.
    public string SourceText
    {
        get
        {
            lock (_gate)
            {
                return _localizer.Format("Msg_DownloadSource", _source.Host, _source.SizeBytes / MiB);
            }
        }
    }

    // 0 to 1. Zero while the size is not known.
    public double ProgressFraction
    {
        get
        {
            lock (_gate)
            {
                return _total > 0 ? Math.Clamp((double)_received / _total, 0, 1) : 0;
            }
        }
    }

    // "40,0 de 113,9 MB".
    public string ProgressText
    {
        get
        {
            lock (_gate)
            {
                return _localizer.Format("Msg_DownloadProgress", _received / MiB, _total / MiB);
            }
        }
    }

    // The reason of the failure (or of the cancellation); null while nothing failed.
    public string? ErrorText
    {
        get
        {
            lock (_gate)
            {
                if (_state != DownloadState.Failed)
                {
                    return null;
                }
                return _errorKey is not null ? _localizer[_errorKey] : _errorRaw;
            }
        }
    }

    // What to do when the download cannot be done: install ffmpeg by hand.
    public string HintText => _localizer["Msg_DownloadHint"];

    public ICommand CancelCommand { get; }

    public ICommand RetryCommand { get; }

    public ICommand CloseCommand { get; }

    // Caller holds the gate. The download starts: the panel shows from zero.
    public void Start()
    {
        _state = DownloadState.Downloading;
        _received = 0;
        _total = _source.SizeBytes;
        _errorKey = null;
        _errorRaw = null;
        _lastNotified = 0;
        RaiseAll();
    }

    // Caller holds the gate. A report of the download. The values are kept at once; the notification is throttled.
    public void ReportProgress(long received, long total)
    {
        _received = received;
        if (total > 0)
        {
            _total = total;
        }
        bool last = _total > 0 && _received >= _total;
        long now = Stopwatch.GetTimestamp();
        if (!last && _lastNotified != 0 && now - _lastNotified < NotifyInterval)
        {
            return;
        }
        _lastNotified = now;
        OnPropertyChanged(nameof(ProgressFraction));
        OnPropertyChanged(nameof(ProgressText));
    }

    // Caller holds the gate. The download failed or was cancelled: the reason, with a message key or a raw text.
    public void Fail(string? key, string? raw)
    {
        _state = DownloadState.Failed;
        _errorKey = key;
        _errorRaw = raw;
        RaiseAll();
    }

    // Caller holds the gate. The panel goes away.
    public void Hide()
    {
        _state = DownloadState.Idle;
        RaiseAll();
    }

    // Caller holds the gate. Every text is read again in the current language.
    public void RefreshLanguage() => RaiseAll();

    private void RaiseAll()
    {
        OnAllPropertiesChanged();
        // Through the captured context: the buttons react to CanExecuteChanged on the thread that raises it.
        Dispatch(() =>
        {
            _cancelCommand.RaiseCanExecuteChanged();
            _retryCommand.RaiseCanExecuteChanged();
            _closeCommand.RaiseCanExecuteChanged();
        });
    }
}
