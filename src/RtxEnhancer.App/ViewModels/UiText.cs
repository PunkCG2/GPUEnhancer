using System.Globalization;

namespace RtxEnhancer.App.ViewModels;

// Every text shown to the user, in Spanish, in one place. Numbers use es-ES explicitly.
public static class UiText
{
    public static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

    public const string Starting = "Detectando la GPU…";
    public const string VsrUnavailable = "VSR no está disponible en este equipo.";
    public const string FrucUnavailable = "FRUC no está disponible en este equipo.";
    public const string NotReadyPrefix = "La aplicación no puede procesar: ";
    public const string NoMedia = "Abre una imagen o un video.";
    public const string Busy = "Hay un proceso en curso.";
    public const string OpenWhileBusy = "Hay un proceso en curso; espera a que termine o cancélalo.";
    public const string OutputEmpty = "Indica la ruta de salida.";
    public const string SameAsInput = "La salida no puede ser el archivo de entrada.";
    public const string OverwriteNeeded = "El archivo ya existe; confirma para reemplazarlo.";
    public const string ExactInvalid = "Ancho y alto deben ser números enteros mayores que cero.";
    public const string NoUpscaleNeedsFps = "Sin escalar requiere añadir fotogramas (60 o 120 fps).";
    public const string H264TooBig = "H.264 admite hasta 4096 píxeles por lado.";
    public const string AlphaWarning = "La transparencia se pierde: el fondo pasa a blanco en JPG.";
    public const string Processing = "Procesando…";
    public const string Cancelled = "Proceso cancelado";
    public const string ReadyPrefix = "Listo: ";
    public const string FluidityWarning = "Aviso de fluidez: más del 10 % de los fotogramas interpolados se repitieron.";
    public const string Remaining = "quedan ";
    public const string UnknownClock = "--:--";
    public const string ExactLabel = "Exacto";
    public const string NoScaleLabel = "Sin escalar";
    public const string OriginalFpsLabel = "Original";
    public const string SameFormatLabel = "Igual";
    public const string HevcLabel = "HEVC";
    public const string H264Label = "H.264";
    public const string VariableFps = "(variable)";
    public const string WithAlpha = "con transparencia";
    public const string NoAudio = "sin audio";
    public const string NoVsrShort = "sin VSR";
    public const string NoFrucShort = "sin FRUC";

    public static readonly string[] QualityLabels = ["Baja", "Media", "Alta", "Máxima"];

    public static string FactorLabel(double factor) => factor.ToString("0.#", Spanish) + "x";

    public static string OutputSize(int width, int height) => $"Salida: {width}×{height}";

    public static string PreviewLimit(double seconds, int percent) =>
        $"Vista previa: {seconds.ToString("0.0", Spanish)} s (máx. {percent} % del video)";

    public static string NotReady(string error) => NotReadyPrefix + error;

    public static string Ready(string outputPath, IEnumerable<string> notices)
    {
        var parts = new List<string> { ReadyPrefix + outputPath };
        parts.AddRange(notices);
        return string.Join(" · ", parts);
    }
}
