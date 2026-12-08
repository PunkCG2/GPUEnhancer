using System.IO;
using System.IO.Pipes;
using System.Text;

namespace GpuEnhancer.App.Services;

// One running program per user session. The first program holds a named mutex and listens on a named pipe; a
// second program sends its file arguments through the pipe and exits. The pipe accepts the current user only.
public sealed class SingleInstance : IDisposable
{
    // A message is a list of paths, one per line, in UTF-8. Larger messages are cut at this size.
    private const int MaxMessageBytes = 256 * 1024;
    private const int MaxPaths = 2000;

    private readonly string _name;
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _stop = new();
    private Task? _listener;

    private SingleInstance(string name, Mutex mutex)
    {
        _name = name;
        _mutex = mutex;
    }

    /// <summary>The name used by the program: one per user, so two users of one machine do not meet.</summary>
    public static string DefaultName
    {
        get
        {
            var safe = new StringBuilder("GpuEnhancer-");
            foreach (char c in Environment.UserName)
            {
                safe.Append(char.IsLetterOrDigit(c) ? c : '_');
            }
            return safe.ToString();
        }
    }

    /// <summary>The instance when this program is the first with that name; null when another one runs.</summary>
    public static SingleInstance? TryAcquire(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var mutex = new Mutex(initiallyOwned: false, "Local\\" + name, out bool created);
        if (!created)
        {
            mutex.Dispose();
            return null;
        }
        return new SingleInstance(name, mutex);
    }

    /// <summary>
    /// Starts listening. onMessage receives the paths of each later program (possibly none) on a background thread.
    /// </summary>
    public void Listen(Action<IReadOnlyList<string>> onMessage)
    {
        ArgumentNullException.ThrowIfNull(onMessage);
        if (_listener is not null)
        {
            throw new InvalidOperationException("Listen was already called.");
        }
        _listener = Task.Run(() => ListenAsync(onMessage, _stop.Token));
    }

    /// <summary>Sends the paths to the running program. False when it did not answer within the timeout.</summary>
    public static bool Send(string name, IReadOnlyList<string> paths, TimeSpan timeout)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(paths);
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect((int)timeout.TotalMilliseconds);
            byte[] bytes = Encoding.UTF8.GetBytes(string.Join('\n', paths));
            pipe.Write(bytes, 0, Math.Min(bytes.Length, MaxMessageBytes));
            pipe.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task ListenAsync(Action<IReadOnlyList<string>> onMessage, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                onMessage(Parse(await ReadAsync(pipe, stop).ConfigureAwait(false)));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                // A client that went away mid-message: wait for the next one.
            }
        }
    }

    private static async Task<byte[]> ReadAsync(Stream pipe, CancellationToken stop)
    {
        using var message = new MemoryStream();
        byte[] buffer = new byte[8192];
        while (message.Length < MaxMessageBytes)
        {
            int room = (int)Math.Min(buffer.Length, MaxMessageBytes - message.Length);
            int read = await pipe.ReadAsync(buffer.AsMemory(0, room), stop).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }
            message.Write(buffer, 0, read);
        }
        return message.ToArray();
    }

    // The lines of the message that are not empty, at most MaxPaths.
    private static IReadOnlyList<string> Parse(byte[] message) =>
        Encoding.UTF8.GetString(message)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(MaxPaths)
            .ToArray();

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _listener?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // The listener ended with an error: nothing left to stop.
        }
        _stop.Dispose();
        // Closing the handle frees the name: the mutex is never owned, it only marks that the program runs.
        _mutex.Dispose();
    }
}
