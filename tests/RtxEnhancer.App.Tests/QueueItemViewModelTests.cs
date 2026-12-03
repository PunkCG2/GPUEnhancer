using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using RtxEnhancer.App.Services;
using RtxEnhancer.App.ViewModels;
using Xunit;

namespace RtxEnhancer.App.Tests;

// Rules of one queue row: options, size, FPS, codec, format, compression, output name, preview, state.
// Migrated from the former single-file tests (MainViewModelTests and CommandThreadTests).
public sealed class QueueItemViewModelTests
{
    private static readonly PreviewResult SomePreview =
        new(Samples.Photo, @"C:\x\proceso.png", false, TimeSpan.Zero, TimeSpan.Zero);

    // ---------- Row state ----------

    [Fact]
    public async Task Probing_then_queued()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Clip);

        Assert.Equal(QueueItemState.Queued, item.State);
        Assert.Equal("En cola", item.StateText);
        Assert.True(item.IsEditable);
        Assert.True(item.IsValid);
        Assert.Equal("clip.mp4", item.DisplayName);
    }

    [Fact]
    public async Task Unsupported_has_reason()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Text);

        Assert.Equal(QueueItemState.Unsupported, item.State);
        Assert.NotNull(item.ErrorText);
        Assert.Equal(item.ErrorText, item.InvalidReason);
        Assert.False(item.IsValid);
        Assert.False(item.IsEditable);
        Assert.Equal("No admitido", item.StateText);
        Assert.All(item.ScaleOptions, o => Assert.False(o.IsVisible));
    }

    [Fact]
    public async Task Unsupported_keeps_other_rows()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.SelectedScale = Pick.ScaleFactor(clip, 3);
        clip.GeneratePreviewCommand.Execute(null);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");

        await Harness.AddAsync(queue, Samples.Text);

        Assert.Same(clip, queue.Items[0]);
        Assert.Equal(Samples.Clip, clip.InputPath);
        Assert.Equal(3, clip.SelectedScale.Value.Factor);
        Assert.True(clip.IsPreviewBusy);
        Assert.Equal(2, queue.Items.Count);
    }

    [Fact]
    public async Task Open_image()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Photo);

        Assert.True(item.IsImage);
        Assert.False(item.IsVideo);
        Assert.All(item.FpsOptions, o => Assert.False(o.IsVisible));
        Assert.All(item.Export.CodecOptions, o => Assert.False(o.IsVisible));
        Assert.All(item.FormatOptions, o => Assert.True(o.IsVisible));
        Assert.Contains("1920×1080", item.FileInfoText);
    }

    [Fact]
    public async Task File_info_says_interlaced()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        fake.Files[Samples.Clip] = Samples.Video(Samples.Clip, 1280, 720, 30, 120) with { IsInterlaced = true };
        fake.Files[Samples.Clip60] = Samples.Video(Samples.Clip60, 1280, 720, 60, 10);

        var interlaced = await Harness.AddAsync(queue, Samples.Clip);
        var progressive = await Harness.AddAsync(queue, Samples.Clip60);

        Assert.Contains("entrelazado", interlaced.FileInfoText);
        Assert.DoesNotContain("entrelazado", progressive.FileInfoText);
    }

    [Fact]
    public async Task Open_video()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Clip);

        Assert.True(item.IsVideo);
        Assert.All(item.FormatOptions, o => Assert.False(o.IsVisible));
        Assert.All(item.FpsOptions, o => Assert.True(o.IsVisible));
        Assert.All(item.Export.CodecOptions, o => Assert.True(o.IsVisible));
        Assert.Equal(120, item.DurationSeconds, 6);
        Assert.Equal(0, item.CursorSeconds);
    }

    [Fact]
    public async Task Defaults_per_row()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.SelectedScale = Pick.ScaleFactor(clip, 3);
        clip.SelectedFps = Pick.Fps(clip, 60);

        var photo = await Harness.AddAsync(queue, Samples.Photo);

        Assert.Equal(2, photo.SelectedScale.Value.Factor);
        Assert.Null(photo.SelectedFps.Value);
        Assert.Equal("foto_2x.png", photo.OutputName);
        Assert.False(photo.OutputNameEdited);
        Assert.Equal(3, clip.SelectedScale.Value.Factor);
    }

    [Fact]
    public async Task Fps_independent_per_row()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var first = await Harness.AddAsync(queue, Samples.Clip);
        first.SelectedFps = Pick.Fps(first, 60);

        var second = await Harness.AddAsync(queue, Samples.Clip60);

        Assert.Null(second.SelectedFps.Value);
        Assert.Equal(60, first.SelectedFps.Value);
    }

    [Fact]
    public async Task Command_changes_are_raised_on_the_captured_context()
    {
        var fake = Samples.NewFake();
        var context = new QueueContext();
        QueueViewModel queue;
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            queue = new QueueViewModel(fake, new FakeOutputPlanner(), new FakeSettingsStore(), new FakeShell(),
                TimeSpan.FromMilliseconds(10));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        await using (queue)
        {
            await queue.AddAsync(new[] { Samples.Clip });
            var item = queue.Items[0];
            var onCapturedContext = new ConcurrentBag<bool>();
            item.GeneratePreviewCommand.CanExecuteChanged += (_, _) =>
                onCapturedContext.Add(ReferenceEquals(SynchronizationContext.Current, context));

            await queue.InitializeAsync();
            context.Pump();

            Assert.NotEmpty(onCapturedContext);
            Assert.All(onCapturedContext, raisedOnContext => Assert.True(raisedOnContext,
                "CanExecuteChanged se publicó fuera del contexto de la interfaz."));
        }
    }

    // ---------- Scale ----------

    [Fact]
    public async Task No_fruc()
    {
        var fake = Samples.NewFake();
        fake.Startup = fake.Startup with { FrucAvailable = false, FrucReason = "Falta el auxiliar FRUC." };
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);

        var fps60 = Pick.Fps(item, 60);
        var fps120 = Pick.Fps(item, 120);
        Assert.False(fps60.IsEnabled);
        Assert.Equal("Falta el auxiliar FRUC.", fps60.DisabledReason);
        Assert.False(fps120.IsEnabled);
        Assert.True(Pick.ScaleFactor(item, 2).IsEnabled);
        Assert.Contains("sin FRUC", queue.GpuStatusText);
    }

    [Fact]
    public async Task No_vsr()
    {
        var fake = Samples.NewFake();
        fake.Startup = fake.Startup with { VsrAvailable = false, VsrReason = "Driver sin VSR." };
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);

        Assert.False(Pick.ScaleFactor(item, 2).IsEnabled);
        Assert.Equal("Driver sin VSR.", Pick.ScaleFactor(item, 2).DisabledReason);
        Assert.False(Pick.ScaleOf(item, ScaleKind.Exact).IsEnabled);
        item.SelectedFps = Pick.Fps(item, 60); // "Sin limpiar" needs added frames, not VSR
        item.SelectedScale = Pick.ScaleFactor(item, 1);
        item.CleanImage = false;
        Assert.False(Pick.ScaleFactor(item, 1).IsEnabled);
        Assert.True(item.IsValid);
    }

    [Fact]
    public async Task Default_2x()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Photo);

        Assert.Equal(2, item.SelectedScale.Value.Factor);
        Assert.Equal("Salida: 3840×2160", item.OutputSizeText);
        Assert.False(item.OutputSizeIsError);
    }

    [Fact]
    public async Task Factor_disabled()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Wide);

        Assert.False(Pick.ScaleFactor(item, 3).IsEnabled);
        Assert.NotNull(Pick.ScaleFactor(item, 3).DisabledReason);
        Assert.False(Pick.ScaleFactor(item, 4).IsEnabled);
        Assert.NotNull(Pick.ScaleFactor(item, 4).DisabledReason);
        Assert.True(Pick.ScaleFactor(item, 2).IsEnabled);
    }

    [Fact]
    public async Task Exact_links_aspect()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        item.SelectedScale = Pick.ScaleOf(item, ScaleKind.Exact);

        item.ExactWidthText = "3840";

        Assert.Equal("2160", item.ExactHeightText);
    }

    [Fact]
    public async Task Exact_height_links()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        item.SelectedScale = Pick.ScaleOf(item, ScaleKind.Exact);

        item.ExactHeightText = "1440";

        Assert.Equal("2560", item.ExactWidthText);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-5")]
    public async Task Exact_invalid(string text)
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        item.SelectedScale = Pick.ScaleOf(item, ScaleKind.Exact);

        item.ExactWidthText = text;

        Assert.True(item.OutputSizeIsError);
        Assert.False(item.IsValid);
        Assert.False(queue.CanProcess);
    }

    [Fact]
    public async Task Exact_too_big()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        item.SelectedScale = Pick.ScaleOf(item, ScaleKind.Exact);

        item.ExactWidthText = "99999";

        Assert.True(item.OutputSizeIsError);
        Assert.Contains("4x", item.OutputSizeText);
    }

    [Fact]
    public async Task Preset_4k()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);

        item.PresetCommand.Execute("4K");

        Assert.Equal(ScaleKind.Exact, item.SelectedScale.Value.Kind);
        Assert.Equal("Salida: 3840×2160", item.OutputSizeText);
    }

    [Fact]
    public async Task Preset_fits_inside()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Portrait);

        item.PresetCommand.Execute("4K");

        Assert.Equal(ScaleKind.Exact, item.SelectedScale.Value.Kind);
        var match = Regex.Match(item.OutputSizeText, @"Salida: (\d+)×(\d+)");
        Assert.True(match.Success, item.OutputSizeText);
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
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);

        // Unticked 1x adds frames only, so the row needs a target fps.
        item.SelectedScale = Pick.ScaleFactor(item, 1);
        item.CleanImage = false;
        Assert.False(item.IsValid);
        Assert.NotNull(item.InvalidReason);

        item.SelectedFps = Pick.Fps(item, 60);

        Assert.True(item.IsValid);
    }

    [Fact]
    public async Task No_upscale_reverts()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        item.SelectedFps = Pick.Fps(item, 60);
        item.SelectedScale = Pick.ScaleFactor(item, 1);
        item.CleanImage = false;

        item.SelectedFps = Pick.Fps(item, null);

        // Without added frames there is nothing left to do: the image is cleaned again, and 1x stays.
        Assert.Equal(1, item.SelectedScale.Value.Factor);
        Assert.True(item.CleanImage);
        Assert.True(item.IsCleanImageEditable);
        Assert.True(item.IsValid);
    }

    [Fact]
    public async Task No_upscale_quality()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        item.SelectedFps = Pick.Fps(item, 60);
        item.SelectedScale = Pick.ScaleFactor(item, 1);
        item.CleanImage = false;

        Assert.False(item.IsQualityEnabled);
        Assert.Equal("Salida: 1280×720", item.OutputSizeText);
    }

    [Fact]
    public async Task Summary_texts()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var photo = await Harness.AddAsync(queue, Samples.Photo);
        var clip = await Harness.AddAsync(queue, Samples.Clip);

        Assert.Equal("2x", photo.SummaryText);
        photo.SelectedScale = Pick.ScaleFactor(photo, 1.5);
        Assert.Equal("1,5x", photo.SummaryText);
        photo.SelectedScale = Pick.ScaleOf(photo, ScaleKind.Exact);
        photo.ExactWidthText = "3840";
        Assert.Equal("3840×2160", photo.SummaryText);

        clip.SelectedFps = Pick.Fps(clip, 60);
        Assert.Equal("2x · 60 fps", clip.SummaryText);
        clip.SelectedFps = Pick.Fps(clip, 120);
        clip.SelectedScale = Pick.ScaleFactor(clip, 1);
        clip.CleanImage = false;
        Assert.Equal("120 fps", clip.SummaryText);
    }

    // ---------- Quality presets ----------

    [Fact]
    public async Task New_row_selects_no_preset_because_its_default_quality_is_3()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Photo);

        // The default row is VSR at quality 3; the presets use quality 4, so none matches.
        Assert.Equal(3, item.PresetOptions.Count);
        Assert.Null(item.SelectedPreset);
    }

    [Fact]
    public async Task Each_preset_sets_method_quality_and_intensity()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);

        item.SelectedPreset = item.PresetOptions[0];   // Fast
        Assert.Equal(MethodChoice.Vsr, item.SelectedMethod.Value);
        Assert.Equal(4, item.SelectedQuality.Value);
        Assert.Equal(50, item.MixIntensity);
        Assert.Same(item.PresetOptions[0], item.SelectedPreset);

        item.MixIntensity = 20;
        item.SelectedPreset = item.PresetOptions[1];   // Balanced
        Assert.Equal(MethodChoice.Mixed, item.SelectedMethod.Value);
        Assert.Equal(4, item.SelectedQuality.Value);
        Assert.Equal(50, item.MixIntensity);
        Assert.Same(item.PresetOptions[1], item.SelectedPreset);

        item.SelectedPreset = item.PresetOptions[2];   // Quality
        Assert.Equal(MethodChoice.Generative, item.SelectedMethod.Value);
        Assert.Equal(4, item.SelectedQuality.Value);
        Assert.Equal(50, item.MixIntensity);
        Assert.Same(item.PresetOptions[2], item.SelectedPreset);
    }

    [Fact]
    public async Task Changing_the_intensity_by_hand_after_balanced_leaves_no_preset()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        item.SelectedPreset = item.PresetOptions[1];   // Balanced
        Assert.Same(item.PresetOptions[1], item.SelectedPreset);

        item.MixIntensity = 70;

        Assert.Equal(MethodChoice.Mixed, item.SelectedMethod.Value);
        Assert.Null(item.SelectedPreset);
    }

    [Fact]
    public async Task Balanced_and_quality_are_disabled_with_the_method_reason_when_generative_is_missing()
    {
        var fake = Samples.NewFake();
        fake.Startup = fake.Startup with { GenerativeAvailable = false, GenerativeReason = "Falta el modelo." };
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);

        Assert.True(item.PresetOptions[0].IsEnabled);
        Assert.Null(item.PresetOptions[0].DisabledReason);
        Assert.False(item.PresetOptions[1].IsEnabled);
        Assert.Equal(Pick.Method(item, MethodChoice.Mixed).DisabledReason, item.PresetOptions[1].DisabledReason);
        Assert.Equal("El escalado generativo no está disponible: Falta el modelo.", item.PresetOptions[1].DisabledReason);
        Assert.False(item.PresetOptions[2].IsEnabled);
        Assert.Equal(Pick.Method(item, MethodChoice.Generative).DisabledReason, item.PresetOptions[2].DisabledReason);

        item.SelectedPreset = item.PresetOptions[1];
        item.SelectedPreset = item.PresetOptions[2];

        Assert.Equal(MethodChoice.Vsr, item.SelectedMethod.Value);
        Assert.Equal(3, item.SelectedQuality.Value);
        Assert.Equal(50, item.MixIntensity);
        Assert.Null(item.SelectedPreset);
    }

    // ---------- Method: VSR or generative ----------

    [Fact]
    public async Task Method_defaults_to_vsr()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Photo);

        Assert.Equal(3, item.MethodOptions.Count);
        Assert.Equal(MethodChoice.Vsr, item.SelectedMethod.Value);
        Assert.True(item.IsMethodEditable);
        Assert.False(item.IsGenerativeModelSelected);
    }

    [Fact]
    public async Task Generative_enabled_when_the_service_has_it()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Photo);

        Assert.True(Pick.Method(item, MethodChoice.Generative).IsEnabled);
        Assert.Null(Pick.Method(item, MethodChoice.Generative).DisabledReason);
        Assert.True(Pick.Method(item, MethodChoice.Vsr).IsEnabled);
    }

    [Fact]
    public async Task Generative_disabled_with_reason_when_not_available()
    {
        var fake = Samples.NewFake();
        fake.Startup = fake.Startup with { GenerativeAvailable = false, GenerativeReason = "Falta el modelo." };
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Photo);

        Assert.False(Pick.Method(item, MethodChoice.Generative).IsEnabled);
        Assert.Equal("El escalado generativo no está disponible: Falta el modelo.",
            Pick.Method(item, MethodChoice.Generative).DisabledReason);
        Assert.True(Pick.Method(item, MethodChoice.Vsr).IsEnabled);
    }

    [Fact]
    public async Task Generative_selected_disables_quality_names_the_method_and_previews_again()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        queue.Selected = item;
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa inicial");

        item.SelectedMethod = Pick.Method(item, MethodChoice.Generative);

        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "vista previa generativa");
        Assert.Equal(MethodChoice.Generative, fake.PreviewCalls[1].Request.Method);
        Assert.True(item.IsGenerativeModelSelected);
        Assert.False(item.IsQualityEnabled);
        Assert.Equal("2x · Generativo", item.SummaryText);
    }

    [Fact]
    public async Task Generative_with_vsr_unavailable_keeps_the_scale_choices_and_the_row_valid()
    {
        var fake = Samples.NewFake();
        fake.Startup = fake.Startup with { VsrAvailable = false, VsrReason = "Driver sin VSR." };
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);

        Assert.False(Pick.ScaleFactor(item, 2).IsEnabled); // VSR is the method: blocked
        item.SelectedMethod = Pick.Method(item, MethodChoice.Generative);

        Assert.True(Pick.ScaleFactor(item, 2).IsEnabled);
        Assert.True(Pick.ScaleOf(item, ScaleKind.Exact).IsEnabled);
        Assert.Equal("Salida: 3840×2160", item.OutputSizeText);
        Assert.True(item.IsValid);
    }

    [Fact]
    public async Task Generative_refused_for_an_input_larger_than_2048()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Huge); // 5000 x 3000

        var generative = Pick.Method(item, MethodChoice.Generative);
        Assert.False(generative.IsEnabled);
        Assert.Equal("El escalado generativo admite entradas de hasta 2048 píxeles por lado.", generative.DisabledReason);
        item.SelectedMethod = generative;
        Assert.Equal(MethodChoice.Vsr, item.SelectedMethod.Value);
        Assert.True(item.IsValid);
    }

    // ---------- Method: mixed ----------

    [Fact]
    public async Task Mixed_is_offered_and_defaults_to_50()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);

        Assert.Same(Pick.Method(item, MethodChoice.Mixed), item.MethodOptions[2]);
        OptionViewModel<MethodChoice> mixed = Pick.Method(item, MethodChoice.Mixed);
        Assert.True(mixed.IsVisible);
        Assert.True(mixed.IsEnabled);
        Assert.Null(mixed.DisabledReason);
        Assert.Equal(50, item.MixIntensity);
        Assert.Equal(MethodChoice.Vsr, item.SelectedMethod.Value);
    }

    [Fact]
    public async Task Intensity_snaps_to_tens_between_10_and_90()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);

        item.MixIntensity = 4;
        Assert.Equal(10, item.MixIntensity);
        item.MixIntensity = 55;
        Assert.Equal(60, item.MixIntensity);
        item.MixIntensity = 97;
        Assert.Equal(90, item.MixIntensity);
    }

    [Fact]
    public async Task Intensity_shows_only_in_mixed()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);

        Assert.False(item.IsMixIntensityVisible);
        item.SelectedMethod = Pick.Method(item, MethodChoice.Mixed);
        Assert.True(item.IsMixIntensityVisible);
        item.SelectedMethod = Pick.Method(item, MethodChoice.Generative);
        Assert.False(item.IsMixIntensityVisible);
        item.SelectedMethod = Pick.Method(item, MethodChoice.Mixed);
        item.SelectedMethod = Pick.Method(item, MethodChoice.Vsr);
        Assert.False(item.IsMixIntensityVisible);
    }

    [Fact]
    public async Task Quality_stays_enabled_in_mixed_and_is_disabled_in_generative()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);

        item.SelectedMethod = Pick.Method(item, MethodChoice.Mixed);
        Assert.True(item.IsQualityEnabled);
        item.SelectedMethod = Pick.Method(item, MethodChoice.Generative);
        Assert.False(item.IsQualityEnabled);
    }

    [Fact]
    public async Task Mixed_is_disabled_with_the_generative_reason_when_the_input_is_too_large()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Huge); // 5000 x 3000

        var mixed = Pick.Method(item, MethodChoice.Mixed);
        Assert.False(mixed.IsEnabled);
        Assert.Equal("El escalado generativo admite entradas de hasta 2048 píxeles por lado.", mixed.DisabledReason);
        item.SelectedMethod = mixed;
        Assert.Equal(MethodChoice.Vsr, item.SelectedMethod.Value);
        Assert.True(item.IsValid);
    }

    [Fact]
    public async Task Mixed_is_disabled_with_the_generative_reason_when_the_model_is_missing()
    {
        var fake = Samples.NewFake();
        fake.Startup = fake.Startup with { GenerativeAvailable = false, GenerativeReason = "Falta el modelo." };
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);

        var mixed = Pick.Method(item, MethodChoice.Mixed);
        Assert.False(mixed.IsEnabled);
        Assert.Equal("El escalado generativo no está disponible: Falta el modelo.", mixed.DisabledReason);
    }

    [Fact]
    public async Task Mixed_is_disabled_with_the_vsr_reason_when_vsr_is_blocked()
    {
        var fake = Samples.NewFake();
        fake.Startup = fake.Startup with { VsrAvailable = false, VsrReason = "Driver sin VSR." };
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);

        Assert.True(Pick.Method(item, MethodChoice.Generative).IsEnabled);
        var mixed = Pick.Method(item, MethodChoice.Mixed);
        Assert.False(mixed.IsEnabled);
        Assert.Equal("Driver sin VSR.", mixed.DisabledReason);
    }

    [Fact]
    public async Task Changing_the_intensity_restarts_the_preview()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        queue.Selected = item;
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa inicial");

        item.SelectedMethod = Pick.Method(item, MethodChoice.Mixed);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "vista previa mixta");
        item.MixIntensity = 30;

        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 3, "vista previa tras la intensidad");
        Assert.Equal(MethodChoice.Mixed, fake.PreviewCalls[2].Request.Method);
        Assert.Equal(30, fake.PreviewCalls[2].Request.MixIntensity);
    }

    [Fact]
    public async Task Request_carries_method_and_intensity()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        queue.Selected = item;
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa inicial");

        item.SelectedMethod = Pick.Method(item, MethodChoice.Mixed);
        item.MixIntensity = 30;
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "vista previa mixta");
        Assert.Equal(MethodChoice.Mixed, fake.PreviewCalls[1].Request.Method);
        Assert.Equal(30, fake.PreviewCalls[1].Request.MixIntensity);

        // Any other method carries the default intensity, whatever the row holds.
        item.SelectedMethod = Pick.Method(item, MethodChoice.Vsr);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 3, "vista previa VSR");
        Assert.Equal(MethodChoice.Vsr, fake.PreviewCalls[2].Request.Method);
        Assert.Equal(50, fake.PreviewCalls[2].Request.MixIntensity);
    }

    [Fact]
    public async Task Unticked_1x_has_no_method_and_the_request_is_vsr_without_scale()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.SelectedFps = Pick.Fps(clip, 60);
        clip.SelectedScale = Pick.ScaleFactor(clip, 1);
        clip.SelectedMethod = Pick.Method(clip, MethodChoice.Generative);
        clip.CleanImage = false;

        Assert.False(clip.IsMethodEditable);
        clip.GeneratePreviewCommand.Execute(null);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        Assert.Equal(ScaleKind.None, fake.PreviewCalls[0].Request.Scale.Kind);
        Assert.Equal(MethodChoice.Vsr, fake.PreviewCalls[0].Request.Method);

        clip.CleanImage = true;
        Assert.True(clip.IsMethodEditable);
    }

    // ---------- HDR (a video option) ----------

    [Fact]
    public async Task Hdr_alone_makes_an_unticked_1x_row_with_no_fps_valid()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.SelectedScale = Pick.ScaleFactor(clip, 1);
        clip.CleanImage = false;

        Assert.False(clip.IsValid);
        clip.Hdr = true;
        Assert.True(clip.IsValid);
        Assert.Null(clip.InvalidReason);
    }

    [Fact]
    public async Task Request_carries_the_hdr_settings_of_a_video()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.SelectedScale = Pick.ScaleFactor(clip, 1);
        clip.CleanImage = false;
        clip.Hdr = true;
        clip.HdrMaxNits = 1500;

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        JobRequest request = fake.ProcessCalls[0].Request;
        Assert.Equal(ScaleKind.None, request.Scale.Kind);
        Assert.Equal(new HdrChoice(100, 100, 50, 1500), request.Hdr);
    }

    // ---------- Clean image (1x of a video) ----------

    [Fact]
    public async Task Scale_options_have_no_none_choice()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Clip);

        Assert.DoesNotContain(item.ScaleOptions, o => o.Value.Kind == ScaleKind.None);
    }

    [Fact]
    public async Task Clean_image_default_ticked()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Clip);

        Assert.True(item.CleanImage);
    }

    [Fact]
    public async Task Clean_image_editable_only_at_1x_of_a_video()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);

        Assert.False(clip.IsCleanImageEditable); // 2x by default
        clip.SelectedScale = Pick.ScaleFactor(clip, 1);
        Assert.True(clip.IsCleanImageEditable);
        clip.SelectedScale = Pick.ScaleFactor(clip, 2);
        Assert.False(clip.IsCleanImageEditable);
        clip.SelectedScale = Pick.ScaleOf(clip, ScaleKind.Exact);
        Assert.False(clip.IsCleanImageEditable);
    }

    [Fact]
    public async Task Clean_image_never_editable_for_an_image()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var photo = await Harness.AddAsync(queue, Samples.Photo);

        Assert.False(photo.IsCleanImageEditable);
        photo.SelectedScale = Pick.ScaleFactor(photo, 1);
        Assert.False(photo.IsCleanImageEditable);
        Assert.True(photo.CleanImage);
    }

    [Fact]
    public async Task Clean_image_false_changes_nothing_at_2x_or_on_an_image()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var photo = await Harness.AddAsync(queue, Samples.Photo);
        var clip = await Harness.AddAsync(queue, Samples.Clip);

        photo.CleanImage = false;
        clip.CleanImage = false;

        Assert.True(photo.CleanImage);
        Assert.True(clip.CleanImage);
        Assert.Equal(2, clip.SelectedScale.Value.Factor);
        Assert.Equal("Salida: 3840×2160", photo.OutputSizeText);
        Assert.Equal("Salida: 2560×1440", clip.OutputSizeText);
    }

    [Fact]
    public async Task Clean_image_unticked_at_1x_keeps_the_choice_when_leaving_1x()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.SelectedScale = Pick.ScaleFactor(clip, 1);
        clip.CleanImage = false;

        clip.SelectedScale = Pick.ScaleFactor(clip, 2);

        Assert.True(clip.CleanImage);
        Assert.Equal("Salida: 2560×1440", clip.OutputSizeText);

        clip.SelectedScale = Pick.ScaleFactor(clip, 1);

        Assert.False(clip.CleanImage);
    }

    [Fact]
    public async Task Clean_image_unticked_at_1x_summary_says_no_clean_up()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.SelectedScale = Pick.ScaleFactor(clip, 1);
        clip.CleanImage = false;

        Assert.Equal("Sin limpiar", clip.SummaryText);
    }

    // ---------- FPS, codec, format ----------

    [Fact]
    public async Task Fps_disabled_60()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Clip60);

        Assert.False(Pick.Fps(item, 60).IsEnabled);
        Assert.NotNull(Pick.Fps(item, 60).DisabledReason);
        Assert.True(Pick.Fps(item, 120).IsEnabled);
    }

    [Fact]
    public async Task H264_disabled_big()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Full);
        item.Export.SelectedCodec = Pick.Codec(item, CodecChoice.H264);
        Assert.True(Pick.Codec(item, CodecChoice.H264).IsEnabled);

        item.SelectedScale = Pick.ScaleFactor(item, 3);

        Assert.False(Pick.Codec(item, CodecChoice.H264).IsEnabled);
        Assert.NotNull(Pick.Codec(item, CodecChoice.H264).DisabledReason);
        Assert.Equal(CodecChoice.Hevc, item.Export.SelectedCodec.Value);
    }

    [Fact]
    public async Task Image_quality_visible()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var jpeg = await Harness.AddAsync(queue, Samples.Jpeg);
        Assert.True(jpeg.IsImageQualityVisible);

        var photo = await Harness.AddAsync(queue, Samples.Photo);
        Assert.False(photo.IsImageQualityVisible);

        photo.SelectedFormat = Pick.Format(photo, ImageFormatChoice.Jpg);
        Assert.True(photo.IsImageQualityVisible);
    }

    [Fact]
    public async Task Alpha_warning()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.AlphaPhoto);

        item.SelectedFormat = Pick.Format(item, ImageFormatChoice.Jpg);
        Assert.NotNull(item.AlphaWarning);

        item.SelectedFormat = Pick.Format(item, ImageFormatChoice.Png);
        Assert.Null(item.AlphaWarning);

        item.SelectedFormat = Pick.Format(item, ImageFormatChoice.WebP);
        Assert.Null(item.AlphaWarning);
    }

    // ---------- Output name ----------

    [Fact]
    public async Task Suggested_follows()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);

        item.SelectedScale = Pick.ScaleFactor(item, 3);

        Assert.Equal("foto_3x.png", item.OutputName);
        Assert.False(item.OutputNameEdited);
    }

    [Fact]
    public async Task Edited_sticks()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        item.OutputName = "mi salida.png";

        item.SelectedScale = Pick.ScaleFactor(item, 3);

        Assert.Equal("mi salida.png", item.OutputName);
        Assert.True(item.OutputNameEdited);

        item.ResetOutputNameCommand.Execute(null);

        Assert.Equal("foto_3x.png", item.OutputName);
        Assert.False(item.OutputNameEdited);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b.mp4")]
    [InlineData("a\\b.mp4")]
    [InlineData("a:b.mp4")]
    [InlineData("a?.mp4")]
    public async Task Output_name_invalid(string name)
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);

        item.OutputName = name;

        Assert.False(item.IsValid);
        Assert.NotNull(item.InvalidReason);
        Assert.False(queue.CanProcess);
    }

    // ---------- Editing rules by state ----------

    [Fact]
    public async Task Not_editable_when_done()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");
        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Img\foto_2x.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => item.State == QueueItemState.Done, "fila lista");

        item.SelectedScale = Pick.ScaleFactor(item, 3);
        item.OutputName = "otro.png";

        Assert.False(item.IsEditable);
        Assert.Equal(2, item.SelectedScale.Value.Factor);
        Assert.Equal("foto_2x.png", item.OutputName);
    }

    [Fact]
    public async Task Requeue()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");
        fake.ProcessCalls[0].Fail(new ServiceException("Disco lleno."));
        await Wait.UntilAsync(() => item.State == QueueItemState.Failed, "fila con error");
        Assert.True(item.RequeueCommand.CanExecute(null));

        item.RequeueCommand.Execute(null);

        Assert.Equal(QueueItemState.Queued, item.State);
        Assert.Null(item.ErrorText);
        Assert.Null(item.ResultPath);
        Assert.True(item.IsEditable);
        item.SelectedScale = Pick.ScaleFactor(item, 3);
        Assert.Equal(3, item.SelectedScale.Value.Factor);
    }

    [Fact]
    public async Task Requeue_refused_while_queued()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);

        Assert.False(item.RequeueCommand.CanExecute(null));
    }

    // ---------- Preview (per row) ----------

    [Fact]
    public async Task Image_auto_preview()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var item = await Harness.AddAsync(queue, Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        fake.PreviewCalls[0].Complete(SomePreview);

        await Wait.UntilAsync(() => item.Preview != null, "vista previa lista");
        Assert.Equal(SomePreview, item.Preview);
    }

    [Fact]
    public async Task Image_debounce()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "primera vista previa");
        fake.PreviewCalls[0].Complete(SomePreview);

        item.SelectedScale = Pick.ScaleFactor(item, 3);
        item.SelectedScale = Pick.ScaleFactor(item, 4);
        item.SelectedScale = Pick.ScaleFactor(item, 2);

        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "vista previa tras el cambio");
        await Task.Delay(50); // give a superfluous request time to appear
        Assert.Equal(2, fake.PreviewCalls.Count);
        Assert.Equal(2, fake.PreviewCalls[1].Request.Scale.Factor);
    }

    [Fact]
    public async Task Preview_cleared()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        fake.PreviewCalls[0].Complete(SomePreview);
        await Wait.UntilAsync(() => item.Preview != null, "vista previa lista");

        item.SelectedScale = Pick.ScaleFactor(item, 3);

        Assert.Null(item.Preview);
    }

    [Fact]
    public async Task Stale_discarded()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "P1");

        item.SelectedScale = Pick.ScaleFactor(item, 3);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "P2");

        var p1 = fake.PreviewCalls[0];
        var p2 = fake.PreviewCalls[1];
        Assert.True(p1.Token.IsCancellationRequested);
        p1.Complete(new PreviewResult(Samples.Photo, @"C:\x\p1.png", false, TimeSpan.Zero, TimeSpan.Zero));
        p2.Complete(new PreviewResult(Samples.Photo, @"C:\x\p2.png", false, TimeSpan.Zero, TimeSpan.Zero));

        await Wait.UntilAsync(() => item.Preview != null, "vista previa lista");
        Assert.Equal(@"C:\x\p2.png", item.Preview!.ProcessedPath);
    }

    [Fact]
    public async Task Stale_result_after_cancel_discarded()
    {
        var fake = Samples.NewFake();
        fake.StubbornPreview = true; // the old request ignores its cancellation and completes late
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "P1");

        item.SelectedScale = Pick.ScaleFactor(item, 3);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "P2");

        fake.PreviewCalls[1].Complete(new PreviewResult(Samples.Photo, @"C:\x\p2.png", false, TimeSpan.Zero, TimeSpan.Zero));
        await Wait.UntilAsync(() => item.Preview != null, "vista previa lista");
        fake.PreviewCalls[0].Complete(new PreviewResult(Samples.Photo, @"C:\x\p1.png", false, TimeSpan.Zero, TimeSpan.Zero));
        await Task.Delay(50);

        Assert.Equal(@"C:\x\p2.png", item.Preview!.ProcessedPath);
    }

    [Fact]
    public async Task Preview_switch_discards_other_rows_result()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var a = await Harness.AddAsync(queue, Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa de A");

        var b = await Harness.AddAsync(queue, Samples.Jpeg);
        queue.Selected = b;
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "vista previa de B");

        fake.PreviewCalls[0].Complete(SomePreview);
        await Task.Delay(50);

        Assert.True(fake.PreviewCalls[0].Token.IsCancellationRequested);
        Assert.Null(a.Preview);
        Assert.Null(b.Preview);
    }

    [Fact]
    public async Task Preview_kept_per_item()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var a = await Harness.AddAsync(queue, Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa de A");
        fake.PreviewCalls[0].Complete(SomePreview);
        await Wait.UntilAsync(() => a.Preview != null, "vista previa de A lista");
        var b = await Harness.AddAsync(queue, Samples.Jpeg);

        queue.Selected = b;
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "vista previa de B");
        queue.Selected = a;
        await Task.Delay(50);

        Assert.Equal(2, fake.PreviewCalls.Count);
        Assert.Equal(SomePreview, a.Preview);
    }

    [Fact]
    public async Task Preview_blocked_while_processing()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        Assert.False(item.GeneratePreviewCommand.CanExecute(null));
        Assert.Equal(UiText.PreviewBlockedByRun, item.PreviewBlockReason);

        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Video\clip_2x.mp4", 2560, 1440, TimeSpan.Zero, 0, 0, []));
    }

    [Fact]
    public async Task Video_manual_only()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        await Task.Delay(50);
        Assert.Empty(fake.PreviewCalls);

        item.GeneratePreviewCommand.Execute(null);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        Assert.Equal(TimeSpan.Zero, fake.PreviewCalls[0].Cursor);

        item.CursorSeconds = 40;
        item.GeneratePreviewCommand.Execute(null);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "segunda vista previa");
        Assert.Equal(TimeSpan.FromSeconds(40), fake.PreviewCalls[1].Cursor);
    }

    [Fact]
    public async Task Cursor_clears()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        item.GeneratePreviewCommand.Execute(null);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        fake.PreviewCalls[0].Complete(SomePreview);
        await Wait.UntilAsync(() => item.Preview != null, "vista previa lista");

        item.CursorSeconds = 40;

        Assert.Null(item.Preview);
    }

    [Fact]
    public async Task Format_keeps_preview()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        fake.PreviewCalls[0].Complete(SomePreview);
        await Wait.UntilAsync(() => item.Preview != null, "vista previa lista");

        item.SelectedFormat = Pick.Format(item, ImageFormatChoice.Jpg);
        item.ImageQuality = 50;

        Assert.NotNull(item.Preview);
    }

    [Fact]
    public async Task Cursor_change_raises_only_cursor_and_preview_names()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        var names = new List<string>();
        int previewCommandChanges = 0;
        int otherCommandChanges = 0;
        item.PropertyChanged += (_, e) => names.Add(e.PropertyName ?? string.Empty);
        item.GeneratePreviewCommand.CanExecuteChanged += (_, _) => previewCommandChanges++;
        item.ResetOutputNameCommand.CanExecuteChanged += (_, _) => otherCommandChanges++;
        item.RequeueCommand.CanExecuteChanged += (_, _) => otherCommandChanges++;

        item.CursorSeconds = 40;

        string[] allowed = ["CursorSeconds", "CursorText", "Preview", "IsPreviewBusy"];
        Assert.Contains("CursorSeconds", names);
        Assert.Contains("CursorText", names);
        Assert.All(names, name => Assert.Contains(name, allowed));
        Assert.Equal(1, previewCommandChanges);
        Assert.Equal(0, otherCommandChanges);
    }

    // ---------- Preview files on disk ----------

    private static string NewPreviewFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "rtxenh-row-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    // The three clips of a video preview, written in the folder.
    private static PreviewResult VideoPreviewFiles(string folder, string id)
    {
        string original = Path.Combine(folder, id + "-original.mp4");
        string processed = Path.Combine(folder, id + "-processed.mp4");
        string sideBySide = Path.Combine(folder, id + "-sidebyside.mp4");
        foreach (string file in new[] { original, processed, sideBySide })
        {
            File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
        }
        return new PreviewResult(original, processed, true, TimeSpan.Zero, TimeSpan.FromSeconds(5), sideBySide);
    }

    // A picture preview: the processed PNG is written in the folder; the source is the user's own file.
    private static PreviewResult ImagePreviewFile(string source, string folder, string id)
    {
        string processed = Path.Combine(folder, id + ".png");
        File.WriteAllBytes(processed, new byte[] { 1, 2, 3 });
        return new PreviewResult(source, processed, false, TimeSpan.Zero, TimeSpan.Zero);
    }

    private static IEnumerable<string> VideoFilesOf(PreviewResult preview) =>
        new[] { preview.OriginalPath, preview.ProcessedPath, preview.SideBySidePath! };

    [Fact]
    public async Task Replaced_preview_files_are_deleted()
    {
        string folder = NewPreviewFolder();
        try
        {
            var fake = Samples.NewFake();
            await using var queue = await Harness.ReadyAsync(fake);
            var item = await Harness.AddAsync(queue, Samples.Clip);
            item.GeneratePreviewCommand.Execute(null);
            await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "primera vista previa");
            PreviewResult first = VideoPreviewFiles(folder, "first");
            fake.PreviewCalls[0].Complete(first);
            await Wait.UntilAsync(() => item.Preview == first, "primera lista");

            item.GeneratePreviewCommand.Execute(null);
            await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "segunda vista previa");
            PreviewResult second = VideoPreviewFiles(folder, "second");
            fake.PreviewCalls[1].Complete(second);
            await Wait.UntilAsync(() => item.Preview == second, "segunda lista");

            await Wait.UntilAsync(() => VideoFilesOf(first).All(f => !File.Exists(f)), "archivos de la primera");
            Assert.All(VideoFilesOf(second), f => Assert.True(File.Exists(f)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Ignored_late_preview_files_are_deleted()
    {
        string folder = NewPreviewFolder();
        try
        {
            var fake = Samples.NewFake();
            fake.StubbornPreview = true; // the old request ignores its cancellation and completes late
            await using var queue = await Harness.ReadyAsync(fake);
            var item = await Harness.AddAsync(queue, Samples.Clip);
            item.GeneratePreviewCommand.Execute(null);
            await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "P1");
            item.GeneratePreviewCommand.Execute(null);
            await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "P2");
            PreviewResult current = VideoPreviewFiles(folder, "current");
            fake.PreviewCalls[1].Complete(current);
            await Wait.UntilAsync(() => item.Preview == current, "P2 lista");

            PreviewResult late = VideoPreviewFiles(folder, "late");
            fake.PreviewCalls[0].Complete(late);

            await Wait.UntilAsync(() => VideoFilesOf(late).All(f => !File.Exists(f)), "archivos del resultado tardio");
            Assert.Same(current, item.Preview);
            Assert.All(VideoFilesOf(current), f => Assert.True(File.Exists(f)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Removed_row_deletes_its_preview_files()
    {
        string folder = NewPreviewFolder();
        try
        {
            var fake = Samples.NewFake();
            await using var queue = await Harness.ReadyAsync(fake);
            var item = await Harness.AddAsync(queue, Samples.Clip);
            item.GeneratePreviewCommand.Execute(null);
            await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
            PreviewResult preview = VideoPreviewFiles(folder, "kept");
            fake.PreviewCalls[0].Complete(preview);
            await Wait.UntilAsync(() => item.Preview == preview, "vista previa lista");

            queue.Selected = item;
            queue.RemoveSelectedCommand.Execute(null);

            await Wait.UntilAsync(() => VideoFilesOf(preview).All(f => !File.Exists(f)), "archivos de la fila quitada");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Result_of_removed_row_is_deleted_when_it_arrives()
    {
        string folder = NewPreviewFolder();
        try
        {
            var fake = Samples.NewFake();
            fake.StubbornPreview = true;
            await using var queue = await Harness.ReadyAsync(fake);
            var item = await Harness.AddAsync(queue, Samples.Clip);
            item.GeneratePreviewCommand.Execute(null);
            await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");

            queue.Selected = item;
            queue.RemoveSelectedCommand.Execute(null);
            PreviewResult late = VideoPreviewFiles(folder, "late");
            fake.PreviewCalls[0].Complete(late);

            await Wait.UntilAsync(() => VideoFilesOf(late).All(f => !File.Exists(f)), "archivos tras quitar la fila");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // A file the player still holds is skipped at first. A later deletion retries it once the handle is released.
    [Fact]
    public void Locked_preview_file_is_deleted_by_a_later_deletion()
    {
        string folder = NewPreviewFolder();
        try
        {
            PreviewResult locked = VideoPreviewFiles(folder, "locked");
            PreviewResult later = VideoPreviewFiles(folder, "later");
            using (new FileStream(locked.ProcessedPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                QueueItemViewModel.DeletePreviewFiles(locked);
                Assert.True(File.Exists(locked.ProcessedPath));
            }

            QueueItemViewModel.DeletePreviewFiles(later);

            Assert.False(File.Exists(locked.ProcessedPath));
            Assert.All(VideoFilesOf(later), f => Assert.False(File.Exists(f)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Replaced_picture_preview_keeps_the_source_photo()
    {
        string folder = NewPreviewFolder();
        try
        {
            string source = Path.Combine(folder, "foto-del-usuario.png");
            File.WriteAllBytes(source, new byte[] { 9, 9, 9 });
            var fake = Samples.NewFake();
            await using var queue = await Harness.ReadyAsync(fake);
            var item = await Harness.AddAsync(queue, Samples.Photo);
            await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
            PreviewResult first = ImagePreviewFile(source, folder, "first");
            fake.PreviewCalls[0].Complete(first);
            await Wait.UntilAsync(() => item.Preview == first, "primera lista");

            item.GeneratePreviewCommand.Execute(null);
            await Wait.UntilAsync(() => fake.PreviewCalls.Count == 2, "segunda vista previa");
            PreviewResult second = ImagePreviewFile(source, folder, "second");
            fake.PreviewCalls[1].Complete(second);
            await Wait.UntilAsync(() => item.Preview == second, "segunda lista");

            await Wait.UntilAsync(() => !File.Exists(first.ProcessedPath), "PNG de la primera vista previa");
            Assert.True(File.Exists(source));
            Assert.True(File.Exists(second.ProcessedPath));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Preview_error()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");

        fake.PreviewCalls[0].Fail(new ServiceException("Vista previa fallida."));
        await Wait.UntilAsync(() => item.PreviewErrorText != null, "mensaje de error");

        Assert.Equal("Vista previa fallida.", item.PreviewErrorText);
        Assert.Null(item.PreviewBlockReason);
        Assert.Null(queue.CannotProcessReason);
    }

    [Fact]
    public async Task Preview_limit_text()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var long1 = await Harness.AddAsync(queue, Samples.Long);
        Assert.Equal("Vista previa: 5,0 s (máx. 15 % del video)", long1.PreviewLimitText);

        var short1 = await Harness.AddAsync(queue, Samples.Short);
        Assert.Equal("Vista previa: 3,0 s (máx. 15 % del video)", short1.PreviewLimitText);
    }

    // ---------- Notifications ----------

    [Fact]
    public async Task Notifications_go_through_captured_context()
    {
        var context = new QueueContext();
        var fake = Samples.NewFake();
        QueueViewModel queue;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            queue = new QueueViewModel(fake, new FakeOutputPlanner(), new FakeSettingsStore(), new FakeShell(),
                TimeSpan.FromMilliseconds(10));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }
        await using (queue)
        {
            await queue.AddAsync(new[] { Samples.Clip });
            var item = queue.Items[0];
            int raised = 0;
            item.PropertyChanged += (_, _) => Interlocked.Increment(ref raised);

            await Task.Run(() => { item.DividerPosition = 0.3; });

            Assert.True(context.PostCount > 0);
            Assert.Equal(0, Volatile.Read(ref raised));
            context.Pump();
            Assert.True(Volatile.Read(ref raised) > 0);
        }
    }

    // ---------- Export options: quality, lossless, audio ----------

    [Fact]
    public async Task New_row_defaults()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var clip = await Harness.AddAsync(queue, Samples.Clip);

        Assert.Equal(80, clip.Export.EncodeQuality);
        Assert.Equal(90, clip.ImageQuality);
        Assert.False(clip.Lossless);
        Assert.Equal(AudioChoice.Original, clip.Export.SelectedAudio.Value);
        Assert.Equal(192, clip.Export.SelectedAudioBitrate.Value);
    }

    [Fact]
    public async Task Quality_setters_snap_to_tens()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        var photo = await Harness.AddAsync(queue, Samples.Photo);

        clip.Export.EncodeQuality = 84;
        Assert.Equal(80, clip.Export.EncodeQuality);
        clip.Export.EncodeQuality = 85;
        Assert.Equal(90, clip.Export.EncodeQuality);
        clip.Export.EncodeQuality = 3;
        Assert.Equal(10, clip.Export.EncodeQuality);
        clip.Export.EncodeQuality = 140;
        Assert.Equal(100, clip.Export.EncodeQuality);

        photo.ImageQuality = 84;
        Assert.Equal(80, photo.ImageQuality);
        photo.ImageQuality = 3;
        Assert.Equal(10, photo.ImageQuality);
    }

    [Fact]
    public async Task Lossless_shows_only_for_webp_and_hides_the_quality_slider()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        var photo = await Harness.AddAsync(queue, Samples.Photo);

        // A video is never a WebP picture, and a PNG picture has no quality slider.
        Assert.False(clip.IsLosslessVisible);
        Assert.False(clip.IsImageQualityVisible);
        Assert.False(photo.IsLosslessVisible);
        Assert.False(photo.IsImageQualityVisible);

        photo.SelectedFormat = Pick.Format(photo, ImageFormatChoice.WebP);
        Assert.True(photo.IsLosslessVisible);
        Assert.True(photo.IsImageQualityVisible);

        photo.Lossless = true;
        Assert.True(photo.IsLosslessVisible);
        Assert.False(photo.IsImageQualityVisible);

        photo.SelectedFormat = Pick.Format(photo, ImageFormatChoice.Jpg);
        Assert.False(photo.IsLosslessVisible);
        Assert.True(photo.IsImageQualityVisible);
    }

    [Fact]
    public async Task Lossless_does_not_reach_a_jpg_request()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        queue.BatchFolder = @"C:\x\salida";
        var photo = await Harness.AddAsync(queue, Samples.Photo);
        photo.SelectedFormat = Pick.Format(photo, ImageFormatChoice.WebP);
        photo.Lossless = true;
        photo.SelectedFormat = Pick.Format(photo, ImageFormatChoice.Jpg);

        Assert.True(photo.IsImageQualityVisible);
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        Assert.False(fake.ProcessCalls[0].Request.Lossless);
        fake.ProcessCalls[0].Complete(new ProcessResult(fake.ProcessCalls[0].Request.OutputPath, 1920, 1080,
            TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Audio_controls_hide_for_a_video_without_audio_and_for_pictures()
    {
        var fake = Samples.NewFake();
        const string silentPath = @"C:\x\mudo.mp4";
        fake.Files[silentPath] = Samples.Video(silentPath, 1280, 720, 30, 10) with { AudioCodec = null };
        await using var queue = await Harness.ReadyAsync(fake);

        var clip = await Harness.AddAsync(queue, Samples.Clip);
        var silent = await Harness.AddAsync(queue, silentPath);
        var photo = await Harness.AddAsync(queue, Samples.Photo);

        Assert.True(clip.Export.IsAudioVisible);
        Assert.False(silent.Export.IsAudioVisible);
        Assert.False(photo.Export.IsAudioVisible);
        Assert.Equal(3, clip.Export.AudioOptions.Count);
    }

    [Fact]
    public async Task Bitrate_shows_only_with_aac()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        Assert.False(clip.Export.IsAudioBitrateVisible);

        clip.Export.SelectedAudio = clip.Export.AudioOptions.Single(o => o.Value == AudioChoice.Aac);
        Assert.True(clip.Export.IsAudioBitrateVisible);

        clip.Export.SelectedAudio = clip.Export.AudioOptions.Single(o => o.Value == AudioChoice.None);
        Assert.False(clip.Export.IsAudioBitrateVisible);
    }

    [Fact]
    public async Task Export_options_do_not_restart_the_preview()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var photo = await Harness.AddAsync(queue, Samples.Photo);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        fake.PreviewCalls[0].Complete(SomePreview);
        await Wait.UntilAsync(() => photo.Preview != null, "vista previa lista");

        photo.SelectedFormat = Pick.Format(photo, ImageFormatChoice.WebP);
        photo.Lossless = true;
        photo.ImageQuality = 50;
        photo.Export.EncodeQuality = 50;
        photo.Export.SelectedAudio = photo.Export.AudioOptions.Single(o => o.Value == AudioChoice.None);
        photo.Export.SelectedAudioBitrate = photo.Export.AudioBitrateOptions.Single(o => o.Value == 128);

        Assert.NotNull(photo.Preview);
        Assert.Single(fake.PreviewCalls);
    }

    // ---------- HDR conversion of a video ----------

    [Fact]
    public async Task Hdr_defaults()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        var clip = await Harness.AddAsync(queue, Samples.Clip);

        Assert.False(clip.Hdr);
        Assert.Equal(100, clip.HdrContrast);
        Assert.Equal(100, clip.HdrSaturation);
        Assert.Equal(50, clip.HdrMiddleGray);
        Assert.Equal(1000, clip.HdrMaxNits);
    }

    [Fact]
    public async Task Hdr_setters_snap_and_clamp()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);

        clip.HdrContrast = 143;
        Assert.Equal(140, clip.HdrContrast);
        clip.HdrContrast = 250;
        Assert.Equal(200, clip.HdrContrast);
        clip.HdrContrast = -5;
        Assert.Equal(0, clip.HdrContrast);

        clip.HdrSaturation = 155;
        Assert.Equal(160, clip.HdrSaturation);
        clip.HdrSaturation = 999;
        Assert.Equal(200, clip.HdrSaturation);

        clip.HdrMiddleGray = 4;
        Assert.Equal(10, clip.HdrMiddleGray);
        clip.HdrMiddleGray = 55;
        Assert.Equal(60, clip.HdrMiddleGray);
        clip.HdrMiddleGray = 500;
        Assert.Equal(100, clip.HdrMiddleGray);

        clip.HdrMaxNits = 1234;
        Assert.Equal(1200, clip.HdrMaxNits);
        clip.HdrMaxNits = 100;
        Assert.Equal(400, clip.HdrMaxNits);
        clip.HdrMaxNits = 9000;
        Assert.Equal(2000, clip.HdrMaxNits);
    }

    [Fact]
    public async Task Hdr_shows_only_for_videos_and_its_sliders_only_when_ticked()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        var photo = await Harness.AddAsync(queue, Samples.Photo);

        Assert.True(clip.IsHdrVisible);
        Assert.False(photo.IsHdrVisible);
        Assert.False(clip.IsHdrSettingsVisible);

        clip.Hdr = true;
        Assert.True(clip.IsHdrSettingsVisible);
        clip.Hdr = false;
        Assert.False(clip.IsHdrSettingsVisible);

        // A picture has no HDR: the setter does not take it.
        photo.Hdr = true;
        Assert.False(photo.Hdr);
        Assert.False(photo.IsHdrSettingsVisible);
    }

    [Fact]
    public async Task Hdr_disables_h264_and_moves_the_row_to_hevc()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.Export.SelectedCodec = Pick.Codec(clip, CodecChoice.H264);
        Assert.Equal(CodecChoice.H264, clip.Export.SelectedCodec.Value);

        clip.Hdr = true;

        OptionViewModel<CodecChoice> h264 = Pick.Codec(clip, CodecChoice.H264);
        Assert.False(h264.IsEnabled);
        Assert.Equal("HDR necesita 10 bits: H.264 no los admite. Use HEVC o AV1.", h264.DisabledReason);
        Assert.Equal(CodecChoice.Hevc, clip.Export.SelectedCodec.Value);

        // Without HDR the choice is offered again, but the row stays on HEVC.
        clip.Hdr = false;
        Assert.True(h264.IsEnabled);
        Assert.Equal(CodecChoice.Hevc, clip.Export.SelectedCodec.Value);
    }

    [Fact]
    public async Task Hdr_alone_makes_a_1x_row_valid()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.SelectedScale = Pick.ScaleFactor(clip, 1);
        clip.CleanImage = false;
        Assert.False(clip.IsValid);
        Assert.Equal("Sin limpiar la imagen hay que añadir fotogramas (60 o 120 fps).", clip.InvalidReason);

        clip.Hdr = true;

        Assert.True(clip.IsValid);
        Assert.Null(clip.InvalidReason);
        // A preview is never HDR: a row whose only job is HDR has no preview, and says so.
        Assert.Equal("La conversión a HDR no se ve en la vista previa.", clip.PreviewBlockReason);
        Assert.False(clip.GeneratePreviewCommand.CanExecute(null));
    }

    [Fact]
    public async Task Hdr_is_disabled_with_the_service_reason()
    {
        var fake = Samples.NewFake();
        fake.Startup = fake.Startup with { HdrAvailable = false, HdrReason = "Falta nvngx_truehdr.dll." };
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);

        Assert.False(clip.IsHdrEnabled);
        Assert.Equal("Falta nvngx_truehdr.dll.", clip.HdrDisabledReason);
        clip.Hdr = true;
        Assert.False(clip.Hdr);
        Assert.False(clip.IsHdrSettingsVisible);

        // A row ticked while HDR was offered loses the tick when the service stops offering it.
        fake.Startup = fake.Startup with { HdrAvailable = true, HdrReason = null };
        await queue.InitializeAsync();
        Assert.True(clip.IsHdrEnabled);
        Assert.Null(clip.HdrDisabledReason);
        clip.Hdr = true;
        Assert.True(clip.Hdr);

        fake.Startup = fake.Startup with { HdrAvailable = false, HdrReason = "Falta nvngx_truehdr.dll." };
        await queue.InitializeAsync();
        Assert.False(clip.Hdr);
        Assert.False(clip.IsHdrEnabled);
    }

    [Fact]
    public async Task Hdr_options_do_not_restart_the_preview()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.GeneratePreviewCommand.Execute(null);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        fake.PreviewCalls[0].Complete(SomePreview);
        await Wait.UntilAsync(() => clip.Preview != null, "vista previa lista");

        clip.Hdr = true;
        clip.HdrContrast = 120;
        clip.HdrSaturation = 90;
        clip.HdrMiddleGray = 30;
        clip.HdrMaxNits = 1500;

        Assert.NotNull(clip.Preview);
        Assert.Single(fake.PreviewCalls);
    }

    [Fact]
    public async Task Request_carries_hdr_and_its_settings()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        queue.BatchFolder = @"C:\x\salida";
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.SelectedScale = Pick.ScaleFactor(clip, 1);
        clip.CleanImage = false;
        clip.Hdr = true;
        clip.HdrContrast = 120;
        clip.HdrSaturation = 90;
        clip.HdrMiddleGray = 30;
        clip.HdrMaxNits = 1500;

        Assert.Contains("HDR", clip.SummaryText);
        Assert.EndsWith("_hdr.mp4", clip.OutputName);

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        JobRequest request = fake.ProcessCalls[0].Request;
        Assert.Equal(ScaleKind.None, request.Scale.Kind);
        Assert.Equal(new HdrChoice(120, 90, 30, 1500), request.Hdr);
        fake.ProcessCalls[0].Complete(new ProcessResult(request.OutputPath, 1280, 720, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Preview_request_never_carries_hdr()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.Hdr = true;

        clip.GeneratePreviewCommand.Execute(null);
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");

        Assert.Null(fake.PreviewCalls[0].Request.Hdr);
    }
}
