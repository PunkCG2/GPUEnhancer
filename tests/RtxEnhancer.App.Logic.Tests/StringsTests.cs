using System.Text.RegularExpressions;
using Xunit;

namespace RtxEnhancer.App.Logic.Tests;

public sealed class StringsTests
{
    private static readonly string[] AllowedPrefixes =
        ["Header", "Queue", "State", "Preview", "Settings", "Footer", "Msg", "Err", "Option", "Tab", "Edit", "About"];

    private static readonly Regex KeyName = new(@"^[A-Z][A-Za-z]+_[A-Za-z0-9_]+$");
    private static readonly Regex Placeholder = new(@"\{(\d+)(?::[^{}]*)?\}");

    private static readonly string[] UntranslatedTerms =
        ["RTX Enhancer", "VSR", "FRUC", "HEVC", "H.264", "PNG", "JPG", "WebP", "GPU", "fps", "1080p", "1440p", "4K"];

    private static string[] SortedKeys(IReadOnlyDictionary<string, string> table) =>
        table.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();

    private static int[] Indices(string text) =>
        Placeholder.Matches(text).Select(m => int.Parse(m.Groups[1].Value)).Distinct().OrderBy(i => i).ToArray();

    [Fact]
    public void Same_keys_everywhere()
    {
        string[] es = SortedKeys(Strings.EsValues);

        Assert.Equal(es, SortedKeys(Strings.EnValues));
        Assert.Equal(es, SortedKeys(Strings.PtBrValues));
    }

    [Fact]
    public void Keys_are_public_key_set()
    {
        Assert.Equal(SortedKeys(Strings.EsValues), Localizer.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void No_empty_values()
    {
        foreach (IReadOnlyDictionary<string, string> table in new[] { Strings.EsValues, Strings.EnValues, Strings.PtBrValues })
        {
            foreach (KeyValuePair<string, string> pair in table)
            {
                Assert.False(string.IsNullOrWhiteSpace(pair.Value), $"Empty value for {pair.Key}");
            }
        }
    }

    [Fact]
    public void Key_naming_follows_zone_prefix_convention()
    {
        foreach (string key in Strings.EsValues.Keys)
        {
            Assert.Matches(KeyName, key);
            Assert.Contains(key.Split('_')[0], AllowedPrefixes);
        }
    }

    [Fact]
    public void Same_placeholders_in_every_language()
    {
        foreach (string key in Strings.EsValues.Keys)
        {
            int[] es = Indices(Strings.EsValues[key]);

            Assert.Equal(es, Indices(Strings.EnValues[key]));
            Assert.Equal(es, Indices(Strings.PtBrValues[key]));
        }
    }

    [Fact]
    public void Untranslated_terms_stay_in_every_language()
    {
        foreach (string key in Strings.EsValues.Keys)
        {
            foreach (string term in UntranslatedTerms.Where(t => Strings.EsValues[key].Contains(t, StringComparison.Ordinal)))
            {
                Assert.Contains(term, Strings.EnValues[key], StringComparison.Ordinal);
                Assert.Contains(term, Strings.PtBrValues[key], StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void No_spanish_in_english()
    {
        string[] spanishMarks = [" el ", " la ", " los ", " las ", " del ", "archivo", "carpeta", "ñ", "¿"];

        foreach (KeyValuePair<string, string> pair in Strings.EnValues)
        {
            foreach (string mark in spanishMarks)
            {
                Assert.False(pair.Value.Contains(mark, StringComparison.Ordinal), $"{pair.Key} looks Spanish: {pair.Value}");
            }
        }
    }

    [Fact]
    public void No_spanish_in_portuguese()
    {
        string[] spanishMarks = [" el ", " los ", " archivo", " carpeta", "ñ", "¿"];

        foreach (KeyValuePair<string, string> pair in Strings.PtBrValues)
        {
            foreach (string mark in spanishMarks)
            {
                Assert.False(pair.Value.Contains(mark, StringComparison.Ordinal), $"{pair.Key} looks Spanish: {pair.Value}");
            }
        }
    }

    // Spanish values copied from src/RtxEnhancer.App/ViewModels/UiText.cs as it is today.
    [Fact]
    public void Spanish_matches_uitext()
    {
        var es = new Localizer(AppLanguage.Es);
        (string Key, object?[] Args, string Text)[] expected =
        [
            ("Header_Starting", [], "Detectando la GPU…"),
            ("Msg_VsrUnavailable", [], "VSR no está disponible en este equipo."),
            ("Msg_FrucUnavailable", [], "FRUC no está disponible en este equipo."),
            ("Msg_HdrUnavailable", [], "La conversión a HDR no está disponible: falta nvngx_truehdr.dll o esta GPU no la admite."),
            ("Msg_HdrDriver", [571, "16"], "La conversión a HDR necesita el controlador NVIDIA 571.16 o superior."),
            ("Msg_NotReady", ["X"], "La aplicación no puede procesar: X"),
            ("Msg_Analyzing", [], "Analizando el archivo…"),
            ("Msg_NotSupported", [], "El archivo no es una imagen ni un video admitido."),
            ("Msg_QueueEmpty", [], "Añade imágenes o videos a la cola."),
            ("Msg_QueueNoneQueued", [], "No hay archivos en cola."),
            ("Msg_Busy", [], "Hay un proceso en curso."),
            ("Msg_PreviewBlockedByRun", [], "Mientras se procesa la cola no hay vistas previas."),
            ("Msg_OutputNameEmpty", [], "Indica el nombre del archivo de salida."),
            ("Msg_OutputNameInvalid", [], "El nombre no puede contener \\ / : * ? \" < > |"),
            ("Msg_ExactInvalid", [], "Ancho y alto deben ser números enteros mayores que cero."),
            ("Msg_NoUpscaleNeedsFps", [], "Sin limpiar la imagen hay que añadir fotogramas (60 o 120 fps)."),
            ("Msg_H264TooBig", [], "H.264 admite hasta 4096 píxeles por lado."),
            ("Msg_AlphaWarning", [], "La transparencia se pierde: el fondo pasa a blanco en JPG."),
            ("Msg_FluidityWarning", [], "Aviso de fluidez: más del 10 % de los fotogramas interpolados se repitieron."),
            ("Msg_RowNotValid", ["a.png", "bad"], "a.png: bad"),
            ("Msg_RunFinished", [2, 1], "Lote terminado: 2 listos, 1 con error"),
            ("Msg_RunFinishedCancelled", [2, 1, 3], "Lote terminado: 2 listos, 1 con error, 3 cancelados"),
            ("Msg_BatchProgress", [1, 4, "03:10"], "Archivo 1 de 4 · quedan 03:10"),
            ("State_Processing", [], "Procesando…"),
            ("State_ProcessingPercent", [42], "Procesando 42 %"),
            ("State_Queued", [], "En cola"),
            ("State_Done", [], "Listo"),
            ("State_Failed", [], "Error"),
            ("State_Cancelled", [], "Cancelado"),
            ("State_Unsupported", [], "No admitido"),
            ("Err_Unknown", [], "Error desconocido."),
            ("Preview_UnknownClock", [], "--:--"),
            ("Preview_Limit", [2.5, 10], "Vista previa: 2,5 s (máx. 10 % del video)"),
            ("Settings_OutputSize", [1920, 1080], "Salida: 1920×1080"),
            ("Option_Factor", [1.5], "1,5x"),
            ("Queue_AdjustedNotice", [], "Ajustes adaptados"),
            ("Settings_ApplyToAllVideos", [], "Aplicar a todos los videos"),
            ("Settings_ApplyToAllImages", [], "Aplicar a todas las imágenes"),
            ("Settings_ApplyToAll", [], "Aplicar a todos"),
            ("Option_Exact", [], "Exacto"),
            ("Option_NoScale", [], "Sin limpiar"),
            ("Option_OriginalFps", [], "Original"),
            ("Option_SameFormat", [], "Igual"),
            ("Option_Hevc", [], "HEVC"),
            ("Option_H264", [], "H.264"),
            ("Option_VariableFps", [], "(variable)"),
            ("Option_Interlaced", [], "entrelazado"),
            ("Option_WithAlpha", [], "con transparencia"),
            ("Option_NoAudio", [], "sin audio"),
            ("Option_NoVsr", [], "sin VSR"),
            ("Option_NoFruc", [], "sin FRUC"),
            ("Option_QualityLow", [], "Baja"),
            ("Option_QualityMedium", [], "Media"),
            ("Option_QualityHigh", [], "Alta"),
            ("Option_QualityMax", [], "Máxima"),
            ("Queue_EmptyHint", [], "Arrastra imágenes o videos aquí, o pulsa Añadir."),
            ("Settings_NoSelectionHint", [], "Selecciona un archivo de la cola para ver sus ajustes."),
            ("Queue_AddDialogTitle", [], "Añadir imágenes o videos"),
            ("Footer_BatchFolderDialogTitle", [], "Elige la carpeta del lote"),
            ("Queue_MediaFileFilter", [], "Imágenes y videos|*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.wmv;*.flv|Todos los archivos|*.*"),
        ];

        Assert.True(expected.Length >= 40);
        foreach (var (key, args, text) in expected)
        {
            Assert.Equal(text, es.Format(key, args));
        }
    }

    // The mixed method's name and tip: the tip is the text of the method list tooltip, so its Spanish is fixed here.
    [Fact]
    public void Spanish_matches_the_mixed_method_texts()
    {
        var es = new Localizer(AppLanguage.Es);

        Assert.Equal("Mixto", es["Option_MethodMixed"]);
        Assert.Equal("Mixto: mezcla el resultado de RTX VSR con el del generativo. Más intensidad limpia y alisa más; "
                     + "menos intensidad conserva más la imagen original y su ruido. Entrada de hasta 2048 píxeles por lado.",
            es["Option_MethodMixedTip"]);
    }

    // Spanish texts written directly in the XAML of src/RtxEnhancer.App (MainWindow, Controls, App).
    [Fact]
    public void Spanish_matches_xaml_literals()
    {
        var es = new Localizer(AppLanguage.Es);
        (string Key, string Text)[] expected =
        [
            ("Header_AppName", "RTX Enhancer"),
            ("Queue_Add", "Añadir…"),
            ("Queue_Remove", "Quitar"),
            ("Queue_Separator", " · "),
            ("Queue_RemoveFinished", "Quitar terminados"),
            ("Queue_RemoveFinishedTip", "Quita de la lista los archivos listos, con error, cancelados o no admitidos"),
            ("Preview_Generate", "Generar vista previa"),
            ("Preview_Original", "Original"),
            ("Preview_Improved", "Mejorado"),
            ("Preview_ZoomFit", "Ajustar"),
            ("Preview_Zoom100", "100 %"),
            ("Preview_Zoom200", "200 %"),
            ("Settings_Title", "Ajustes"),
            ("Settings_Scale", "Escala"),
            ("Settings_CleanImage", "Limpiar imagen"),
            ("Settings_WidthTip", "Ancho"),
            ("Settings_HeightTip", "Alto"),
            ("Settings_Times", "×"),
            ("Settings_Preset1080p", "1080p"),
            ("Settings_Preset1440p", "1440p"),
            ("Settings_Preset4K", "4K"),
            ("Settings_Quality", "Calidad"),
            ("Settings_Fps", "Fotogramas por segundo"),
            ("Settings_Codec", "Códec"),
            ("Settings_OutputFormat", "Formato de salida"),
            ("Settings_ExportQuality", "Calidad de exportación"),
            ("Settings_Lossless", "Sin pérdida"),
            ("Settings_Audio", "Audio"),
            ("Settings_AudioBitrate", "Tasa de audio"),
            ("Settings_Intensity", "Intensidad"),
            ("Settings_Hdr", "HDR"),
            ("Settings_HdrPreviewNote", "La vista previa no muestra HDR."),
            ("Settings_HdrContrast", "Contraste"),
            ("Settings_HdrSaturation", "Saturación"),
            ("Settings_HdrMiddleGray", "Gris medio"),
            ("Settings_HdrMaxNits", "Brillo máximo (nits)"),
            ("Settings_HdrMaxNitsTip", "El brillo máximo de la pantalla donde se va a ver, en nits."),
            ("Msg_HdrNeedsTenBit", "HDR necesita 10 bits: H.264 no los admite. Use HEVC o AV1."),
            ("Msg_HdrNoPreview", "La conversión a HDR no se ve en la vista previa."),
            ("Option_Hdr", "HDR"),
            ("Option_Av1", "AV1"),
            ("Option_AudioOriginal", "Original"),
            ("Option_AudioAac", "AAC"),
            ("Option_AudioNone", "Sin audio"),
            ("Option_Kbps", "{0} kbps"),
            ("Settings_OutputName", "Nombre de salida"),
            ("Settings_OutputNameTip", "Nombre del archivo dentro de la carpeta del lote"),
            ("Settings_ResetNameIcon", "↺"),
            ("Settings_ResetNameTip", "Volver al nombre sugerido"),
            ("Settings_Requeue", "Volver a poner en cola"),
            ("Footer_Process", "Procesar cola"),
            ("Footer_Cancel", "Cancelar"),
            ("Footer_BatchFolder", "Carpeta del lote"),
            ("Footer_BrowseLabel", "…"),
            ("Footer_BrowseTip", "Elegir la carpeta del lote"),
            ("Footer_OpenFolder", "Abrir carpeta"),
            ("Footer_OpenWhenDone", "Abrir la carpeta al terminar"),
        ];

        foreach (var (key, text) in expected)
        {
            Assert.Equal(text, es[key]);
        }
    }
}
