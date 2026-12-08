namespace GpuEnhancer.Engine;

// The NVENC quality of an export, as the user sees it (10 to 100 in steps of 10) and the -cq value each codec gets for it.
internal static class EncoderQuality
{
    /// Quality of an export when the user does not choose one.
    public const int Default = 80;

    // The numbers come from docs\exportacion-calidad-conclusiones.md (same VMAF per step across codecs).
    // Each row is one codec; the columns are the quality 100, 90, ..., 10 in that order.
    private static readonly int[] HevcCq = [14, 17, 20, 23, 26, 29, 32, 35, 38, 41];
    private static readonly int[] H264Cq = [14, 17, 20, 23, 26, 29, 31, 34, 37, 40];
    private static readonly int[] Av1Cq = [19, 22, 25, 28, 32, 36, 40, 45, 49, 53];

    /// True for the qualities the export offers: 10, 20, ..., 100.
    public static bool IsValid(int quality) => quality is >= 10 and <= 100 && quality % 10 == 0;

    /// The -cq value of the codec for a quality. Throws ArgumentOutOfRangeException for a quality that IsValid rejects.
    public static int Cq(VideoCodec codec, int quality)
    {
        if (!IsValid(quality))
            throw new ArgumentOutOfRangeException(nameof(quality), quality, "The quality must be 10, 20, ..., 100.");

        // The columns start at quality 100: 100 is the first, 10 the last.
        int column = (100 - quality) / 10;
        return codec switch
        {
            VideoCodec.H264 => H264Cq[column],
            VideoCodec.Av1 => Av1Cq[column],
            _ => HevcCq[column],
        };
    }
}
