using System.Globalization;

namespace RtxEnhancer.App.ViewModels;

// Every text shown to the user, in Spanish, in one place. Numbers use es-ES explicitly.
// Folder names of the batch ("Img", "Video") are NOT here: they are constants of the output planner.
public static class UiText
{
    public static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

    public const string Starting = "Detectando la GPU…";
    public const string VsrUnavailable = "VSR no está disponible en este equipo.";
    public const string FrucUnavailable = "FRUC no está disponible en este equipo.";
    public const string NotReadyPrefix = "La aplicación no puede procesar: ";
    public const string Analyzing = "Analizando el archivo…";
    public const string NotSupported = "El archivo no es una imagen ni un video admitido.";
    public const string QueueEmpty = "Añade imágenes o videos a la cola.";
    public const string QueueNoneQueued = "No hay archivos en cola.";
    public const string Busy = "Hay un proceso en curso.";
    public const string PreviewBlockedByRun = "Mientras se procesa la cola no hay vistas previas.";
    public const string OutputNameEmpty = "Indica el nombre del archivo de salida.";
    public const string OutputNameInvalid = "El nombre no puede contener \\ / : * ? \" < > |";
    public const string ExactInvalid = "Ancho y alto deben ser números enteros mayores que cero.";
    public const string NoUpscaleNeedsFps = "Sin escalar requiere añadir fotogramas (60 o 120 fps).";
    public const string H264TooBig = "H.264 admite hasta 4096 píxeles por lado.";
    public const string AlphaWarning = "La transparencia se pierde: el fondo pasa a blanco en JPG.";
    public const string Processing = "Procesando…";
    public const string StateQueued = "En cola";
    public const string StateDone = "Listo";
    public const string StateFailed = "Error";
    public const string StateCancelled = "Cancelado";
    public const string StateUnsupported = "No admitido";
    public const string UnknownError = "Error desconocido.";
    public const string FluidityWarning = "Aviso de fluidez: más del 10 % de los fotogramas interpolados se repitieron.";
    public const string Remaining = "quedan ";
    public const string UnknownClock = "--:--";
    public const string AdjustedNotice = "Ajustes adaptados";
    public const string ApplyToAllVideos = "Aplicar a todos los videos";
    public const string ApplyToAllImages = "Aplicar a todas las imágenes";
    public const string ApplyToAllGeneric = "Aplicar a todos";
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
    public const string EmptyQueueHint = "Arrastra imágenes o videos aquí, o pulsa Añadir.";
    public const string NoSelectionHint = "Selecciona un archivo de la cola para ver sus ajustes.";
    public const string AddDialogTitle = "Añadir imágenes o videos";
    public const string BatchFolderDialogTitle = "Elige la carpeta del lote";
    public const string MediaFileFilter = "Imágenes y videos|*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.wmv;*.flv|Todos los archivos|*.*";

    public static readonly string[] QualityLabels = ["Baja", "Media", "Alta", "Máxima"];

    public static string FactorLabel(double factor) => factor.ToString("0.#", Spanish) + "x";

    public static string OutputSize(int width, int height) => $"Salida: {width}×{height}";

    public static string PreviewLimit(double seconds, int percent) =>
        $"Vista previa: {seconds.ToString("0.0", Spanish)} s (máx. {percent} % del video)";

    public static string NotReady(string error) => NotReadyPrefix + error;

    public static string ProcessingPercent(int percent) => $"Procesando {percent} %";

    public static string RowNotValid(string name, string reason) => $"{name}: {reason}";

    public static string RunFinished(int ready, int failed, int cancelled) =>
        $"Lote terminado: {ready} listos, {failed} con error" + (cancelled > 0 ? $", {cancelled} cancelados" : string.Empty);

    public static string BatchProgress(int index, int count, string remaining) =>
        $"Archivo {index} de {count} · {Remaining}{remaining}";
}
