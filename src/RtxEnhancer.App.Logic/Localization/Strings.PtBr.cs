namespace RtxEnhancer.App.Logic;

/// <summary>Brazilian Portuguese texts. Same keys and same placeholders as the Spanish table.</summary>
internal static partial class Strings
{
    internal static readonly IReadOnlyDictionary<string, string> PtBrValues = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Header
        ["Header_AppName"] = "RTX Enhancer",
        ["Header_Starting"] = "Detectando a GPU…",

        // Queue
        ["Queue_Add"] = "Adicionar arquivos…",
        ["Queue_Remove"] = "Remover",
        ["Queue_Separator"] = " · ",
        ["Queue_RemoveFinished"] = "Remover concluídos",
        ["Queue_RemoveFinishedTip"] = "Remove da lista os arquivos concluídos, com erro, cancelados ou não suportados",
        ["Queue_EmptyHint"] = "Arraste imagens ou vídeos para cá ou clique em Adicionar arquivos.",
        ["Queue_AddDialogTitle"] = "Adicionar imagens ou vídeos",
        ["Queue_MediaFileFilter"] = "Imagens e vídeos|*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.wmv;*.flv|Todos os arquivos|*.*",
        ["Queue_AdjustedNotice"] = "Configurações ajustadas",

        // States
        ["State_Processing"] = "Processando…",
        ["State_ProcessingPercent"] = "Processando {0}%",
        ["State_Queued"] = "Na fila",
        ["State_Done"] = "Concluído",
        ["State_Failed"] = "Erro",
        ["State_Cancelled"] = "Cancelado",
        ["State_Unsupported"] = "Não suportado",

        // Preview
        ["Preview_Generate"] = "Gerar pré-visualização",
        ["Preview_Limit"] = "Pré-visualização: {0:0.0} s (máx. {1}% do vídeo)",
        ["Preview_Original"] = "Original",
        ["Preview_Improved"] = "Melhorado",
        ["Preview_ZoomFit"] = "Ajustar",
        ["Preview_Zoom100"] = "100%",
        ["Preview_Zoom200"] = "200%",
        ["Preview_UnknownClock"] = "--:--",

        // Settings
        ["Settings_Title"] = "Configurações",
        ["Settings_NoSelectionHint"] = "Selecione um arquivo da fila para ver as configurações.",
        ["Settings_Scale"] = "Escala",
        ["Settings_WidthTip"] = "Largura",
        ["Settings_HeightTip"] = "Altura",
        ["Settings_Times"] = "×",
        ["Settings_Preset1080p"] = "1080p",
        ["Settings_Preset1440p"] = "1440p",
        ["Settings_Preset4K"] = "4K",
        ["Settings_Quality"] = "Qualidade",
        ["Settings_Fps"] = "Quadros por segundo",
        ["Settings_Codec"] = "Codec",
        ["Settings_OutputFormat"] = "Formato de saída",
        ["Settings_Compression"] = "Compressão",
        ["Settings_OutputName"] = "Nome de saída",
        ["Settings_OutputNameTip"] = "Nome do arquivo dentro da pasta do lote",
        ["Settings_ResetNameIcon"] = "↺",
        ["Settings_ResetNameTip"] = "Voltar ao nome sugerido",
        ["Settings_Requeue"] = "Colocar na fila de novo",
        ["Settings_ApplyToAll"] = "Aplicar a todos",
        ["Settings_ApplyToAllVideos"] = "Aplicar a todos os vídeos",
        ["Settings_ApplyToAllImages"] = "Aplicar a todas as imagens",
        ["Settings_OutputSize"] = "Saída: {0}×{1}",

        // Footer
        ["Footer_Process"] = "Processar fila",
        ["Footer_Cancel"] = "Cancelar",
        ["Footer_BatchFolder"] = "Pasta do lote",
        ["Footer_BrowseLabel"] = "…",
        ["Footer_BrowseTip"] = "Escolher a pasta do lote",
        ["Footer_BatchFolderDialogTitle"] = "Escolha a pasta do lote",
        ["Footer_OpenFolder"] = "Abrir pasta",
        ["Footer_OpenWhenDone"] = "Abrir a pasta ao concluir",

        // Messages
        ["Msg_NotReady"] = "O aplicativo não pode processar: {0}",
        ["Msg_VsrUnavailable"] = "VSR não está disponível neste computador.",
        ["Msg_FrucUnavailable"] = "FRUC não está disponível neste computador.",
        ["Msg_Analyzing"] = "Analisando o arquivo…",
        ["Msg_NotSupported"] = "O arquivo não é uma imagem nem um vídeo suportado.",
        ["Msg_QueueEmpty"] = "Adicione imagens ou vídeos à fila.",
        ["Msg_QueueNoneQueued"] = "Não há arquivos na fila.",
        ["Msg_Busy"] = "Já há um processo em andamento.",
        ["Msg_PreviewBlockedByRun"] = "Não há pré-visualizações enquanto a fila é processada.",
        ["Msg_OutputNameEmpty"] = "Informe o nome do arquivo de saída.",
        ["Msg_OutputNameInvalid"] = "O nome não pode conter \\ / : * ? \" < > |",
        ["Msg_ExactInvalid"] = "Largura e altura devem ser números inteiros maiores que zero.",
        ["Msg_NoUpscaleNeedsFps"] = "Sem escalar, é preciso adicionar quadros (60 ou 120 fps).",
        ["Msg_H264TooBig"] = "H.264 suporta até 4096 pixels por lado.",
        ["Msg_AlphaWarning"] = "A transparência se perde: o fundo fica branco em JPG.",
        ["Msg_FluidityWarning"] = "Aviso de fluidez: mais de 10% dos quadros interpolados foram repetidos.",
        ["Msg_RowNotValid"] = "{0}: {1}",
        ["Msg_RunFinished"] = "Lote concluído: {0} prontos, {1} com erro",
        ["Msg_RunFinishedCancelled"] = "Lote concluído: {0} prontos, {1} com erro, {2} cancelados",
        ["Msg_BatchProgress"] = "Arquivo {0} de {1} · restam {2}",

        // Errors
        ["Err_Unknown"] = "Erro desconhecido.",

        // Options and labels
        ["Option_Exact"] = "Exato",
        ["Option_NoScale"] = "Sem escala",
        ["Option_Factor"] = "{0:0.#}x",
        ["Option_OriginalFps"] = "Original",
        ["Option_SameFormat"] = "Igual",
        ["Option_Hevc"] = "HEVC",
        ["Option_H264"] = "H.264",
        ["Option_VariableFps"] = "(variável)",
        ["Option_WithAlpha"] = "com transparência",
        ["Option_NoAudio"] = "sem áudio",
        ["Option_NoVsr"] = "sem VSR",
        ["Option_NoFruc"] = "sem FRUC",
        ["Option_QualityLow"] = "Baixa",
        ["Option_QualityMedium"] = "Média",
        ["Option_QualityHigh"] = "Alta",
        ["Option_QualityMax"] = "Máxima",
    };
}
