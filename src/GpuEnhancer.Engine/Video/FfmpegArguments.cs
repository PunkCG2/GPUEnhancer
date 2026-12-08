using System.Globalization;

namespace GpuEnhancer.Engine;

// Builds the two ffmpeg command lines of the pipeline. Pure logic: nothing is started here.
// Visible to the tests through InternalsVisibleTo.
internal static class FfmpegArguments
{
    // Audio codecs the MP4 container takes without re-encoding.
    private static readonly HashSet<string> CopyableAudio = new(StringComparer.OrdinalIgnoreCase)
    {
        "aac", "mp3", "ac3", "eac3", "opus",
    };

    /// Decoder: raw NV12 frames on stdout, at the displayed size rounded down to even, at the constant frame rate.
    /// Filter order: deinterlace, the constant rate (variable sources only), the square-pixel resize, the crop to even.
    /// crop, when set, is applied after the square-pixel resize and before the crop to even sizes.
    /// cpuSlow: the slow-motion ranges whose extra frames ffmpeg makes (SlowFrames.Ffmpeg). Each one is expanded here
    /// into its Factor x length frames (minterpolate, or frame repetition for pieces under MinInterpolatedFrames), and
    /// the graph goes in -filter_complex. Without them the arguments are the plain -vf form.
    public static IReadOnlyList<string> Decoder(string inputPath, VideoInfo info, TimeSpan? start, TimeSpan? duration,
        CropRect? crop = null, IReadOnlyList<SlowRange>? cpuSlow = null)
    {
        var a = new List<string> { "-v", "error" };
        AddSegment(a, start, duration);

        var filters = new List<string>();
        if (DeinterlaceFilter(info) is { } deinterlace)
            filters.Add(deinterlace);
        if (info.IsVariableFrameRate)
            filters.Add(string.Create(CultureInfo.InvariantCulture, $"fps={info.FpsNum}/{info.FpsDen}"));
        if (SquarePixelFilter(info) is { } square)
            filters.Add(square);
        if (crop is { } c)
            filters.Add(string.Create(CultureInfo.InvariantCulture, $"crop={c.Width}:{c.Height}:{c.X}:{c.Y}"));
        if (info.Width % 2 != 0 || info.Height % 2 != 0)
            filters.Add("crop=trunc(iw/2)*2:trunc(ih/2)*2");

        if (cpuSlow is { Count: > 0 })
        {
            a.AddRange(["-i", inputPath, "-filter_complex", CpuSlowGraph(info, filters, cpuSlow),
                "-map", "[vout]", "-fps_mode", "passthrough"]);
        }
        else
        {
            a.AddRange(["-i", inputPath, "-map", "0:v:0"]);
            if (filters.Count > 0)
                a.AddRange(["-vf", string.Join(',', filters)]);
        }

        a.AddRange(["-pix_fmt", "nv12", "-f", "rawvideo", "-"]);
        return a;
    }

    // minterpolate makes no frame from fewer input frames than this; shorter pieces repeat their frames instead.
    private const int MinInterpolatedFrames = 3;

    // The -filter_complex of the decoder with CPU slow-motion ranges (sorted, non-overlapping, segment-relative frames).
    // The first filter gives the frames the constant rate from time 0, as the plain path's output does: a video that
    // starts late or has gaps gets its frames at the indexes that the audio cut and the ranges assume. The base filters
    // run next; the frames are split into plain pieces and CPU pieces, and the pieces are concatenated in order. A CPU piece of L
    // frames at Factor F becomes exactly F x L frames at the source rate (see CpuPiece). Long pieces drop their copies
    // before interpolation, so the interpolated frames come from distinct source frames.
    private static string CpuSlowGraph(VideoInfo info, List<string> filters, IReadOnlyList<SlowRange> cpuSlow)
    {
        var pieces = new List<string>();
        long cursor = 0;
        foreach (SlowRange r in cpuSlow)
        {
            if (r.StartFrame > cursor)
                pieces.Add($"trim=start_frame={cursor}:end_frame={r.StartFrame},setpts=PTS-STARTPTS");
            pieces.Add(CpuPiece(info, r));
            cursor = r.EndFrame;
        }
        pieces.Add($"trim=start_frame={cursor},setpts=PTS-STARTPTS");

        int n = pieces.Count;
        string constantRate = string.Create(CultureInfo.InvariantCulture, $"fps={info.FpsNum}/{info.FpsDen}:start_time=0");
        var graph = new System.Text.StringBuilder("[0:v:0]").Append(constantRate).Append(',');
        if (filters.Count > 0)
            graph.Append(string.Join(',', filters)).Append(',');
        graph.Append("split=").Append(n);
        for (int i = 0; i < n; i++)
            graph.Append("[v").Append(i).Append(']');
        graph.Append(';');
        for (int i = 0; i < n; i++)
            graph.Append("[v").Append(i).Append("]").Append(pieces[i]).Append("[o").Append(i).Append("];");
        for (int i = 0; i < n; i++)
            graph.Append("[o").Append(i).Append(']');
        graph.Append("concat=n=").Append(n).Append(":v=1:a=0,format=nv12[vout]");
        return graph.ToString();
    }

    // One CPU range: the frames [start, end) expanded to Factor times the rate, then back to the rate. Pieces of
    // MinInterpolatedFrames or more are interpolated by minterpolate. Shorter ones cannot be (minterpolate makes
    // nothing from them), so their frames are repeated at the higher rate instead: the result is the same frame count.
    // Either way tpad + trim cut the piece to exactly Factor x length frames.
    // Pieces of (MaxCopies + 1) x MinInterpolatedFrames frames or more first lose their copies: mpdecimate keeps at
    // most MaxCopies in a row, and minterpolate fills the time the dropped frames leave.
    private static string CpuPiece(VideoInfo info, SlowRange r)
    {
        int factor = r.Factor;
        long length = r.EndFrame - r.StartFrame;
        long count = length * factor;
        // Rates are rationals: the source rate num/den, and the expanded rate factor*num/den.
        string rate = string.Create(CultureInfo.InvariantCulture, $"{info.FpsNum}/{info.FpsDen}");
        string expanded = string.Create(CultureInfo.InvariantCulture, $"{factor * info.FpsNum}/{info.FpsDen}");
        string trim = $"trim=start_frame={r.StartFrame}:end_frame={r.EndFrame},setpts=PTS-STARTPTS";
        if (length < MinInterpolatedFrames)
        {
            return string.Create(CultureInfo.InvariantCulture,
                $"{trim},fps={expanded},tpad=stop_mode=clone:stop={count},trim=end_frame={count},setpts=PTS-STARTPTS," +
                $"setpts={factor}*PTS,fps={rate}");
        }
        string drop = length >= (CopyGaps.MaxCopies + 1) * MinInterpolatedFrames
            ? $"mpdecimate=max={CopyGaps.MaxCopies},"
            : "";
        // The piece reads past its end: minterpolate needs two real frames after the last one to interpolate it, and
        // mpdecimate keeps at least one frame in every MaxCopies + 1, so 2 x (MaxCopies + 1) extra frames always leave
        // two. The extra frames are cut away again by the trim after tpad.
        int lookahead = 2 * (CopyGaps.MaxCopies + 1);
        string read = $"trim=start_frame={r.StartFrame}:end_frame={r.EndFrame + lookahead},setpts=PTS-STARTPTS";
        return string.Create(CultureInfo.InvariantCulture,
            $"{read},{drop}minterpolate=fps={expanded}:mi_mode=mci:mc_mode=aobmc:me_mode=bidir:vsbmc=1," +
            $"setpts={factor}*PTS,fps={rate}," +
            $"tpad=stop_mode=clone:stop={count},trim=end_frame={count},setpts=PTS-STARTPTS");
    }

    /// The filters every reader of a source video applies first, in order: deinterlace when the source is interlaced,
    /// then the resize to square pixels when its pixels are not square. Empty for a progressive, square-pixel video.
    public static IReadOnlyList<string> SourceFilters(VideoInfo info)
    {
        var filters = new List<string>();
        if (DeinterlaceFilter(info) is { } deinterlace)
            filters.Add(deinterlace);
        if (SquarePixelFilter(info) is { } square)
            filters.Add(square);
        return filters;
    }

    // bwdif keeps the frame rate and the frame count: one output frame per input frame (send_frame).
    internal static string? DeinterlaceFilter(VideoInfo info) =>
        info.IsInterlaced ? "bwdif=mode=send_frame:parity=auto:deint=interlaced" : null;

    // Scales the frames to the displayed size and marks their pixels square. Null when the frames already have
    // that shape. The frames are compared with the displayed size at this point of the chain: ffmpeg turns a
    // rotated picture before the filters, so the displayed size, which is turned too, is the right target.
    internal static string? SquarePixelFilter(VideoInfo info)
    {
        (int frameWidth, int frameHeight) = FrameSize(info);
        if (frameWidth == info.Width && frameHeight == info.Height) return null;
        return string.Create(CultureInfo.InvariantCulture, $"scale={info.Width}:{info.Height}:flags=lanczos,setsar=1");
    }

    // The size of the frames the filters receive: the stored size, turned when the display is rotated, and before
    // the pixel aspect ratio is applied. CodedWidth 0 means the stored size is not known: taken as displayed.
    private static (int Width, int Height) FrameSize(VideoInfo info)
    {
        if (info.CodedWidth <= 0 || info.CodedHeight <= 0) return (info.Width, info.Height);
        bool turned = info.Rotation is 90 or 270;
        return turned ? (info.CodedHeight, info.CodedWidth) : (info.CodedWidth, info.CodedHeight);
    }

    /// Encoder: raw NV12 frames on stdin (input 0) and the audio of the source (input 1), to a temporary MP4.
    /// outRate is the frame rate of the raw frames on stdin; null means the constant rate of the source.
    /// encodeMaxSide, when set, scales the frames down to fit that side just before encoding (see EncodedSize).
    /// encodeQuality is the 10..100 export quality (its -cq comes from EncoderQuality); audio and audioBitrateKbps
    /// choose the audio (see AudioMode); includeAudio false writes no audio whatever audio says.
    /// hdr true takes P010 frames (10 bits, BT.2020 PQ) and tags the stream so; it never comes with encodeMaxSide.
    public static IReadOnlyList<string> Encoder(string inputPath, VideoInfo info, int outWidth, int outHeight,
        VideoCodec codec, string outputPath, TimeSpan? start, TimeSpan? duration, (int Num, int Den)? outRate = null,
        int? encodeMaxSide = null, bool includeAudio = true,
        int encodeQuality = EncoderQuality.Default, AudioMode audio = AudioMode.Original, int audioBitrateKbps = 192,
        bool hdr = false, IReadOnlyList<SlowRange>? slow = null, int volume = 100,
        SlowAudio slowAudio = SlowAudio.Silence)
    {
        bool withAudio = includeAudio && audio != AudioMode.None;
        // The edit graph replaces the plain audio copy or re-encode when there is something to edit in the audio.
        bool editAudio = AudioIsEdited(info, includeAudio, audio, slow, volume);
        IReadOnlyList<string>? editAudioArguments = null;
        (int rateNum, int rateDen) = outRate ?? (info.FpsNum, info.FpsDen);
        bool bt601 = info.ColorSpace.Matrix == ColorMatrix.Bt601;
        string matrix = bt601 ? "smpte170m" : "bt709";
        string primaries = bt601 ? "smpte170m" : "bt709";
        string transfer = bt601 ? "smpte170m" : "bt709";
        string range = info.ColorSpace.FullRange ? "pc" : "tv";

        // HDR: the frames on stdin are P010 (the converter's output), declared BT.2020 with the PQ transfer.
        var a = new List<string>
        {
            "-v", "error", "-y",
            "-f", "rawvideo", "-pix_fmt", hdr ? "p010le" : "nv12",
            "-s", string.Create(CultureInfo.InvariantCulture, $"{outWidth}x{outHeight}"),
            "-r", string.Create(CultureInfo.InvariantCulture, $"{rateNum}/{rateDen}"),
            "-colorspace", hdr ? "bt2020nc" : matrix,
        };
        if (hdr)
            a.AddRange(["-color_primaries", "bt2020", "-color_trc", "smpte2084"]);
        a.AddRange(["-color_range", hdr ? "tv" : range, "-i", "-"]);

        AddSegment(a, start, duration);
        // The source is the second input: its audio (unless left out) and its metadata.
        a.AddRange(["-i", inputPath, "-map", "0:v:0"]);
        if (editAudio)
        {
            // The filtered audio goes out as AAC: the copy of the source audio cannot be edited.
            string graph = EditAudioGraph.Build(slow ?? Array.Empty<SlowRange>(), info.FpsNum, info.FpsDen, volume, slowAudio);
            int bitrate = audio == AudioMode.Aac ? audioBitrateKbps : 192;
            a.AddRange(["-filter_complex", graph, "-map", "[aout]"]);
            editAudioArguments = ["-c:a", "aac", "-b:a", string.Create(CultureInfo.InvariantCulture, $"{bitrate}k")];
        }
        else if (withAudio)
            // The first audio stream only, as the probe reads it: a later track the MP4 muxer refuses would fail the encode.
            a.AddRange(["-map", "1:a:0?"]);

        (int encWidth, int encHeight) = EncodedSize(outWidth, outHeight, encodeMaxSide);
        if (encWidth != outWidth || encHeight != outHeight)
            a.AddRange(["-vf", string.Create(CultureInfo.InvariantCulture, $"scale={encWidth}:{encHeight}:flags=lanczos")]);

        bool hevc = codec == VideoCodec.Hevc;
        // NVENC takes NV12 as it arrives. Asking for yuv420p made ffmpeg convert every frame on the CPU first, for the
        // same picture and the same 4:2:0 stream (measured: half the CPU time of the encoder process, same speed).
        string cq = EncoderQuality.Cq(codec, encodeQuality).ToString(CultureInfo.InvariantCulture);
        a.AddRange(["-c:v", EncoderName(codec),
            "-preset", "p5", "-rc", "vbr", "-cq", cq, "-b:v", "0",
            "-pix_fmt", hdr ? "p010le" : "nv12",
            "-colorspace", hdr ? "bt2020nc" : matrix,
            "-color_primaries", hdr ? "bt2020" : primaries,
            "-color_trc", hdr ? "smpte2084" : transfer,
            "-color_range", hdr ? "tv" : range]);
        // The hvc1 tag makes the HEVC stream play in Apple players; it is HEVC-only.
        if (hevc)
            a.AddRange(["-tag:v", "hvc1"]);
        // HEVC carries 10 bits in the Main 10 profile.
        if (hdr && hevc)
            a.AddRange(["-profile:v", "main10"]);

        if (editAudioArguments is not null)
            a.AddRange(editAudioArguments);
        else
            a.AddRange(withAudio ? AudioArguments(info, audio, audioBitrateKbps) : ["-an"]);

        a.AddRange(["-sn", "-map_metadata", "1", "-movflags", "+faststart", "-f", "mp4", outputPath]);
        return a;
    }

    /// Size of the encoded frames. The given size when maxSide is null or the size already fits in it; otherwise
    /// scaled down to fit a maxSide square, aspect kept, both sides even.
    internal static (int Width, int Height) EncodedSize(int width, int height, int? maxSide)
    {
        if (maxSide is not { } limit || Math.Max(width, height) <= limit) return (width, height);

        double scale = limit / (double)Math.Max(width, height);
        return (Even((int)Math.Floor(width * scale)), Even((int)Math.Floor(height * scale)));
    }

    private static int Even(int value) => Math.Max(2, value - value % 2);

    /// True when the audio of the source is copied; false when it is re-encoded to AAC (or absent). Only AudioMode.Original
    /// copies: Aac always re-encodes, and None writes no audio.
    public static bool AudioIsCopied(VideoInfo info, AudioMode audio = AudioMode.Original) =>
        audio == AudioMode.Original && info.HasAudio && info.AudioCodec is not null
        && CopyableAudio.Contains(info.AudioCodec);

    /// True when the audio of the output goes through the edit graph and is re-encoded to AAC: audio is written, the
    /// source has audio, and a slow section or a volume other than 100 changes it. The encoder and the pipeline result
    /// both use this, so they cannot disagree.
    internal static bool AudioIsEdited(VideoInfo info, bool includeAudio, AudioMode audio,
        IReadOnlyList<SlowRange>? slow, int volume) =>
        includeAudio && audio != AudioMode.None && info.HasAudio && info.AudioCodec is not null
        && (slow is { Count: > 0 } || volume != 100);

    private static IReadOnlyList<string> AudioArguments(VideoInfo info, AudioMode audio, int audioBitrateKbps)
    {
        if (!info.HasAudio || info.AudioCodec is null) return [];
        if (audio == AudioMode.Aac)
            return ["-c:a", "aac", "-b:a", string.Create(CultureInfo.InvariantCulture, $"{audioBitrateKbps}k")];
        return AudioIsCopied(info) ? ["-c:a", "copy"] : ["-c:a", "aac", "-b:a", "192k"];
    }

    // The NVENC encoder of each codec.
    private static string EncoderName(VideoCodec codec) => codec switch
    {
        VideoCodec.H264 => "h264_nvenc",
        VideoCodec.Av1 => "av1_nvenc",
        _ => "hevc_nvenc",
    };

    private static void AddSegment(List<string> a, TimeSpan? start, TimeSpan? duration)
    {
        if (start is { } s) a.AddRange(["-ss", FormatSeconds(s)]);
        if (duration is { } d) a.AddRange(["-t", FormatSeconds(d)]);
    }

    private static string FormatSeconds(TimeSpan t) => t.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture);
}
