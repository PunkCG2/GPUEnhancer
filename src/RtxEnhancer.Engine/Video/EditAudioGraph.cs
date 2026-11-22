using System.Globalization;
using System.Text;

namespace RtxEnhancer.Engine;

// Builds the ffmpeg audio filter graph of the edit: the source audio is cut into pieces at the slow-motion ranges,
// the slow pieces are stretched (atempo) or silenced, and the pieces are joined again, then the volume is applied.
// Pure logic: nothing is started here.
internal static class EditAudioGraph
{
    /// The -filter_complex value. Input 1 is the source; the result is the [aout] label.
    /// slow: source frames relative to the segment start, sorted and non-overlapping (see SpeedSchedule).
    /// fpsNum / fpsDen: the source frame rate, used to turn frames into seconds.
    /// volume: percent; 100 leaves the level as it is. With no slow ranges the graph is only the volume.
    public static string Build(IReadOnlyList<SlowRange> slow, int fpsNum, int fpsDen, int volume, SlowAudio mode)
    {
        string volumeText = (volume / 100.0).ToString("0.##", CultureInfo.InvariantCulture);
        if (slow.Count == 0)
            return $"[1:a:0]volume={volumeText}[aout]";

        // Pieces in source order: a normal piece before each slow range (skipped when empty), the slow range itself,
        // and a final normal piece from the last range end with no end (open).
        var pieces = new List<string>();
        long cursor = 0;
        foreach (SlowRange r in slow)
        {
            if (r.StartFrame > cursor)
                pieces.Add(NormalPiece(cursor, r.StartFrame, fpsNum, fpsDen));
            pieces.Add(SlowPiece(r, fpsNum, fpsDen, mode));
            cursor = r.EndFrame;
        }
        pieces.Add(NormalPiece(cursor, null, fpsNum, fpsDen));

        int n = pieces.Count;
        var graph = new StringBuilder();
        graph.Append("[1:a:0]asplit=").Append(n);
        for (int i = 0; i < n; i++)
            graph.Append("[p").Append(i).Append(']');
        graph.Append(';');

        for (int i = 0; i < n; i++)
            graph.Append("[p").Append(i).Append(']').Append(pieces[i]).Append("[a").Append(i).Append("];");

        for (int i = 0; i < n; i++)
            graph.Append("[a").Append(i).Append(']');
        graph.Append("concat=n=").Append(n).Append(":v=0:a=1,volume=").Append(volumeText).Append("[aout]");
        return graph.ToString();
    }

    // The filters of a piece that plays at its own speed: trimmed to [start, end), or to the end of the audio when end is null.
    private static string NormalPiece(long startFrame, long? endFrame, int fpsNum, int fpsDen)
    {
        string start = Seconds(startFrame, fpsNum, fpsDen);
        string trim = endFrame is { } end
            ? $"atrim=start={start}:end={Seconds(end, fpsNum, fpsDen)}"
            : $"atrim=start={start}";
        return $"{trim},asetpts=PTS-STARTPTS";
    }

    // A slow piece: trimmed to its range, then stretched by atempo (two steps for factor 4), silenced in Silence mode.
    private static string SlowPiece(SlowRange r, int fpsNum, int fpsDen, SlowAudio mode)
    {
        var text = new StringBuilder(NormalPiece(r.StartFrame, r.EndFrame, fpsNum, fpsDen));
        // atempo accepts 0.5 to 2.0 per step: factor 2 takes one step, factor 4 takes two.
        int steps = r.Factor == 4 ? 2 : 1;
        for (int i = 0; i < steps; i++)
            text.Append(",atempo=0.5");
        // atempo ends a little short (measured: 39 ms at 2x, 153 ms at 4x), which would shift everything after the
        // piece. Padding with silence and trimming to the exact stretched length keeps the audio on the video.
        string stretched = Seconds((r.EndFrame - r.StartFrame) * r.Factor, fpsNum, fpsDen);
        text.Append(",apad=whole_dur=").Append(stretched).Append(",atrim=end=").Append(stretched);
        if (mode == SlowAudio.Silence)
            text.Append(",volume=0");
        return text.ToString();
    }

    // Seconds of a source frame: frame * fpsDen / fpsNum, six decimals, invariant culture.
    private static string Seconds(long frame, int fpsNum, int fpsDen) =>
        ((double)frame * fpsDen / fpsNum).ToString("0.000000", CultureInfo.InvariantCulture);
}
