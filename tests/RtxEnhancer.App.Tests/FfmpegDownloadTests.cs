using RtxEnhancer.App.Services;
using RtxEnhancer.App.ViewModels;
using Xunit;
using DownloadCall = RtxEnhancer.App.Tests.FakeEnhancerService.DownloadCall;

namespace RtxEnhancer.App.Tests;

// The ffmpeg download of the queue: the panel that starts at once when ffmpeg is missing, the commands it blocks,
// the startup run again after a download, and the header state after the panel is closed.
public sealed class FfmpegDownloadTests
{
    private const long Mib = 1024 * 1024;

    private static FakeEnhancerService Missing()
    {
        var fake = Samples.NewFake();
        fake.Startup = fake.Startup with { FfmpegMissing = true };
        return fake;
    }

    [Fact]
    public async Task Missing_ffmpeg_starts_the_download_at_once_and_blocks_the_commands()
    {
        var fake = Missing();
        await using var queue = Harness.Create(fake);
        await queue.AddAsync(new[] { Samples.Photo });

        await queue.InitializeAsync();

        Assert.True(queue.Download.IsVisible);
        Assert.Equal(DownloadState.Downloading, queue.Download.State);
        Assert.Single(fake.DownloadCalls);
        Assert.False(queue.ContentEnabled);
        Assert.False(queue.ProcessCommand.CanExecute(null));
        Assert.False(queue.RemoveSelectedCommand.CanExecute(null));
        Assert.False(queue.RemoveAllCommand.CanExecute(null));
        Assert.False(queue.ApplyToAllCommand.CanExecute(null));
        Assert.False(queue.OpenFolderCommand.CanExecute(null));
        Assert.False(queue.DownloadFfmpegCommand.CanExecute(null));
        Assert.Equal(1, fake.InitializeCount);
    }

    [Fact]
    public async Task Progress_follows_the_reports()
    {
        var fake = Missing();
        await using var queue = Harness.Create(fake);
        await queue.InitializeAsync();
        DownloadCall call = fake.DownloadCalls.Single();

        call.Report(40 * Mib, 100 * Mib);

        Assert.Equal(0.4, queue.Download.ProgressFraction, 6);
        Assert.Equal("40,0 de 100,0 MB", queue.Download.ProgressText);
        Assert.Equal("Origen: github.com · 113,9 MB", queue.Download.SourceText);
    }

    [Fact]
    public async Task Progress_notifications_are_throttled()
    {
        var fake = Missing();
        await using var queue = Harness.Create(fake);
        await queue.InitializeAsync();
        DownloadCall call = fake.DownloadCalls.Single();
        int changes = 0;
        queue.Download.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DownloadViewModel.ProgressFraction))
            {
                changes++;
            }
        };

        for (int i = 1; i <= 200; i++)
        {
            call.Report(i * Mib / 2, 100 * Mib);
        }

        // Two hundred reports in a few milliseconds: the bar is redrawn once, not two hundred times.
        Assert.InRange(changes, 1, 3);
        Assert.Equal(1.0, queue.Download.ProgressFraction, 6);
    }

    [Fact]
    public async Task Success_runs_the_startup_again_and_hides_the_panel()
    {
        var fake = Missing();
        await using var queue = Harness.Create(fake);
        await queue.AddAsync(new[] { Samples.Photo });
        await queue.InitializeAsync();

        fake.DownloadCalls.Single().Succeed();
        await Wait.UntilAsync(() => !queue.Download.IsVisible, "el panel se oculta");

        Assert.Equal(2, fake.InitializeCount);
        Assert.True(queue.IsReady);
        Assert.True(queue.ContentEnabled);
        Assert.False(queue.CanDownloadFfmpeg);
        Assert.True(queue.CanProcess);
    }

    [Fact]
    public async Task Rows_probed_while_ffmpeg_was_missing_are_probed_again_after_the_download()
    {
        var fake = Missing();
        await using var queue = Harness.Create(fake);
        await queue.AddAsync(new[] { Samples.Photo });
        await queue.InitializeAsync();
        Assert.Equal(QueueItemState.Unsupported, queue.Items.Single().State);

        fake.DownloadCalls.Single().Succeed();
        await Wait.UntilAsync(() => queue.Items.Single().State == QueueItemState.Queued, "la nueva sonda de la fila");

        Assert.Equal(2, fake.ProbedPaths.Count(path => path == Samples.Photo));
        Assert.Null(queue.Items.Single().ErrorText);
        Assert.True(queue.CanProcess);
    }

    [Fact]
    public async Task Failure_shows_the_reason_and_retry_starts_a_new_download()
    {
        var fake = Missing();
        await using var queue = Harness.Create(fake);
        await queue.InitializeAsync();

        fake.DownloadCalls.Single().Fail(new ServiceException("Sin conexión con GitHub."));
        await Wait.UntilAsync(() => queue.Download.State == DownloadState.Failed, "el fallo");

        Assert.True(queue.Download.IsVisible);
        Assert.Equal("No se pudo descargar ffmpeg", queue.Download.TitleText);
        Assert.Equal("Sin conexión con GitHub.", queue.Download.ErrorText);
        Assert.True(queue.Download.RetryCommand.CanExecute(null));
        Assert.True(queue.Download.CloseCommand.CanExecute(null));
        Assert.False(queue.Download.CancelCommand.CanExecute(null));

        queue.Download.RetryCommand.Execute(null);

        Assert.Equal(2, fake.DownloadCalls.Count);
        Assert.Equal(DownloadState.Downloading, queue.Download.State);
        Assert.Null(queue.Download.ErrorText);
    }

    [Fact]
    public async Task Cancel_cancels_the_token_and_shows_the_cancelled_state()
    {
        var fake = Missing();
        await using var queue = Harness.Create(fake);
        await queue.InitializeAsync();
        DownloadCall call = fake.DownloadCalls.Single();

        queue.Download.CancelCommand.Execute(null);

        Assert.True(call.Token.IsCancellationRequested);
        await Wait.UntilAsync(() => queue.Download.State == DownloadState.Failed, "la cancelación");
        Assert.True(queue.Download.IsVisible);
        Assert.Equal("La descarga se canceló.", queue.Download.ErrorText);
        Assert.Equal(1, fake.InitializeCount);
    }

    [Fact]
    public async Task Close_hides_the_panel_and_keeps_the_missing_state()
    {
        var fake = Missing();
        await using var queue = Harness.Create(fake);
        await queue.InitializeAsync();
        fake.DownloadCalls.Single().Fail(new ServiceException("Sin conexión con GitHub."));
        await Wait.UntilAsync(() => queue.Download.State == DownloadState.Failed, "el fallo");

        queue.Download.CloseCommand.Execute(null);

        Assert.False(queue.Download.IsVisible);
        Assert.True(queue.ContentEnabled);
        Assert.True(queue.CanDownloadFfmpeg);
        Assert.True(queue.DownloadFfmpegCommand.CanExecute(null));
        Assert.Contains("ffmpeg no encontrado", queue.GpuStatusText);
        Assert.False(queue.CanProcess);
        Assert.NotNull(queue.CannotProcessReason);
        Assert.Equal(1, fake.InitializeCount);

        // The header button starts the download again.
        queue.DownloadFfmpegCommand.Execute(null);

        Assert.Equal(2, fake.DownloadCalls.Count);
        Assert.True(queue.Download.IsVisible);
    }

    [Fact]
    public async Task Ffmpeg_present_shows_nothing_and_never_downloads()
    {
        var fake = Samples.NewFake();
        await using var queue = Harness.Create(fake);

        await queue.InitializeAsync();

        Assert.False(queue.Download.IsVisible);
        Assert.True(queue.ContentEnabled);
        Assert.False(queue.CanDownloadFfmpeg);
        Assert.False(queue.DownloadFfmpegCommand.CanExecute(null));
        Assert.Empty(fake.DownloadCalls);
        Assert.Equal(1, fake.InitializeCount);
    }

    [Fact]
    public async Task Disposing_the_queue_cancels_a_running_download()
    {
        var fake = Missing();
        var queue = Harness.Create(fake);
        await queue.InitializeAsync();
        DownloadCall call = fake.DownloadCalls.Single();

        await queue.DisposeAsync();

        Assert.True(call.Token.IsCancellationRequested);
    }
}

// The command-line check never downloads: a missing ffmpeg is an error message and a failed exit.
public sealed class SelfTestFfmpegTests
{
    [Fact]
    public async Task Missing_ffmpeg_is_an_error_and_nothing_is_downloaded()
    {
        string folder = Path.Combine(Path.GetTempPath(), "rtxenh-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string input = Path.Combine(folder, "entrada.png");
        File.WriteAllBytes(input, [0]);
        var fake = Samples.NewFake();
        fake.Startup = fake.Startup with { FfmpegMissing = true };
        var errors = new StringWriter();
        TextWriter previous = Console.Error;
        int code;
        try
        {
            Console.SetError(errors);
            code = await SelfTest.RunAsync(["--selftest", "--out", Path.Combine(folder, "lote"), input], _ => fake);
        }
        finally
        {
            Console.SetError(previous);
            Directory.Delete(folder, recursive: true);
        }

        Assert.Equal(1, code);
        Assert.Empty(fake.DownloadCalls);
        Assert.Contains("ffmpeg", errors.ToString());
    }
}
