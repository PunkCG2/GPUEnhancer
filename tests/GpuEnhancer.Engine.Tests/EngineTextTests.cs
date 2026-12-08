using System.Globalization;
using System.Text.RegularExpressions;
using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

/// Tests that change EngineText.Language live in this collection: it never runs in parallel with other tests.
[CollectionDefinition("EngineLanguage", DisableParallelization = true)]
public sealed class EngineLanguageCollection
{
}

/// Sets a language for one test and restores Spanish on Dispose, also when the test fails.
internal sealed class LanguageScope : IDisposable
{
    public LanguageScope(EngineLanguage language) => EngineText.Language = language;

    public void Dispose() => EngineText.Language = EngineLanguage.Es;
}

[Collection("EngineLanguage")]
public sealed class EngineTextTests
{
    private static readonly EngineLanguage[] AllLanguages = [EngineLanguage.Es, EngineLanguage.En, EngineLanguage.PtBr];

    private sealed record Case(string Name, Action Act, string Spanish, string? Data);

    [Fact]
    public void Same_keys_everywhere()
    {
        var spanish = EngineText.KeysFor(EngineLanguage.Es).ToHashSet();

        Assert.True(spanish.SetEquals(EngineText.KeysFor(EngineLanguage.En)));
        Assert.True(spanish.SetEquals(EngineText.KeysFor(EngineLanguage.PtBr)));
        Assert.True(spanish.SetEquals(EngineText.Keys));
    }

    [Fact]
    public void No_empty_values()
    {
        foreach (EngineLanguage language in AllLanguages)
        {
            foreach (string key in EngineText.KeysFor(language))
                Assert.False(string.IsNullOrWhiteSpace(EngineText.GetFor(language, key)), $"{language} {key}");
        }
    }

    [Fact]
    public void Same_placeholders()
    {
        foreach (string key in EngineText.Keys)
        {
            string[] expected = Placeholders(EngineText.GetFor(EngineLanguage.Es, key));
            Assert.Equal(expected, Placeholders(EngineText.GetFor(EngineLanguage.En, key)));
            Assert.Equal(expected, Placeholders(EngineText.GetFor(EngineLanguage.PtBr, key)));
        }
    }

    [Fact]
    public void Default_is_spanish()
    {
        Assert.Equal(EngineLanguage.Es, EngineText.Language);
    }

    [Fact]
    public void Unknown_key_throws()
    {
        Assert.Throws<KeyNotFoundException>(() => EngineText.GetFor(EngineLanguage.Es, "No_existe_esta_clave"));
    }

    [Fact]
    public void Format_inserts_data_in_each_language()
    {
        foreach (EngineLanguage language in AllLanguages)
        {
            using var scope = new LanguageScope(language);
            string text = EngineText.Format("Err_FfmpegNotFound", "ffmpeg.exe", @"C:\app\ffmpeg");

            Assert.Contains("ffmpeg.exe", text);
            Assert.Contains(@"C:\app\ffmpeg", text);
        }
    }

    [Fact]
    public void Decimal_follows_language_and_spanish_keeps_point()
    {
        // Spanish engine messages always wrote the scale with a point, as before the catalogue existed.
        Assert.Equal("1.5", EngineText.DecimalFor(EngineLanguage.Es, 1.5, "0.###"));
        Assert.Equal("1.5", EngineText.DecimalFor(EngineLanguage.En, 1.5, "0.###"));
        Assert.Equal("1,5", EngineText.DecimalFor(EngineLanguage.PtBr, 1.5, "0.###"));
    }

    [Fact]
    public void Format_culture_is_one_read_only_instance_per_language()
    {
        // A culture from GetCultureInfo is cached and read-only; a new CultureInfo per message is neither.
        foreach (EngineLanguage language in AllLanguages)
        {
            CultureInfo first = EngineText.CultureOf(language);
            Assert.True(first.IsReadOnly, language.ToString());
            Assert.Same(first, EngineText.CultureOf(language));
        }
    }

    [Fact]
    public void Spanish_messages_are_unchanged()
    {
        using var media = new TestMedia();
        foreach (Case c in Cases(media))
        {
            Exception ex = Thrown(c.Act);
            Assert.True(c.Spanish == Text(ex), $"{c.Name}: {Text(ex)}");
            Assert.Null((ex as EngineException)?.TechnicalDetail);
        }
    }

    [Fact]
    public void English_messages_are_translated_and_keep_data()
    {
        using var media = new TestMedia();
        using var scope = new LanguageScope(EngineLanguage.En);
        foreach (Case c in Cases(media))
        {
            string text = Text(Thrown(c.Act));
            Assert.NotEqual(c.Spanish, text);
            Assert.DoesNotContain(" el ", text);
            Assert.DoesNotContain(" la ", text);
            Assert.DoesNotContain(" de ", text);
            Assert.DoesNotContain(" no ", text);
            Assert.DoesNotContain(" es ", text);
            Assert.DoesNotContain(" un ", text);
            Assert.DoesNotContain(" una ", text);
            if (c.Data is not null) Assert.Contains(c.Data, text);
        }
    }

    [Fact]
    public void Portuguese_messages_are_translated_and_keep_data()
    {
        using var media = new TestMedia();
        using var scope = new LanguageScope(EngineLanguage.PtBr);
        foreach (Case c in Cases(media))
        {
            string text = Text(Thrown(c.Act));
            Assert.NotEqual(c.Spanish, text);
            Assert.DoesNotContain(" el ", text);
            Assert.DoesNotContain(" los ", text);
            Assert.DoesNotContain(" archivo", text);
            Assert.DoesNotContain(" carpeta", text);
            Assert.DoesNotContain("ñ", text);
            Assert.DoesNotContain("¿", text);
            if (c.Data is not null) Assert.Contains(c.Data, text);
        }
    }

    [Fact]
    public void Native_error_spanish_keeps_core_text()
    {
        EngineException ex = NativeErrors.Create((int)GpuenhStatus.ErrDevice, "fallo del núcleo");

        Assert.Equal("fallo del núcleo", ex.Message);
        Assert.Null(ex.TechnicalDetail);
    }

    [Fact]
    public void Native_error_spanish_without_core_text_names_the_code()
    {
        EngineException ex = NativeErrors.Create((int)GpuenhStatus.ErrDevice, "");

        Assert.Equal("gpuenh devolvió el código de error 3.", ex.Message);
        Assert.Null(ex.TechnicalDetail);
    }

    // One case per native status code (gpuenh.h): 1 INVALID_ARG, 2 NO_NVIDIA_GPU, 3 DEVICE, 4 MISSING_DLL,
    // 5 DRIVER_TOO_OLD, 6 VSR_UNAVAILABLE, 7 OUT_OF_MEMORY, 8 NOT_IMPLEMENTED, 9 FRUC_UNAVAILABLE, 100 INTERNAL.
    [Theory]
    [InlineData((int)GpuenhStatus.ErrInvalidArg)]
    [InlineData((int)GpuenhStatus.ErrNoNvidiaGpu)]
    [InlineData((int)GpuenhStatus.ErrDevice)]
    [InlineData((int)GpuenhStatus.ErrMissingDll)]
    [InlineData((int)GpuenhStatus.ErrDriverTooOld)]
    [InlineData((int)GpuenhStatus.ErrVsrUnavailable)]
    [InlineData((int)GpuenhStatus.ErrOutOfMemory)]
    [InlineData((int)GpuenhStatus.ErrNotImplemented)]
    [InlineData((int)GpuenhStatus.ErrFrucUnavailable)]
    [InlineData((int)GpuenhStatus.ErrHdrUnavailable)]
    [InlineData((int)GpuenhStatus.ErrInternal)]
    public void Native_error_english_is_a_phrase_with_core_text_as_detail(int status)
    {
        using var scope = new LanguageScope(EngineLanguage.En);

        EngineException ex = NativeErrors.Create(status, "core says something");

        Assert.Equal("core says something", ex.TechnicalDetail);
        Assert.DoesNotContain("core says something", ex.Message);
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        Assert.DoesNotContain("gpuenh devolvió", ex.Message);
    }

    [Fact]
    public void Native_error_english_phrases_differ_per_code()
    {
        using var scope = new LanguageScope(EngineLanguage.En);
        var phrases = Enum.GetValues<GpuenhStatus>()
            .Where(s => s != GpuenhStatus.Ok)
            .Select(s => NativeErrors.Create((int)s, "x").Message)
            .ToList();

        Assert.Equal(phrases.Count, phrases.Distinct().Count());
    }

    [Fact]
    public void Ffmpeg_error_detail_is_separate_in_english_and_inline_in_spanish()
    {
        const string stderrLine = "El auxiliar FRUC de prueba no está disponible.";

        using (new LanguageScope(EngineLanguage.En))
        {
            var ex = Assert.Throws<EngineException>(() =>
                FfmpegRunner.Run(FakeWorkerTools.ExePath, ["--probe", "--probe-fail"], CancellationToken.None));

            Assert.DoesNotContain(stderrLine, ex.Message);
            Assert.Contains("GpuEnhancer.FakeWorker.exe", ex.Message);
            Assert.Contains(stderrLine, ex.TechnicalDetail);
        }

        var spanish = Assert.Throws<EngineException>(() =>
            FfmpegRunner.Run(FakeWorkerTools.ExePath, ["--probe", "--probe-fail"], CancellationToken.None));

        Assert.Contains(stderrLine, spanish.Message);
        Assert.Null(spanish.TechnicalDetail);
    }

    [Fact]
    public void Language_is_restored_after_scope()
    {
        using (new LanguageScope(EngineLanguage.PtBr))
        {
            Assert.Equal(EngineLanguage.PtBr, EngineText.Language);
        }

        Assert.Equal(EngineLanguage.Es, EngineText.Language);
        Assert.StartsWith("No se encontró x.exe.", Text(Thrown(() => FfmpegLocator.Find("x.exe", "a"))));
    }

    private static Case[] Cases(TestMedia media)
    {
        string missing = Path.Combine(media.Dir, "no-existe.png");
        string input = Path.Combine(media.Dir, "entrada.png");
        string output = Path.Combine(media.Dir, "salida.png");
        string otherOutput = Path.Combine(media.Dir, "otra.png");
        string text = Path.Combine(media.Dir, "texto.txt");
        string clip = Path.Combine(media.Dir, "clip.mp4");
        File.WriteAllText(input, "no es una imagen real; la validación ocurre antes de decodificar");
        File.WriteAllText(output, "ya existe");
        File.WriteAllText(text, "hola");

        return
        [
            new Case("Image_missing_input",
                () => new ImageProcessor(new FakeCore()).Process(new ImageJob(missing, otherOutput, new ScaleRequest.Factor(2), 1)),
                $"No existe la imagen de entrada: {missing}", missing),
            new Case("Image_same_file",
                () => new ImageProcessor(new FakeCore()).Process(new ImageJob(input, input, new ScaleRequest.Factor(2), 1)),
                "La salida no puede ser el mismo archivo que la entrada.", null),
            new Case("Image_output_exists",
                () => new ImageProcessor(new FakeCore()).Process(new ImageJob(input, output, new ScaleRequest.Factor(2), 1)),
                $"Ya existe el archivo de salida: {output}. Use la opción de sobrescribir para reemplazarlo.", output),
            new Case("Image_bad_quality",
                () => new ImageProcessor(new FakeCore()).Process(new ImageJob(input, otherOutput, new ScaleRequest.Factor(2), 9)),
                "La calidad debe estar entre 1 y 4.", "4"),
            new Case("Not_media",
                () => MediaProbe.Inspect(text),
                $"El archivo no es una imagen ni un video admitido: {text}", text),
            new Case("Already_at_target_fps",
                () => FrameSchedule.Create(120, 1, 60),
                "El video ya tiene 120/1 fps, igual o superior a 60 fps; no hay fotogramas que interpolar.", "120/1"),
            new Case("Nothing_to_do",
                () => new FfmpegPipePipeline(new FakeCore()).Run(new VideoJob(text, clip, null, 1)),
                "No hay nada que hacer: indique una escala de superescalado o unos fotogramas por segundo de destino.", null),
            new Case("Ffmpeg_not_found",
                () => FfmpegLocator.Find("no-existe-xyz.exe", media.Dir),
                $"No se encontró no-existe-xyz.exe. Colóquelo en la carpeta 'ffmpeg' junto a la aplicación ({Path.Combine(media.Dir, "ffmpeg")}) o instale ffmpeg y añádalo al PATH.",
                "no-existe-xyz.exe"),
            new Case("Incomplete_frame",
                () => FfmpegRunner.ReadExactly(new MemoryStream(new byte[2]), new byte[4]),
                "ffmpeg devolvió 2 bytes; se esperaban 4.", "2"),
            new Case("Scale_below_original",
                () => SizeCalculator.Compute(100, 100, new ScaleRequest.Factor(0.5), 4f, 16384, requireEven: false),
                "La escala pedida es menor que la imagen original; no se admite reducir.", null),
            new Case("Scale_above_core_max",
                () => SizeCalculator.Compute(100, 100, new ScaleRequest.Factor(10), 4f, 16384, requireEven: false),
                "La escala pedida (10x) supera el máximo de 4x.", "10"),
            new Case("Size_above_max_dimension",
                () => SizeCalculator.Compute(10000, 10000, new ScaleRequest.Factor(2), 4f, 16384, requireEven: false),
                "El tamaño resultante (20000x20000) supera el máximo de 16384 píxeles por lado.", "20000x20000"),
            new Case("Exact_size_not_positive",
                () => SizeCalculator.Compute(100, 100, new ScaleRequest.Exact(0, 5), 4f, 16384, requireEven: false),
                "El tamaño pedido debe tener ancho y alto positivos.", null),
            new Case("Factor_not_positive",
                () => SizeCalculator.Compute(100, 100, new ScaleRequest.Factor(-1), 4f, 16384, requireEven: false),
                "El factor de escala debe ser un número positivo.", null),
            new Case("Target_fps_not_allowed",
                () => FrameSchedule.Create(30000, 1001, 90),
                "Los fotogramas por segundo de destino deben ser 60 o 120; se pidió 90.", "90"),
            new Case("Source_fps_invalid",
                () => FrameSchedule.Create(0, 1, 60),
                "La velocidad de fotogramas del video no es válida.", null),
            new Case("Output_name_nothing_to_do",
                () => OutputNaming.ForVideo(clip, 1, 1, null, null, null),
                "Nada que hacer: indique una escala o unos fotogramas por segundo.", null),
            new Case("Preview_duration_zero",
                () => PreviewPlanner.Plan(TimeSpan.Zero, TimeSpan.Zero, 30),
                "La duración debe ser mayor que cero.", null),
        ];
    }

    // Message without the " (Parameter 'name')" suffix that .NET adds to argument exceptions.
    private static string Text(Exception ex)
    {
        string message = ex.Message;
        if (ex is ArgumentException { ParamName: { } name })
            message = message.Replace($" (Parameter '{name}')", "");
        return message;
    }

    private static Exception Thrown(Action act)
    {
        try
        {
            act();
        }
        catch (Exception ex)
        {
            return ex;
        }
        throw new InvalidOperationException("La acción no lanzó ninguna excepción.");
    }

    private static string[] Placeholders(string text) =>
        Regex.Matches(text, @"\{\d+\}").Select(m => m.Value).Distinct().Order().ToArray();
}
