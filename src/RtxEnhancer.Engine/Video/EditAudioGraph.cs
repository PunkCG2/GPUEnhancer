using System.Globalization;
using System.Text;

namespace RtxEnhancer.Engine;

// Builds the ffmpeg audio filter graph of the edit: the source audio is cut into pieces at the slow-motion ranges,
// the slow pieces are slowed (pitch drop, rubberband) or silenced, and the pieces are joined again, then the volume is applied.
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
        // A late audio start is filled with silence and moved to 0, so the pieces keep the timeline of the video.
        // Without it the first piece is shorter and everything after it plays early.
        var graph = new StringBuilder("[1:a:0]aresample=async=1:first_pts=0,asplit=").Append(n);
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

    // A slow piece: trimmed to its range, slowed by the mode's chain, then padded and trimmed to its exact stretched length.
    // Silence is the Pitch chain made silent.
    private static string SlowPiece(SlowRange r, int fpsNum, int fpsDen, SlowAudio mode)
    {
        var text = new StringBuilder(NormalPiece(r.StartFrame, r.EndFrame, fpsNum, fpsDen));
        switch (mode)
        {
            case SlowAudio.Stretch:
                // rubberband keeps the pitch: tempo is 1 / factor.
                text.Append(",rubberband=tempo=").Append(r.Factor == 4 ? "0.25" : "0.5")
                    .Append(":transients=smooth:window=long:formant=preserved");
                break;
            case SlowAudio.Pitch:
                text.Append(PitchChain(r.Factor));
                break;
            default:
                text.Append(PitchChain(r.Factor)).Append(",volume=0");
                break;
        }
        // The chain can end a little short, which would shift everything after the piece. Padding with silence and
        // trimming to the exact stretched length keeps the audio on the video.
        string stretched = Seconds((r.EndFrame - r.StartFrame) * r.Factor, fpsNum, fpsDen);
        text.Append(",apad=whole_dur=").Append(stretched).Append(",atrim=end=").Append(stretched);
        return text.ToString();
    }

    // Tape-style slow down: the samples are read as if they were 48 kHz / factor, which lengthens the piece by the
    // factor and drops the pitch by the same ratio; resampling back to 48 kHz keeps the output rate.
    private static string PitchChain(int factor) =>
        $",aresample=48000,asetrate={48000 / factor},aresample=48000";

    // Seconds of a source frame: frame * fpsDen / fpsNum, six decimals, invariant culture.
    private static string Seconds(long frame, int fpsNum, int fpsDen) =>
        ((double)frame * fpsDen / fpsNum).ToString("0.000000", CultureInfo.InvariantCulture);
}
