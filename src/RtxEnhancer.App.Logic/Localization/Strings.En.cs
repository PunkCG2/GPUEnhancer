namespace RtxEnhancer.App.Logic;

/// <summary>English texts. Same keys and same placeholders as the Spanish table.</summary>
internal static partial class Strings
{
    internal static readonly IReadOnlyDictionary<string, string> EnValues = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Header
        ["Header_AppName"] = "RTX Enhancer",
        ["Header_Starting"] = "Detecting the GPU…",

        // Queue
        ["Queue_Add"] = "Add files…",
        ["Queue_Remove"] = "Remove",
        ["Queue_Separator"] = " · ",
        ["Queue_RemoveFinished"] = "Remove finished",
        ["Queue_RemoveFinishedTip"] = "Removes the files that are done, failed, cancelled or unsupported from the list",
        ["Queue_EmptyHint"] = "Drag images or videos here, or press Add files.",
        ["Queue_AddDialogTitle"] = "Add images or videos",
        ["Queue_MediaFileFilter"] = "Images and videos|*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.wmv;*.flv|All files|*.*",
        ["Queue_AdjustedNotice"] = "Settings adjusted",

        // States
        ["State_Processing"] = "Processing…",
        ["State_ProcessingPercent"] = "Processing {0}%",
        ["State_Queued"] = "Queued",
        ["State_Done"] = "Done",
        ["State_Failed"] = "Failed",
        ["State_Cancelled"] = "Cancelled",
        ["State_Unsupported"] = "Not supported",

        // Preview
        ["Preview_Generate"] = "Generate preview",
        ["Preview_Limit"] = "Preview: {0:0.0} s (max. {1}% of the video)",
        ["Preview_Original"] = "Original",
        ["Preview_Improved"] = "Enhanced",
        ["Preview_ZoomFit"] = "Fit",
        ["Preview_Zoom100"] = "100%",
        ["Preview_Zoom200"] = "200%",
        ["Preview_UnknownClock"] = "--:--",

        // Settings
        ["Settings_Title"] = "Settings",
        ["Settings_NoSelectionHint"] = "Select a file in the queue to see its settings.",
        ["Settings_Scale"] = "Scale",
        ["Settings_WidthTip"] = "Width",
        ["Settings_HeightTip"] = "Height",
        ["Settings_Times"] = "×",
        ["Settings_Preset1080p"] = "1080p",
        ["Settings_Preset1440p"] = "1440p",
        ["Settings_Preset4K"] = "4K",
        ["Settings_Quality"] = "Quality",
        ["Settings_Fps"] = "Frames per second",
        ["Settings_Codec"] = "Codec",
        ["Settings_OutputFormat"] = "Output format",
        ["Settings_Compression"] = "Compression",
        ["Settings_OutputName"] = "Output name",
        ["Settings_OutputNameTip"] = "File name inside the batch folder",
        ["Settings_ResetNameIcon"] = "↺",
        ["Settings_ResetNameTip"] = "Go back to the suggested name",
        ["Settings_Requeue"] = "Requeue",
        ["Settings_ApplyToAll"] = "Apply to all",
        ["Settings_ApplyToAllVideos"] = "Apply to all videos",
        ["Settings_ApplyToAllImages"] = "Apply to all images",
        ["Settings_OutputSize"] = "Output: {0}×{1}",

        // Footer
        ["Footer_Process"] = "Process queue",
        ["Footer_Cancel"] = "Cancel",
        ["Footer_BatchFolder"] = "Batch folder",
        ["Footer_BrowseLabel"] = "…",
        ["Footer_BrowseTip"] = "Choose the batch folder",
        ["Footer_BatchFolderDialogTitle"] = "Choose the batch folder",
        ["Footer_OpenFolder"] = "Open folder",
        ["Footer_OpenWhenDone"] = "Open folder when done",

        // Messages
        ["Msg_NotReady"] = "The app can't process: {0}",
        ["Msg_VsrUnavailable"] = "VSR is not available on this computer.",
        ["Msg_FrucUnavailable"] = "FRUC is not available on this computer.",
        ["Msg_Analyzing"] = "Analyzing the file…",
        ["Msg_NotSupported"] = "The file is not a supported image or video.",
        ["Msg_QueueEmpty"] = "Add images or videos to the queue.",
        ["Msg_QueueNoneQueued"] = "There are no files in the queue.",
        ["Msg_Busy"] = "A process is already running.",
        ["Msg_PreviewBlockedByRun"] = "No previews while the queue is processing.",
        ["Msg_OutputNameEmpty"] = "Enter the output file name.",
        ["Msg_OutputNameInvalid"] = "The name cannot contain \\ / : * ? \" < > |",
        ["Msg_ExactInvalid"] = "Width and height must be whole numbers greater than zero.",
        ["Msg_NoUpscaleNeedsFps"] = "Without upscaling, frames must be added (60 or 120 fps).",
        ["Msg_H264TooBig"] = "H.264 supports up to 4096 pixels per side.",
        ["Msg_AlphaWarning"] = "Transparency is lost: the background becomes white in JPG.",
        ["Msg_FluidityWarning"] = "Smoothness warning: more than 10% of the interpolated frames were repeated.",
        ["Msg_RowNotValid"] = "{0}: {1}",
        ["Msg_RunFinished"] = "Batch finished: {0} done, {1} failed",
        ["Msg_RunFinishedCancelled"] = "Batch finished: {0} done, {1} failed, {2} cancelled",
        ["Msg_BatchProgress"] = "File {0} of {1} · {2} left",

        // Errors
        ["Err_Unknown"] = "Unknown error.",

        // Options and labels
        ["Option_Exact"] = "Exact",
        ["Option_NoScale"] = "No scaling",
        ["Option_Factor"] = "{0:0.#}x",
        ["Option_OriginalFps"] = "Original",
        ["Option_SameFormat"] = "Same",
        ["Option_Hevc"] = "HEVC",
        ["Option_H264"] = "H.264",
        ["Option_VariableFps"] = "(variable)",
        ["Option_WithAlpha"] = "with transparency",
        ["Option_NoAudio"] = "no audio",
        ["Option_NoVsr"] = "no VSR",
        ["Option_NoFruc"] = "no FRUC",
        ["Option_QualityLow"] = "Low",
        ["Option_QualityMedium"] = "Medium",
        ["Option_QualityHigh"] = "High",
        ["Option_QualityMax"] = "Maximum",
    };
}
