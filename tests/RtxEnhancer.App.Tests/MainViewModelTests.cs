using System.Text.RegularExpressions;
using RtxEnhancer.App.Services;
using RtxEnhancer.App.ViewModels;
using Xunit;

namespace RtxEnhancer.App.Tests;

public sealed class MainViewModelTests
{
    private static readonly PreviewResult SomePreview =
        new(Samples.Photo, @"C:\x\proceso.png", false, TimeSpan.Zero, TimeSpan.Zero);

    // ---------- Startup ----------

    [Fact]
    public async Task Ready()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);

        Assert.True(vm.IsReady);
        Assert.Null(vm.StartupError);
        Assert.Contains("RTX 5070 Ti", vm.GpuStatusText);
    }

    [Fact]
    public async Task Startup_failure()
    {
        var fake = Samples.NewFake();
        fake.InitializeException = new ServiceException("El driver es demasiado antiguo.");
        await using var vm = Harness.Create(fake);

        await vm.InitializeAsync();

        Assert.Equal("El driver es demasiado antiguo.", vm.StartupError);
        Assert.False(vm.IsReady);
        Assert.False(vm.CanProcess);
    }

    [Fact]
    public async Task No_fruc()
    {
        var fake = Samples.NewFake();
        fake.Startup = fake.Startup with { FrucAvailable = false, FrucReason = "Falta el auxiliar FRUC." };
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);

        var fps60 = Fps(vm, 60);
        var fps120 = Fps(vm, 120);
        Assert.False(fps60.IsEnabled);
        Assert.Equal("Falta el auxiliar FRUC.", fps60.DisabledReason);
        Assert.False(fps120.IsEnabled);
        Assert.True(ScaleFactor(vm, 2).IsEnabled);
        Assert.Contains("sin FRUC", vm.GpuStatusText);
    }

    [Fact]
    public async Task No_vsr()
    {
        var fake = Samples.NewFake();
        fake.Startup = fake.Startup with { VsrAvailable = false, VsrReason = "Driver sin VSR." };
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);

        Assert.False(ScaleFactor(vm, 2).IsEnabled);
        Assert.Equal("Driver sin VSR.", ScaleFactor(vm, 2).DisabledReason);
        Assert.False(ScaleOf(vm, ScaleKind.Exact).IsEnabled);
        vm.SelectedFps = Fps(vm, 60); // "Sin escalar" needs added frames, not VSR
        Assert.True(ScaleOf(vm, ScaleKind.None).IsEnabled);
    }

    // ---------- Open ----------

    [Fact]
    public async Task Open_image()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);

        await vm.OpenAsync(Samples.Photo);

        Assert.True(vm.IsImage);
        Assert.False(vm.IsVideo);
        Assert.All(vm.FpsOptions, o => Assert.False(o.IsVisible));
        Assert.All(vm.CodecOptions, o => Assert.False(o.IsVisible));
        Assert.All(vm.FormatOptions, o => Assert.True(o.IsVisible));
        Assert.Contains("1920×1080", vm.FileInfoText);
    }

    [Fact]
    public async Task Open_video()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);

        await vm.OpenAsync(Samples.Clip);

        Assert.True(vm.IsVideo);
        Assert.All(vm.FormatOptions, o => Assert.False(o.IsVisible));
        Assert.All(vm.FpsOptions, o => Assert.True(o.IsVisible));
        Assert.All(vm.CodecOptions, o => Assert.True(o.IsVisible));
        Assert.Equal(120, vm.DurationSeconds, 6);
        Assert.Equal(0, vm.CursorSeconds);
    }

    [Fact]
    public async Task Open_failure_keeps()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.SelectedScale = ScaleFactor(vm, 3);
        vm.GeneratePreviewCommand.Execute(null);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        fake.PreviewCalls[0].Complete(SomePreview);
        await Wait.UntilAsync(() => vm.Preview != null, "vista previa lista");

        await vm.OpenAsync(Samples.Text);

        Assert.True(vm.MessageIsError);
        Assert.NotNull(vm.MessageText);
        Assert.Same(fake.Files[Samples.Clip], vm.Media);
        Assert.Equal(3, vm.SelectedScale.Value.Factor);
        Assert.NotNull(vm.Preview);
    }

    [Fact]
    public async Task Open_resets()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.SelectedScale = ScaleFactor(vm, 3);
        vm.SelectedFps = Fps(vm, 60);

        await vm.OpenAsync(Samples.Photo);

        Assert.Equal(2, vm.SelectedScale.Value.Factor);
        Assert.Null(vm.SelectedFps.Value);
        Assert.Contains("foto_2x", vm.OutputPath);
        Assert.False(vm.OutputPathEdited);
    }

    // ---------- Scale ----------

    [Fact]
    public async Task Default_2x()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);

        await vm.OpenAsync(Samples.Photo);

        Assert.Equal(2, vm.SelectedScale.Value.Factor);
        Assert.Equal("Salida: 3840×2160", vm.OutputSizeText);
        Assert.False(vm.OutputSizeIsError);
    }

    [Fact]
    public async Task Factor_disabled()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);

        await vm.OpenAsync(Samples.Wide);

        Assert.False(ScaleFactor(vm, 3).IsEnabled);
        Assert.NotNull(ScaleFactor(vm, 3).DisabledReason);
        Assert.False(ScaleFactor(vm, 4).IsEnabled);
        Assert.NotNull(ScaleFactor(vm, 4).DisabledReason);
        Assert.True(ScaleFactor(vm, 2).IsEnabled);
    }

    [Fact]
    public async Task Exact_links_aspect()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);
        vm.SelectedScale = ScaleOf(vm, ScaleKind.Exact);

        vm.ExactWidthText = "3840";

        Assert.Equal("2160", vm.ExactHeightText);
    }

    [Fact]
    public async Task Exact_height_links()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);
        vm.SelectedScale = ScaleOf(vm, ScaleKind.Exact);

        vm.ExactHeightText = "1440";

        Assert.Equal("2560", vm.ExactWidthText);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-5")]
    public async Task Exact_invalid(string text)
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);
        vm.SelectedScale = ScaleOf(vm, ScaleKind.Exact);

        vm.ExactWidthText = text;

        Assert.True(vm.OutputSizeIsError);
        Assert.False(vm.CanProcess);
    }

    [Fact]
    public async Task Exact_too_big()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);
        vm.SelectedScale = ScaleOf(vm, ScaleKind.Exact);

        vm.ExactWidthText = "99999";

        Assert.True(vm.OutputSizeIsError);
        Assert.Contains("4x", vm.OutputSizeText);
    }

    [Fact]
    public async Task Preset_4k()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);

        vm.PresetCommand.Execute("4K");

        Assert.Equal(ScaleKind.Exact, vm.SelectedScale.Value.Kind);
        Assert.Equal("Salida: 3840×2160", vm.OutputSizeText);
    }

    [Fact]
    public async Task Preset_fits_inside()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Portrait);

        vm.PresetCommand.Execute("4K");

        Assert.Equal(ScaleKind.Exact, vm.SelectedScale.Value.Kind);
        var match = Regex.Match(vm.OutputSizeText, @"Salida: (\d+)×(\d+)");
        Assert.True(match.Success, vm.OutputSizeText);
        int width = int.Parse(match.Groups[1].Value);
        int height = int.Parse(match.Groups[2].Value);
        Assert.True(width <= 3840 && height <= 2160);
        double sourceRatio = 1080.0 / 1920.0;
        Assert.True(Math.Abs((double)width / height - sourceRatio) / sourceRatio < 0.01);
    }

    [Fact]
    public async Task No_upscale_needs_fps()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);

        var none = ScaleOf(vm, ScaleKind.None);
        Assert.True(none.IsVisible);
        Assert.False(none.IsEnabled);
        Assert.NotNull(none.DisabledReason);

        vm.SelectedFps = Fps(vm, 60);

        Assert.True(none.IsEnabled);
    }

    [Fact]
    public async Task No_upscale_reverts()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.SelectedFps = Fps(vm, 60);
        vm.SelectedScale = ScaleOf(vm, ScaleKind.None);

        vm.SelectedFps = Fps(vm, null);

        Assert.Equal(ScaleKind.Factor, vm.SelectedScale.Value.Kind);
        Assert.Equal(2, vm.SelectedScale.Value.Factor);
    }

    [Fact]
    public async Task No_upscale_quality()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.SelectedFps = Fps(vm, 60);
        vm.SelectedScale = ScaleOf(vm, ScaleKind.None);

        Assert.False(vm.IsQualityEnabled);
        Assert.Equal("Salida: 1280×720", vm.OutputSizeText);
    }

    // ---------- FPS, codec, format ----------

    [Fact]
    public async Task Fps_disabled_60()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);

        await vm.OpenAsync(Samples.Clip60);

        Assert.False(Fps(vm, 60).IsEnabled);
        Assert.NotNull(Fps(vm, 60).DisabledReason);
        Assert.True(Fps(vm, 120).IsEnabled);
    }

    [Fact]
    public async Task Fps_reverts_on_open()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.SelectedFps = Fps(vm, 60);

        await vm.OpenAsync(Samples.Clip60);

        Assert.Null(vm.SelectedFps.Value);
    }

    [Fact]
    public async Task H264_disabled_big()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Full);
        vm.SelectedCodec = Codec(vm, CodecChoice.H264);
        Assert.True(Codec(vm, CodecChoice.H264).IsEnabled);

        vm.SelectedScale = ScaleFactor(vm, 3);

        Assert.False(Codec(vm, CodecChoice.H264).IsEnabled);
        Assert.NotNull(Codec(vm, CodecChoice.H264).DisabledReason);
        Assert.Equal(CodecChoice.Hevc, vm.SelectedCodec.Value);
    }

    [Fact]
    public async Task Compression_visible()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);

        await vm.OpenAsync(Samples.Jpeg);
        Assert.True(vm.IsCompressionVisible);

        await vm.OpenAsync(Samples.Photo);
        Assert.False(vm.IsCompressionVisible);

        vm.SelectedFormat = Format(vm, ImageFormatChoice.Jpg);
        Assert.True(vm.IsCompressionVisible);
    }

    [Fact]
    public async Task Alpha_warning()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.AlphaPhoto);

        vm.SelectedFormat = Format(vm, ImageFormatChoice.Jpg);
        Assert.NotNull(vm.AlphaWarning);

        vm.SelectedFormat = Format(vm, ImageFormatChoice.Png);
        Assert.Null(vm.AlphaWarning);

        vm.SelectedFormat = Format(vm, ImageFormatChoice.WebP);
        Assert.Null(vm.AlphaWarning);
    }

    // ---------- Output path ----------

    [Fact]
    public async Task Suggested_follows()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);

        vm.SelectedScale = ScaleFactor(vm, 3);

        Assert.Contains("foto_3x", vm.OutputPath);
        Assert.False(vm.OutputPathEdited);
    }

    [Fact]
    public async Task Edited_sticks()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);
        vm.OutputPath = @"C:\x\mi salida.png";

        vm.SelectedScale = ScaleFactor(vm, 3);

        Assert.Equal(@"C:\x\mi salida.png", vm.OutputPath);
        Assert.True(vm.OutputPathEdited);

        vm.ResetOutputPathCommand.Execute(null);

        Assert.Contains("foto_3x", vm.OutputPath);
        Assert.False(vm.OutputPathEdited);
    }

    [Fact]
    public async Task Same_as_input()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);

        vm.OutputPath = @"C:\X\FOTO.PNG";

        Assert.False(vm.CanProcess);
        Assert.NotNull(vm.CannotProcessReason);
    }

    [Fact]
    public async Task Existing_needs_confirm()
    {
        var fake = Samples.NewFake();
        await using var vm = Harness.Create(fake, path => path.EndsWith("foto_2x.png", StringComparison.Ordinal));
        await vm.InitializeAsync();
        await vm.OpenAsync(Samples.Photo);

        Assert.True(vm.NeedsOverwriteConfirmation);
        Assert.False(vm.CanProcess);

        vm.OverwriteConfirmed = true;
        Assert.True(vm.CanProcess);

        vm.OutputPath = @"C:\x\otro.png";
        Assert.False(vm.OverwriteConfirmed);
        Assert.False(vm.NeedsOverwriteConfirmation);
    }

    // ---------- Process ----------

    [Fact]
    public async Task Process_request()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);
        vm.SelectedScale = ScaleFactor(vm, 3);
        vm.SelectedQuality = Quality(vm, 4);
        vm.SelectedFormat = Format(vm, ImageFormatChoice.Jpg);
        vm.Compression = 80;
        vm.OutputPath = @"C:\x\salida.jpg";

        vm.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        var request = fake.ProcessCalls[0].Request;
        Assert.Equal(3, request.Scale.Factor);
        Assert.Equal(4, request.Quality);
        Assert.Equal(ImageFormatChoice.Jpg, request.ImageFormat);
        Assert.Equal(80, request.Compression);
        Assert.Equal(@"C:\x\salida.jpg", request.OutputPath);
        Assert.False(request.Overwrite);
        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\salida.jpg", 5760, 3240, TimeSpan.Zero, 0, 0, []));
    }

    [Fact]
    public async Task Process_request_video()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.SelectedFps = Fps(vm, 60);
        vm.SelectedScale = ScaleOf(vm, ScaleKind.None);
        vm.SelectedCodec = Codec(vm, CodecChoice.H264);

        vm.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        var request = fake.ProcessCalls[0].Request;
        Assert.Equal(ScaleKind.None, request.Scale.Kind);
        Assert.Equal(60, request.TargetFps);
        Assert.Equal(CodecChoice.H264, request.Codec);
        fake.ProcessCalls[0].Complete(new ProcessResult(vm.OutputPath, 1280, 720, TimeSpan.Zero, 10, 0, []));
    }

    [Fact]
    public async Task Process_progress()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        fake.ProcessCalls[0].Report(1240, 2880, 87.5);

        Assert.Equal(1240.0 / 2880.0, vm.ProgressFraction, 4);
        Assert.StartsWith("43 %", vm.ProgressText);
        Assert.Contains("1.240 / 2.880", vm.ProgressText);
        Assert.Contains("quedan 00:18", vm.ProgressText);
        fake.ProcessCalls[0].Complete(new ProcessResult(vm.OutputPath, 2560, 1440, TimeSpan.Zero, 0, 0, []));
    }

    [Fact]
    public async Task Process_done()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        fake.ProcessCalls[0].Complete(new ProcessResult(vm.OutputPath, 2560, 1440, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !vm.IsBusy, "fin del proceso");

        Assert.StartsWith("Listo:", vm.MessageText);
        Assert.False(vm.MessageIsError);
        Assert.Equal(0, vm.ProgressFraction);
    }

    [Fact]
    public async Task Process_notices()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        fake.ProcessCalls[0].Complete(new ProcessResult(vm.OutputPath, 2560, 1440, TimeSpan.Zero, 0, 0,
            ["Audio recodificado a AAC."]));
        await Wait.UntilAsync(() => !vm.IsBusy, "fin del proceso");

        Assert.Contains("Audio recodificado a AAC.", vm.MessageText);
    }

    [Fact]
    public async Task Process_repeat_warning()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        fake.ProcessCalls[0].Complete(new ProcessResult(vm.OutputPath, 2560, 1440, TimeSpan.Zero, 100, 11, []));
        await Wait.UntilAsync(() => !vm.IsBusy, "fin del proceso");

        Assert.Contains("fluidez", vm.MessageText);
    }

    [Fact]
    public async Task Process_failure()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        fake.ProcessCalls[0].Fail(new ServiceException("Disco lleno."));
        await Wait.UntilAsync(() => !vm.IsBusy, "fin del proceso");

        Assert.True(vm.MessageIsError);
        Assert.Equal("Disco lleno.", vm.MessageText);
    }

    [Fact]
    public async Task Process_cancel()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        vm.CancelCommand.Execute(null);

        Assert.True(fake.ProcessCalls[0].Token.IsCancellationRequested);
        await Wait.UntilAsync(() => !vm.IsBusy, "fin del proceso");
        Assert.Equal("Proceso cancelado", vm.MessageText);
        Assert.Equal(0, vm.ProgressFraction);
    }

    [Fact]
    public async Task Busy_blocks()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");
        int probesBefore = fake.ProbedPaths.Count;

        Assert.False(vm.CanProcess);
        await vm.OpenAsync(Samples.Photo);

        Assert.True(vm.MessageIsError);
        Assert.Same(fake.Files[Samples.Clip], vm.Media);
        Assert.Equal(probesBefore, fake.ProbedPaths.Count);
        fake.ProcessCalls[0].Complete(new ProcessResult(vm.OutputPath, 2560, 1440, TimeSpan.Zero, 0, 0, []));
    }

    // ---------- Preview ----------

    [Fact]
    public async Task Image_auto_preview()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);

        await vm.OpenAsync(Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        fake.PreviewCalls[0].Complete(SomePreview);

        await Wait.UntilAsync(() => vm.Preview != null, "vista previa lista");
        Assert.Equal(SomePreview, vm.Preview);
    }

    [Fact]
    public async Task Image_debounce()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "primera vista previa");
        fake.PreviewCalls[0].Complete(SomePreview);

        vm.SelectedScale = ScaleFactor(vm, 3);
        vm.SelectedScale = ScaleFactor(vm, 4);
        vm.SelectedScale = ScaleFactor(vm, 2);

        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "vista previa tras el cambio");
        await Task.Delay(50); // give a superfluous request time to appear
        Assert.Equal(2, fake.PreviewCalls.Count);
        Assert.Equal(2, fake.PreviewCalls[1].Request.Scale.Factor);
    }

    [Fact]
    public async Task Preview_cleared()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        fake.PreviewCalls[0].Complete(SomePreview);
        await Wait.UntilAsync(() => vm.Preview != null, "vista previa lista");

        vm.SelectedScale = ScaleFactor(vm, 3);

        Assert.Null(vm.Preview);
    }

    [Fact]
    public async Task Stale_discarded()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "P1");

        vm.SelectedScale = ScaleFactor(vm, 3);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "P2");

        var p1 = fake.PreviewCalls[0];
        var p2 = fake.PreviewCalls[1];
        Assert.True(p1.Token.IsCancellationRequested);
        p1.Complete(new PreviewResult(Samples.Photo, @"C:\x\p1.png", false, TimeSpan.Zero, TimeSpan.Zero));
        p2.Complete(new PreviewResult(Samples.Photo, @"C:\x\p2.png", false, TimeSpan.Zero, TimeSpan.Zero));

        await Wait.UntilAsync(() => vm.Preview != null, "vista previa lista");
        Assert.Equal(@"C:\x\p2.png", vm.Preview!.ProcessedPath);
    }

    [Fact]
    public async Task Stale_result_after_cancel_discarded()
    {
        var fake = Samples.NewFake();
        fake.StubbornPreview = true; // the old request ignores its cancellation and completes late
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "P1");

        vm.SelectedScale = ScaleFactor(vm, 3);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "P2");

        fake.PreviewCalls[1].Complete(new PreviewResult(Samples.Photo, @"C:\x\p2.png", false, TimeSpan.Zero, TimeSpan.Zero));
        await Wait.UntilAsync(() => vm.Preview != null, "vista previa lista");
        fake.PreviewCalls[0].Complete(new PreviewResult(Samples.Photo, @"C:\x\p1.png", false, TimeSpan.Zero, TimeSpan.Zero));
        await Task.Delay(50);

        Assert.Equal(@"C:\x\p2.png", vm.Preview!.ProcessedPath);
    }

    [Fact]
    public async Task Video_manual_only()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        await Task.Delay(50);
        Assert.Empty(fake.PreviewCalls);

        vm.GeneratePreviewCommand.Execute(null);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        Assert.Equal(TimeSpan.Zero, fake.PreviewCalls[0].Cursor);

        vm.CursorSeconds = 40;
        vm.GeneratePreviewCommand.Execute(null);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "segunda vista previa");
        Assert.Equal(TimeSpan.FromSeconds(40), fake.PreviewCalls[1].Cursor);
    }

    [Fact]
    public async Task Cursor_clears()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Clip);
        vm.GeneratePreviewCommand.Execute(null);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        fake.PreviewCalls[0].Complete(SomePreview);
        await Wait.UntilAsync(() => vm.Preview != null, "vista previa lista");

        vm.CursorSeconds = 40;

        Assert.Null(vm.Preview);
    }

    [Fact]
    public async Task Format_keeps_preview()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        fake.PreviewCalls[0].Complete(SomePreview);
        await Wait.UntilAsync(() => vm.Preview != null, "vista previa lista");

        vm.SelectedFormat = Format(vm, ImageFormatChoice.Jpg);
        vm.Compression = 50;

        Assert.NotNull(vm.Preview);
    }

    [Fact]
    public async Task Preview_error()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");

        fake.PreviewCalls[0].Fail(new ServiceException("Vista previa fallida."));
        await Wait.UntilAsync(() => vm.MessageIsError, "mensaje de error");

        Assert.Equal("Vista previa fallida.", vm.MessageText);
        Assert.Null(vm.CannotProcessReason);
    }

    [Fact]
    public async Task Preview_limit_text()
    {
        var fake = Samples.NewFake();
        await using var vm = await Harness.ReadyAsync(fake);

        await vm.OpenAsync(Samples.Long);
        Assert.Equal("Vista previa: 5,0 s (máx. 15 % del video)", vm.PreviewLimitText);

        await vm.OpenAsync(Samples.Short);
        Assert.Equal("Vista previa: 3,0 s (máx. 15 % del video)", vm.PreviewLimitText);
    }

    // ---------- Dispose ----------

    [Fact]
    public async Task Dispose_cancels()
    {
        var fake = Samples.NewFake();
        var vm = await Harness.ReadyAsync(fake);
        await vm.OpenAsync(Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        vm.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        var dispose = vm.DisposeAsync().AsTask();
        var finished = await Task.WhenAny(dispose, Task.Delay(Wait.Limit));

        Assert.Same(dispose, finished);
        Assert.True(fake.ProcessCalls[0].Token.IsCancellationRequested);
        Assert.True(fake.PreviewCalls[0].Token.IsCancellationRequested);
        Assert.Equal(1, fake.DisposeCount);
    }

    // ---------- Notifications ----------

    [Fact]
    public async Task Notifications_go_through_captured_context()
    {
        var context = new QueueContext();
        var fake = Samples.NewFake();
        MainViewModel vm;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            vm = new MainViewModel(fake, _ => false, TimeSpan.FromMilliseconds(10));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }
        await using (vm)
        {
            int raised = 0;
            vm.PropertyChanged += (_, _) => Interlocked.Increment(ref raised);

            await Task.Run(() => { vm.DividerPosition = 0.3; });

            Assert.True(context.PostCount > 0);
            Assert.Equal(0, Volatile.Read(ref raised));
            context.Pump();
            Assert.True(Volatile.Read(ref raised) > 0);
        }
    }

    // ---------- Helpers ----------

    private static OptionViewModel<ScaleChoice> ScaleFactor(MainViewModel vm, double factor) =>
        vm.ScaleOptions.Single(o => o.Value.Kind == ScaleKind.Factor && o.Value.Factor == factor);

    private static OptionViewModel<ScaleChoice> ScaleOf(MainViewModel vm, ScaleKind kind) =>
        vm.ScaleOptions.Single(o => o.Value.Kind == kind);

    private static OptionViewModel<int?> Fps(MainViewModel vm, int? fps) =>
        vm.FpsOptions.Single(o => o.Value == fps);

    private static OptionViewModel<CodecChoice> Codec(MainViewModel vm, CodecChoice codec) =>
        vm.CodecOptions.Single(o => o.Value == codec);

    private static OptionViewModel<ImageFormatChoice> Format(MainViewModel vm, ImageFormatChoice format) =>
        vm.FormatOptions.Single(o => o.Value == format);

    private static OptionViewModel<int> Quality(MainViewModel vm, int level) =>
        vm.QualityOptions.Single(o => o.Value == level);
}
