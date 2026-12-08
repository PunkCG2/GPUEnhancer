using System.Collections.Concurrent;
using System.Globalization;
using GpuEnhancer.App.Logic;
using GpuEnhancer.App.Services;
using GpuEnhancer.App.ViewModels;

namespace GpuEnhancer.App.Tests;

// Waits for a condition with a time limit, so that no test can wait forever.
internal static class Wait
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    public static async Task UntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Tiempo agotado (5 s) esperando: {what}.");
            }
            await Task.Delay(5);
        }
    }
}

internal static class Samples
{
    public const string Photo = @"C:\x\foto.png";
    public const string Jpeg = @"C:\x\foto.jpg";
    public const string AlphaPhoto = @"C:\x\alfa.png";
    public const string Portrait = @"C:\x\retrato.png";
    public const string Wide = @"C:\x\ancho.png";
    public const string Clip = @"C:\x\clip.mp4";
    public const string Clip60 = @"C:\x\clip60.mp4";
    public const string Full = @"C:\x\full.mp4";
    public const string Short = @"C:\x\corto.mp4";
    public const string Long = @"C:\x\largo.mp4";
    public const string Huge = @"C:\x\enorme.mp4";
    public const string Text = @"C:\x\texto.txt";

    public static FakeEnhancerService NewFake()
    {
        var fake = new FakeEnhancerService();
        Add(fake, Image(Photo, 1920, 1080, "PNG"));
        Add(fake, Image(Jpeg, 1920, 1080, "JPG"));
        Add(fake, Image(AlphaPhoto, 1920, 1080, "PNG", alpha: true));
        Add(fake, Image(Portrait, 1080, 1920, "PNG"));
        Add(fake, Image(Wide, 8000, 100, "PNG"));
        Add(fake, Video(Clip, 1280, 720, 30, 120));
        Add(fake, Video(Clip60, 1280, 720, 60, 10));
        Add(fake, Video(Full, 1920, 1080, 30, 60));
        Add(fake, Video(Short, 1280, 720, 30, 20));
        Add(fake, Video(Long, 1280, 720, 30, 100));
        Add(fake, Video(Huge, 5000, 3000, 30, 10));
        return fake;
    }

    public static MediaInfo Image(string path, int width, int height, string format, bool alpha = false) =>
        new(MediaKind.Image, path, width, height, 1_000_000, format, alpha, 0, false, TimeSpan.Zero, 1, null);

    public static MediaInfo Video(string path, int width, int height, double fps, double seconds) =>
        new(MediaKind.Video, path, width, height, 10_000_000, "H.264", false, fps, false,
            TimeSpan.FromSeconds(seconds), (long)(fps * seconds), "AAC");

    private static void Add(FakeEnhancerService fake, MediaInfo media) => fake.Files[media.Path] = media;
}

internal static class Harness
{
    // Built without a SynchronizationContext, so the view models capture none.
    // Tests that need one build the queue under QueueContext instead.
    public static QueueViewModel Create(FakeEnhancerService fake, FakeOutputPlanner? planner = null,
        FakeSettingsStore? settings = null, FakeShell? shell = null, TimeSpan? debounce = null,
        GpuWorkGate? gate = null)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            // The same as the five-argument constructor: the Spanish texts, nothing stored.
            return new QueueViewModel(fake, planner ?? new FakeOutputPlanner(), settings ?? new FakeSettingsStore(),
                shell ?? new FakeShell(), debounce ?? TimeSpan.FromMilliseconds(10), new Localizer(AppLanguage.Es),
                CultureInfo.GetCultureInfo("es-ES"), AppLanguage.Es, gate);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    public static async Task<QueueViewModel> ReadyAsync(FakeEnhancerService fake)
    {
        var queue = Create(fake);
        await queue.InitializeAsync();
        return queue;
    }

    // Adds one file and returns its row (probed by the time this returns).
    public static async Task<QueueItemViewModel> AddAsync(QueueViewModel queue, string path)
    {
        await queue.AddAsync(new[] { path });
        return queue.Items[queue.Items.Count - 1];
    }
}

// Shorthand for the option of a row that a test chooses.
internal static class Pick
{
    public static OptionViewModel<ScaleChoice> ScaleFactor(QueueItemViewModel item, double factor) =>
        item.ScaleOptions.Single(o => o.Value.Kind == ScaleKind.Factor && o.Value.Factor == factor);

    public static OptionViewModel<ScaleChoice> ScaleOf(QueueItemViewModel item, ScaleKind kind) =>
        item.ScaleOptions.Single(o => o.Value.Kind == kind);

    public static OptionViewModel<int?> Fps(QueueItemViewModel item, int? fps) =>
        item.FpsOptions.Single(o => o.Value == fps);

    public static OptionViewModel<CodecChoice> Codec(QueueItemViewModel item, CodecChoice codec) =>
        item.Export.CodecOptions.Single(o => o.Value == codec);

    public static OptionViewModel<ImageFormatChoice> Format(QueueItemViewModel item, ImageFormatChoice format) =>
        item.FormatOptions.Single(o => o.Value == format);

    public static OptionViewModel<int> Quality(QueueItemViewModel item, int level) =>
        item.QualityOptions.Single(o => o.Value == level);

    public static OptionViewModel<MethodChoice> Method(QueueItemViewModel item, MethodChoice method) =>
        item.MethodOptions.Single(o => o.Value == method);
}

// Captures posted work until the test pumps it, to check that notifications go through the captured context.
internal sealed class QueueContext : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();

    private int _postCount;

    public int PostCount => Volatile.Read(ref _postCount);

    public override void Post(SendOrPostCallback d, object? state)
    {
        Interlocked.Increment(ref _postCount);
        _queue.Enqueue((d, state));
    }

    public void Pump()
    {
        // Like a real UI dispatcher: while a posted callback runs, this context is the current one.
        SynchronizationContext? previous = Current;
        SetSynchronizationContext(this);
        try
        {
            while (_queue.TryDequeue(out var item))
            {
                item.Callback(item.State);
            }
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }
}
