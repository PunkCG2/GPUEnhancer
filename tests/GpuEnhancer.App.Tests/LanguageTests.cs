using System.Globalization;
using GpuEnhancer.App.Logic;
using GpuEnhancer.App.Services;
using GpuEnhancer.App.ViewModels;
using Engine = GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.App.Tests;

// The language of the queue: initial choice, saving, live texts, and what a change must not touch. No GPU is used:
// the queue runs on the fake service.
public sealed class LanguageTests
{
    // Built without a synchronization context, as Harness does; the localizer is the one the queue uses.
    private static QueueViewModel Build(FakeEnhancerService fake, FakeSettingsStore settings, string uiCulture,
        AppLanguage? forced = null, Localizer? localizer = null)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            return new QueueViewModel(fake, new FakeOutputPlanner(), settings, new FakeShell(),
                TimeSpan.FromMilliseconds(10), localizer ?? new Localizer(AppLanguage.Es),
                CultureInfo.GetCultureInfo(uiCulture), forced);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static string Text(AppLanguage language, string key) => Localizer.GetFor(language, key);

    [Fact]
    public void Initial_from_settings()
    {
        var settings = new FakeSettingsStore(new AppSettings(null, true, "en"));
        using var _ = new Restore();
        var queue = Build(Samples.NewFake(), settings, "pt-PT");

        Assert.Equal(AppLanguage.En, queue.SelectedLanguage.Language);
    }

    [Fact]
    public void Initial_from_windows()
    {
        using var _ = new Restore();
        Assert.Equal(AppLanguage.PtBr, Build(Samples.NewFake(), new FakeSettingsStore(), "pt-PT").SelectedLanguage.Language);
        Assert.Equal(AppLanguage.En, Build(Samples.NewFake(), new FakeSettingsStore(), "fr-FR").SelectedLanguage.Language);
        Assert.Equal(AppLanguage.Es, Build(Samples.NewFake(), new FakeSettingsStore(), "es-MX").SelectedLanguage.Language);
    }

    [Fact]
    public void Initial_bad_setting_falls_back_to_windows()
    {
        using var _ = new Restore();
        var settings = new FakeSettingsStore(new AppSettings(null, true, "xx"));

        Assert.Equal(AppLanguage.Es, Build(Samples.NewFake(), settings, "es-ES").SelectedLanguage.Language);
    }

    [Fact]
    public void Forced_language_wins_over_settings_and_is_not_saved()
    {
        using var _ = new Restore();
        var settings = new FakeSettingsStore(new AppSettings(null, true, "pt-BR"));
        var queue = Build(Samples.NewFake(), settings, "es-ES", AppLanguage.En);

        Assert.Equal(AppLanguage.En, queue.SelectedLanguage.Language);
        Assert.Equal(0, settings.SaveCount);
        Assert.Equal("pt-BR", settings.Current.Language);
    }

    [Fact]
    public async Task Method_options_follow_the_language()
    {
        using var _ = new Restore();
        var fake = Samples.NewFake();
        await using var queue = Build(fake, new FakeSettingsStore(), "es-ES");
        await queue.InitializeAsync();
        var item = await Harness.AddAsync(queue, Samples.Photo);
        OptionViewModel<MethodChoice> vsr = Pick.Method(item, MethodChoice.Vsr);
        OptionViewModel<MethodChoice> generative = Pick.Method(item, MethodChoice.Generative);

        Assert.Equal("RTX VSR", vsr.Label);
        Assert.Equal("Generativo", generative.Label);
        queue.SelectedLanguage = queue.Languages.Single(l => l.Language == AppLanguage.En);
        Assert.Equal("RTX VSR", vsr.Label);
        Assert.Equal("Generative", generative.Label);
        queue.SelectedLanguage = queue.Languages.Single(l => l.Language == AppLanguage.PtBr);
        Assert.Equal("Generativo", generative.Label);
    }

    [Fact]
    public void Languages_have_their_own_names()
    {
        using var _ = new Restore();
        var queue = Build(Samples.NewFake(), new FakeSettingsStore(), "es-ES");

        Assert.Equal(new[] { "Español", "English", "Português (Brasil)" }, queue.Languages.Select(l => l.NativeName));
    }

    [Fact]
    public void Select_saves_once_and_same_language_does_not_save()
    {
        using var _ = new Restore();
        var settings = new FakeSettingsStore();
        var queue = Build(Samples.NewFake(), settings, "es-ES");

        queue.SelectedLanguage = queue.Languages.Single(l => l.Language == AppLanguage.En);
        Assert.Equal(1, settings.SaveCount);
        Assert.Equal("en", settings.Current.Language);

        queue.SelectedLanguage = queue.Languages.Single(l => l.Language == AppLanguage.En);
        Assert.Equal(1, settings.SaveCount);
    }

    [Fact]
    public async Task Switch_updates_texts_and_back_restores_them()
    {
        using var _ = new Restore();
        var fake = Samples.NewFake();
        await using var queue = Build(fake, new FakeSettingsStore(), "es-ES");
        await queue.InitializeAsync();
        var item = await Harness.AddAsync(queue, Samples.Clip);

        Assert.Equal("En cola", item.StateText);
        Assert.Equal("Aplicar a todos los videos", queue.ApplyToAllText);
        Assert.Equal("Vista previa: 5,0 s (máx. 15 % del video)", item.PreviewLimitText);

        queue.SelectedLanguage = queue.Languages.Single(l => l.Language == AppLanguage.En);

        Assert.Equal(Text(AppLanguage.En, "State_Queued"), item.StateText);
        Assert.Equal(Text(AppLanguage.En, "Settings_ApplyToAllVideos"), queue.ApplyToAllText);
        Assert.Equal(new Localizer(AppLanguage.En).Format("Preview_Limit", 5.0, 15), item.PreviewLimitText);
        Assert.Equal(Text(AppLanguage.En, "Option_Exact"), item.ScaleOptions.Single(o => o.Value.Kind == ScaleKind.Exact).Label);

        queue.SelectedLanguage = queue.Languages.Single(l => l.Language == AppLanguage.Es);

        Assert.Equal("En cola", item.StateText);
        Assert.Equal("Aplicar a todos los videos", queue.ApplyToAllText);
        Assert.Equal("Exacto", item.ScaleOptions.Single(o => o.Value.Kind == ScaleKind.Exact).Label);
    }

    [Fact]
    public async Task Switch_keeps_settings_selection_and_state()
    {
        using var _ = new Restore();
        var fake = Samples.NewFake();
        await using var queue = Build(fake, new FakeSettingsStore(), "es-ES");
        await queue.InitializeAsync();
        var item = await Harness.AddAsync(queue, Samples.Clip);
        item.SelectedScale = Pick.ScaleFactor(item, 3);
        item.SelectedFps = Pick.Fps(item, 60);
        item.Export.SelectedCodec = Pick.Codec(item, CodecChoice.H264);
        item.OutputName = "mi salida";
        int previews = fake.PreviewCalls.Count;

        queue.SelectedLanguage = queue.Languages.Single(l => l.Language == AppLanguage.PtBr);

        Assert.Same(queue.Items[0], queue.Selected);
        Assert.Equal(3, item.SelectedScale.Value.Factor);
        Assert.Equal(60, item.SelectedFps.Value);
        Assert.Equal(CodecChoice.H264, item.Export.SelectedCodec.Value);
        Assert.Equal("mi salida", item.OutputName);
        Assert.Equal(QueueItemState.Queued, item.State);
        Assert.Equal(previews, fake.PreviewCalls.Count);
    }

    [Fact]
    public async Task Switch_during_run_keeps_the_run_and_its_percentage()
    {
        using var _ = new Restore();
        var fake = Samples.NewFake();
        await using var queue = Build(fake, new FakeSettingsStore(), "es-ES");
        await queue.InitializeAsync();
        await queue.AddAsync(new[] { Samples.Photo });
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");
        fake.ProcessCalls[0].Report(50, 100, 10);

        queue.SelectedLanguage = queue.Languages.Single(l => l.Language == AppLanguage.En);

        Assert.True(queue.IsBusy);
        Assert.False(fake.ProcessCalls[0].Token.IsCancellationRequested);
        Assert.Equal(new Localizer(AppLanguage.En).Format("State_ProcessingPercent", 50), queue.Items[0].StateText);

        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Img\foto_2x.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
        Assert.Equal(QueueItemState.Done, queue.Items[0].State);
    }

    [Fact]
    public async Task Batch_message_is_read_again_in_the_new_language()
    {
        using var _ = new Restore();
        var fake = Samples.NewFake();
        await using var queue = Build(fake, new FakeSettingsStore(), "es-ES");
        await queue.InitializeAsync();
        await queue.AddAsync(new[] { Samples.Photo });
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");
        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Img\foto_2x.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
        Assert.Equal("Lote terminado: 1 listos, 0 con error", queue.MessageText);

        queue.SelectedLanguage = queue.Languages.Single(l => l.Language == AppLanguage.En);

        Assert.Equal(new Localizer(AppLanguage.En).Format("Msg_RunFinished", 1, 0), queue.MessageText);
    }

    [Fact]
    public async Task Service_error_text_is_kept_and_technical_detail_is_exposed()
    {
        using var _ = new Restore();
        var fake = Samples.NewFake();
        await using var queue = Build(fake, new FakeSettingsStore(), "es-ES");
        await queue.InitializeAsync();
        await queue.AddAsync(new[] { Samples.Clip });
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");
        fake.ProcessCalls[0].Fail(new ServiceException("Disco lleno.", "ffmpeg: No space left on device"));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");

        queue.SelectedLanguage = queue.Languages.Single(l => l.Language == AppLanguage.En);

        Assert.Equal("Disco lleno.", queue.Items[0].ErrorText);
        Assert.Equal("ffmpeg: No space left on device", queue.Items[0].ErrorDetail);
    }

    [Fact]
    public async Task Numbers_follow_the_language()
    {
        using var _ = new Restore();
        var fake = Samples.NewFake();
        await using var queue = Build(fake, new FakeSettingsStore(), "es-ES");
        await queue.InitializeAsync();
        var item = await Harness.AddAsync(queue, Samples.Photo);
        OptionViewModel<ScaleChoice> factor = Pick.ScaleFactor(item, 1.5);

        Assert.Equal("1,5x", factor.Label);
        queue.SelectedLanguage = queue.Languages.Single(l => l.Language == AppLanguage.En);
        Assert.Equal("1.5x", factor.Label);
        queue.SelectedLanguage = queue.Languages.Single(l => l.Language == AppLanguage.PtBr);
        Assert.Equal("1,5x", factor.Label);
    }

    [Fact]
    public async Task Engine_language_follows_the_localizer_and_stops_after_dispose()
    {
        var localizer = new Localizer(AppLanguage.Es);
        using var _ = new Restore();
        var service = new EnhancerService(TestTools.AppDirectory, Path.Combine(Path.GetTempPath(), "GpuEnhancer-lang-test"), localizer);
        Assert.Equal(Engine.EngineLanguage.Es, Engine.EngineText.Language);

        localizer.Language = AppLanguage.En;
        Assert.Equal(Engine.EngineLanguage.En, Engine.EngineText.Language);

        localizer.Language = AppLanguage.PtBr;
        Assert.Equal(Engine.EngineLanguage.PtBr, Engine.EngineText.Language);

        await service.DisposeAsync();
        localizer.Language = AppLanguage.En;
        Assert.Equal(Engine.EngineLanguage.PtBr, Engine.EngineText.Language);
    }

    // Restores the process-wide engine language to Spanish (the other tests assert Spanish engine messages).
    private sealed class Restore : IDisposable
    {
        public void Dispose() => Engine.EngineText.Language = Engine.EngineLanguage.Es;
    }
}
