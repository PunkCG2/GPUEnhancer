namespace RtxEnhancer.App.Logic;

/// <summary>Spanish texts: exactly the text the window showed before localization.</summary>
internal static partial class Strings
{
    internal static readonly IReadOnlyDictionary<string, string> EsValues = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Header
        ["Header_AppName"] = "RTX Enhancer",
        ["Header_Starting"] = "Detectando la GPU…",

        // Queue
        ["Queue_Add"] = "Añadir…",
        ["Queue_Remove"] = "Quitar",
        ["Queue_Separator"] = " · ",
        ["Queue_RemoveFinished"] = "Quitar terminados",
        ["Queue_RemoveFinishedTip"] = "Quita de la lista los archivos listos, con error, cancelados o no admitidos",
        ["Queue_EmptyHint"] = "Arrastra imágenes o videos aquí, o pulsa Añadir.",
        ["Queue_AddDialogTitle"] = "Añadir imágenes o videos",
        ["Queue_MediaFileFilter"] = "Imágenes y videos|*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.wmv;*.flv|Todos los archivos|*.*",
        ["Queue_AdjustedNotice"] = "Ajustes adaptados",

        // States
        ["State_Processing"] = "Procesando…",
        ["State_ProcessingPercent"] = "Procesando {0} %",
        ["State_Queued"] = "En cola",
        ["State_Done"] = "Listo",
        ["State_Failed"] = "Error",
        ["State_Cancelled"] = "Cancelado",
        ["State_Unsupported"] = "No admitido",

        // Preview
        ["Preview_Generate"] = "Generar vista previa",
        ["Preview_Limit"] = "Vista previa: {0:0.0} s (máx. {1} % del video)",
        ["Preview_Original"] = "Original",
        ["Preview_Improved"] = "Mejorado",
        ["Preview_ZoomFit"] = "Ajustar",
        ["Preview_Zoom100"] = "100 %",
        ["Preview_Zoom200"] = "200 %",
        ["Preview_UnknownClock"] = "--:--",

        // Settings
        ["Settings_Title"] = "Ajustes",
        ["Settings_NoSelectionHint"] = "Selecciona un archivo de la cola para ver sus ajustes.",
        ["Settings_Scale"] = "Escala",
        ["Settings_WidthTip"] = "Ancho",
        ["Settings_HeightTip"] = "Alto",
        ["Settings_Times"] = "×",
        ["Settings_Preset1080p"] = "1080p",
        ["Settings_Preset1440p"] = "1440p",
        ["Settings_Preset4K"] = "4K",
        ["Settings_Quality"] = "Calidad",
        ["Settings_Fps"] = "Fotogramas por segundo",
        ["Settings_Codec"] = "Códec",
        ["Settings_OutputFormat"] = "Formato de salida",
        ["Settings_Compression"] = "Compresión",
        ["Settings_OutputName"] = "Nombre de salida",
        ["Settings_OutputNameTip"] = "Nombre del archivo dentro de la carpeta del lote",
        ["Settings_ResetNameIcon"] = "↺",
        ["Settings_ResetNameTip"] = "Volver al nombre sugerido",
        ["Settings_Requeue"] = "Volver a poner en cola",
        ["Settings_ApplyToAll"] = "Aplicar a todos",
        ["Settings_ApplyToAllVideos"] = "Aplicar a todos los videos",
        ["Settings_ApplyToAllImages"] = "Aplicar a todas las imágenes",
        ["Settings_OutputSize"] = "Salida: {0}×{1}",

        // Footer
        ["Footer_Process"] = "Procesar cola",
        ["Footer_Cancel"] = "Cancelar",
        ["Footer_BatchFolder"] = "Carpeta del lote",
        ["Footer_BrowseLabel"] = "…",
        ["Footer_BrowseTip"] = "Elegir la carpeta del lote",
        ["Footer_BatchFolderDialogTitle"] = "Elige la carpeta del lote",
        ["Footer_OpenFolder"] = "Abrir carpeta",
        ["Footer_OpenWhenDone"] = "Abrir la carpeta al terminar",

        // Messages
        ["Msg_NotReady"] = "La aplicación no puede procesar: {0}",
        ["Msg_VsrUnavailable"] = "VSR no está disponible en este equipo.",
        ["Msg_FrucUnavailable"] = "FRUC no está disponible en este equipo.",
        ["Msg_Analyzing"] = "Analizando el archivo…",
        ["Msg_NotSupported"] = "El archivo no es una imagen ni un video admitido.",
        ["Msg_QueueEmpty"] = "Añade imágenes o videos a la cola.",
        ["Msg_QueueNoneQueued"] = "No hay archivos en cola.",
        ["Msg_Busy"] = "Hay un proceso en curso.",
        ["Msg_PreviewBlockedByRun"] = "Mientras se procesa la cola no hay vistas previas.",
        ["Msg_OutputNameEmpty"] = "Indica el nombre del archivo de salida.",
        ["Msg_OutputNameInvalid"] = "El nombre no puede contener \\ / : * ? \" < > |",
        ["Msg_ExactInvalid"] = "Ancho y alto deben ser números enteros mayores que cero.",
        ["Msg_NoUpscaleNeedsFps"] = "Sin escalar requiere añadir fotogramas (60 o 120 fps).",
        ["Msg_H264TooBig"] = "H.264 admite hasta 4096 píxeles por lado.",
        ["Msg_AlphaWarning"] = "La transparencia se pierde: el fondo pasa a blanco en JPG.",
        ["Msg_FluidityWarning"] = "Aviso de fluidez: más del 10 % de los fotogramas interpolados se repitieron.",
        ["Msg_RowNotValid"] = "{0}: {1}",
        ["Msg_RunFinished"] = "Lote terminado: {0} listos, {1} con error",
        ["Msg_RunFinishedCancelled"] = "Lote terminado: {0} listos, {1} con error, {2} cancelados",
        ["Msg_BatchProgress"] = "Archivo {0} de {1} · quedan {2}",

        // Errors
        ["Err_Unknown"] = "Error desconocido.",

        // Options and labels
        ["Option_Exact"] = "Exacto",
        ["Option_NoScale"] = "Sin escalar",
        ["Option_Factor"] = "{0:0.#}x",
        ["Option_OriginalFps"] = "Original",
        ["Option_SameFormat"] = "Igual",
        ["Option_Hevc"] = "HEVC",
        ["Option_H264"] = "H.264",
        ["Option_VariableFps"] = "(variable)",
        ["Option_WithAlpha"] = "con transparencia",
        ["Option_NoAudio"] = "sin audio",
        ["Option_NoVsr"] = "sin VSR",
        ["Option_NoFruc"] = "sin FRUC",
        ["Option_QualityLow"] = "Baja",
        ["Option_QualityMedium"] = "Media",
        ["Option_QualityHigh"] = "Alta",
        ["Option_QualityMax"] = "Máxima",
    };
}
