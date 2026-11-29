using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace RtxEnhancer.Engine;

/// Tells whether a frame is a copy of a reference frame. It is the test of ffmpeg's mpdecimate filter, on NV12 frames.
/// A frame is a copy when no 8x8 block changes by more than HighSad (SAD), and at most a third of the blocks of each
/// plane change by more than LowSad. The scan starts at x = 8 and steps by 4, as in mpdecimate.
public static class CopyDetector
{
    private const int BlockSize = 8;
    private const int Step = 4;
    private const int FirstColumn = 8;
    private const int HighSad = 768;
    private const int LowSad = 320;
    private const int LowBlockPercent = 33;

    /// True when the NV12 frame matches the NV12 reference, both width x height (even sizes, no padding).
    public static bool IsCopy(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> reference, int width, int height)
    {
        ValidateNv12(frame, reference, width, height);

        // Luma first. Each plane has its own count of small changes.
        int lumaLimit = LowBlockLimit(width / 16, height / 16);
        int lumaCount = 0;
        for (int y = 0; y < height - (BlockSize - 1); y += Step)
        {
            for (int x = FirstColumn; x < width - (BlockSize - 1); x += Step)
            {
                int sad = LumaSad(frame, reference, width, y * width + x);
                if (sad > HighSad) return false;
                if (sad > LowSad && ++lumaCount > lumaLimit) return false;
            }
        }

        // Chroma: NV12 keeps U and V interleaved after the luma plane, with one UV row per two luma rows.
        int chromaWidth = width / 2;
        int chromaHeight = height / 2;
        int chromaStart = width * height;
        int chromaLimit = LowBlockLimit(chromaWidth / 16, chromaHeight / 16);
        int uCount = 0;
        int vCount = 0;
        for (int y = 0; y < chromaHeight - (BlockSize - 1); y += Step)
        {
            for (int x = FirstColumn; x < chromaWidth - (BlockSize - 1); x += Step)
            {
                ChromaSad(frame, reference, width, chromaStart + y * width + 2 * x, out int sadU, out int sadV);
                if (sadU > HighSad || sadV > HighSad) return false;
                if (sadU > LowSad && ++uCount > chromaLimit) return false;
                if (sadV > LowSad && ++vCount > chromaLimit) return false;
            }
        }

        return true;
    }

    /// Number of blocks allowed over LowSad, truncated as mpdecimate does (0.33 of the blocks of a plane).
    private static int LowBlockLimit(int blocksX, int blocksY) => blocksX * blocksY * LowBlockPercent / 100;

    /// Sum of absolute differences of one 8x8 luma block. Two rows are compared per psadbw.
    private static int LumaSad(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> reference, int stride, int offset)
    {
        if (!Sse2.IsSupported) return LumaSadScalar(frame, reference, stride, offset);

        Vector128<ushort> sum = Vector128<ushort>.Zero;
        for (int row = 0; row < BlockSize; row += 2)
        {
            int first = offset + row * stride;
            int second = first + stride;
            Vector128<byte> a = Vector128.Create(
                MemoryMarshal.Read<ulong>(frame[first..]), MemoryMarshal.Read<ulong>(frame[second..])).AsByte();
            Vector128<byte> b = Vector128.Create(
                MemoryMarshal.Read<ulong>(reference[first..]), MemoryMarshal.Read<ulong>(reference[second..])).AsByte();
            sum += Sse2.SumAbsoluteDifferences(a, b);
        }

        // psadbw leaves the sum of each 8-byte half in element 0 and element 4.
        return sum.GetElement(0) + sum.GetElement(4);
    }

    /// Sums of absolute differences of one 8x8 block of U and of V. Each row holds 8 U and 8 V samples (16 bytes).
    private static void ChromaSad(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> reference, int stride, int offset,
        out int sadU, out int sadV)
    {
        if (!Sse2.IsSupported)
        {
            ChromaSadScalar(frame, reference, stride, offset, out sadU, out sadV);
            return;
        }

        Vector128<byte> maskU = Vector128.Create((ushort)0x00FF).AsByte();
        Vector128<byte> maskV = Vector128.Create((ushort)0xFF00).AsByte();
        Vector128<byte> zero = Vector128<byte>.Zero;
        Vector128<ushort> accU = Vector128<ushort>.Zero;
        Vector128<ushort> accV = Vector128<ushort>.Zero;
        for (int row = 0; row < BlockSize; row++)
        {
            int at = offset + row * stride;
            Vector128<byte> a = Vector128.Create(frame.Slice(at, 16));
            Vector128<byte> b = Vector128.Create(reference.Slice(at, 16));
            Vector128<byte> diff = Vector128.Max(a, b) - Vector128.Min(a, b);
            accU += Sse2.SumAbsoluteDifferences(diff & maskU, zero);
            accV += Sse2.SumAbsoluteDifferences(diff & maskV, zero);
        }

        sadU = accU.GetElement(0) + accU.GetElement(4);
        sadV = accV.GetElement(0) + accV.GetElement(4);
    }

    /// Scalar version of LumaSad, used where SSE2 is not available.
    private static int LumaSadScalar(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> reference, int stride, int offset)
    {
        int sum = 0;
        for (int row = 0; row < BlockSize; row++)
        {
            int at = offset + row * stride;
            for (int col = 0; col < BlockSize; col++)
                sum += Math.Abs(frame[at + col] - reference[at + col]);
        }
        return sum;
    }

    /// Scalar version of ChromaSad, used where SSE2 is not available.
    private static void ChromaSadScalar(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> reference, int stride, int offset,
        out int sadU, out int sadV)
    {
        sadU = 0;
        sadV = 0;
        for (int row = 0; row < BlockSize; row++)
        {
            int at = offset + row * stride;
            for (int col = 0; col < BlockSize; col++)
            {
                sadU += Math.Abs(frame[at + 2 * col] - reference[at + 2 * col]);
                sadV += Math.Abs(frame[at + 2 * col + 1] - reference[at + 2 * col + 1]);
            }
        }
    }

    private static void ValidateNv12(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> reference, int width, int height)
    {
        if (width <= 0 || width % 2 != 0)
            throw new ArgumentException("Width must be a positive even number.", nameof(width));
        if (height <= 0 || height % 2 != 0)
            throw new ArgumentException("Height must be a positive even number.", nameof(height));

        int expected = width * height * 3 / 2;
        if (frame.Length != expected)
            throw new ArgumentException($"Frame must be {expected} bytes (NV12 {width}x{height}).", nameof(frame));
        if (reference.Length != expected)
            throw new ArgumentException($"Reference must be {expected} bytes (NV12 {width}x{height}).", nameof(reference));
    }
}
