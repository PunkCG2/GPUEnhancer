using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace RtxEnhancer.Engine;

/// Copies the ICC colour profile between files as bytes: PNG iCCP, JPEG APP2 and WebP ICCP chunks.
/// No pixel changes and no colour conversion: the profile is kept so colour-managed viewers show the same colours.
internal static class IccProfile
{
    // A JPEG segment holds at most 65535 bytes: the 2 length bytes, the 12-byte name, 2 counters and the chunk.
    private const int JpegChunkMax = 65519;
    private const int JpegMaxSegments = 255;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static ReadOnlySpan<byte> JpegIccName => "ICC_PROFILE\0"u8;

    private static readonly uint[] CrcTable = BuildCrcTable();

    /// The raw ICC profile of the file, or null when it has none or is damaged. Never throws for such a file.
    public static byte[]? Read(string path, ImageFormat format)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            byte[]? profile = format switch
            {
                ImageFormat.Png => ReadPng(bytes),
                ImageFormat.Jpg => ReadJpeg(bytes),
                ImageFormat.WebP => ReadWebP(bytes),
                _ => null,
            };
            return profile is { Length: > 0 } ? profile : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                       or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// Writes the profile into the file, replacing any profile it already has. The file is rewritten in place.
    /// JPEG: when the profile needs more than 255 segments, the file is left as it is.
    /// WebP: a simple file is turned into the extended format (VP8X) so that it can carry the profile;
    /// width and height are the picture's size, used for the canvas.
    /// Throws InvalidDataException when the file is not a PNG, JPEG or WebP it can read.
    public static void Embed(string path, ImageFormat format, byte[] profile, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(profile);
        byte[] source = File.ReadAllBytes(path);
        byte[]? result = format switch
        {
            ImageFormat.Png => EmbedPng(source, profile),
            ImageFormat.Jpg => EmbedJpeg(source, profile),
            ImageFormat.WebP => EmbedWebP(source, profile, width, height),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        if (result is not null)
            File.WriteAllBytes(path, result);
    }

    // ---- PNG ----

    // iCCP is read from the chunks before the first IDAT. Its data is: name (1-79 bytes), a zero byte,
    // the compression method (0 = zlib), then the zlib data.
    private static byte[]? ReadPng(byte[] b)
    {
        if (!IsPng(b)) return null;

        int pos = 8;
        while (pos + 12 <= b.Length)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(pos));
            string type = Encoding.ASCII.GetString(b, pos + 4, 4);
            long dataStart = pos + 8;
            if (dataStart + len + 4 > b.Length) return null;

            if (type == "iCCP") return InflateIccp(b.AsSpan((int)dataStart, (int)len));
            if (type is "IDAT" or "IEND") return null;

            pos = (int)(dataStart + len + 4);
        }
        return null;
    }

    private static byte[]? InflateIccp(ReadOnlySpan<byte> data)
    {
        int nul = data.IndexOf((byte)0);
        if (nul < 1 || nul > 79 || nul + 2 > data.Length) return null;
        if (data[nul + 1] != 0) return null;
        return Inflate(data[(nul + 2)..]);
    }

    private static byte[] Inflate(ReadOnlySpan<byte> zlib)
    {
        using var input = new MemoryStream(zlib.ToArray());
        using var z = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        z.CopyTo(output);
        return output.ToArray();
    }

    // Replaces the colour chunks (iCCP, sRGB, gAMA, cHRM) with one iCCP right after IHDR.
    private static byte[] EmbedPng(byte[] b, byte[] profile)
    {
        if (!IsPng(b)) throw new InvalidDataException("Not a PNG file.");

        using var output = new MemoryStream();
        output.Write(b, 0, 8);
        bool written = false;
        int pos = 8;
        while (pos + 12 <= b.Length)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(pos));
            string type = Encoding.ASCII.GetString(b, pos + 4, 4);
            long end = pos + 12L + len;
            if (end > b.Length) throw new InvalidDataException("PNG chunk past the end of the file.");

            bool replaced = type is "iCCP" or "sRGB" or "gAMA" or "cHRM";
            if (!replaced) output.Write(b, pos, (int)(end - pos));
            if (type == "IHDR")
            {
                WriteChunk(output, "iCCP", PngIccpData(profile));
                written = true;
            }

            pos = (int)end;
            if (type == "IEND") break;
        }

        if (!written) throw new InvalidDataException("PNG without IHDR.");
        return output.ToArray();
    }

    private static byte[] PngIccpData(byte[] profile)
    {
        using var data = new MemoryStream();
        data.Write("ICC Profile"u8);
        data.WriteByte(0);
        data.WriteByte(0);
        using (var z = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(profile);
        return data.ToArray();
    }

    // Chunk layout: length (big endian), type, data, CRC-32 over type and data (big endian).
    private static void WriteChunk(Stream s, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)data.Length);
        Encoding.ASCII.GetBytes(type, header[4..]);
        s.Write(header);
        s.Write(data);

        uint crc = Crc32Update(Crc32Update(0xFFFFFFFF, header[4..]), data) ^ 0xFFFFFFFF;
        Span<byte> tail = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(tail, crc);
        s.Write(tail);
    }

    private static uint Crc32Update(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static bool IsPng(byte[] b) => b.Length >= 8 && b.AsSpan(0, 8).SequenceEqual(PngSignature);

    // ---- JPEG ----

    // The profile is split over APP2 segments: "ICC_PROFILE\0", sequence number (1-based), number of segments, bytes.
    private static byte[]? ReadJpeg(byte[] b)
    {
        if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) return null;

        var parts = new Dictionary<int, byte[]>();
        int count = -1;
        int pos = 2;
        while (pos + 1 < b.Length && b[pos] == 0xFF)
        {
            byte marker = b[pos + 1];
            if (marker == 0xFF)
            {
                pos++;
                continue;
            }
            if (marker is 0xDA or 0xD9) break;          // start of scan or end of image: no more header segments
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                pos += 2;
                continue;
            }
            if (pos + 4 > b.Length) return null;

            int segEnd = pos + 2 + BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(pos + 2));
            if (segEnd > b.Length) return null;

            int dataStart = pos + 4;
            if (marker == 0xE2 && segEnd - dataStart >= 14 && b.AsSpan(dataStart, 12).SequenceEqual(JpegIccName))
            {
                int seq = b[dataStart + 12];
                int total = b[dataStart + 13];
                if (seq < 1 || total < 1) return null;
                if (count != -1 && count != total) return null;
                count = total;
                parts[seq] = b[(dataStart + 14)..segEnd];
            }
            pos = segEnd;
        }

        if (count < 1 || parts.Count != count) return null;
        using var output = new MemoryStream();
        for (int seq = 1; seq <= count; seq++)
        {
            if (!parts.TryGetValue(seq, out byte[]? chunk)) return null;
            output.Write(chunk);
        }
        return output.ToArray();
    }

    // Drops the old profile segments and writes the new ones after SOI and the leading APP0 (JFIF) segment.
    private static byte[]? EmbedJpeg(byte[] b, byte[] profile)
    {
        if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) throw new InvalidDataException("Not a JPEG file.");

        int chunkCount = (profile.Length + JpegChunkMax - 1) / JpegChunkMax;
        if (chunkCount > JpegMaxSegments) return null;

        // The header segments that stay (with their file offsets), then the rest of the file from the scan on.
        var kept = new List<(int Start, int End)>();
        int pos = 2;
        int tail;
        while (true)
        {
            if (pos + 1 >= b.Length || b[pos] != 0xFF) throw new InvalidDataException("Damaged JPEG marker.");
            byte marker = b[pos + 1];
            if (marker == 0xFF)
            {
                pos++;
                continue;
            }
            if (marker is 0xDA or 0xD9)
            {
                tail = pos;
                break;
            }

            if (pos + 4 > b.Length) throw new InvalidDataException("Damaged JPEG segment.");
            int size = marker is 0x01 or (>= 0xD0 and <= 0xD7)
                ? 2
                : 2 + BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(pos + 2));
            if (pos + size > b.Length) throw new InvalidDataException("JPEG segment past the end of the file.");

            bool oldIcc = marker == 0xE2 && size >= 16 && b.AsSpan(pos + 4, 12).SequenceEqual(JpegIccName);
            if (!oldIcc) kept.Add((pos, pos + size));
            pos += size;
        }

        using var output = new MemoryStream();
        output.Write(b, 0, 2);
        int insertAt = 0;
        while (insertAt < kept.Count && b[kept[insertAt].Start + 1] == 0xE0) insertAt++;

        for (int i = 0; i < kept.Count; i++)
        {
            if (i == insertAt) WriteIccSegments(output, profile, chunkCount);
            output.Write(b, kept[i].Start, kept[i].End - kept[i].Start);
        }
        if (insertAt >= kept.Count) WriteIccSegments(output, profile, chunkCount);

        output.Write(b, tail, b.Length - tail);
        return output.ToArray();
    }

    private static void WriteIccSegments(Stream s, byte[] profile, int count)
    {
        for (int i = 0; i < count; i++)
        {
            int start = i * JpegChunkMax;
            int length = Math.Min(JpegChunkMax, profile.Length - start);

            s.WriteByte(0xFF);
            s.WriteByte(0xE2);
            Span<byte> segmentLength = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(segmentLength, (ushort)(2 + 14 + length));
            s.Write(segmentLength);
            s.Write(JpegIccName);
            s.WriteByte((byte)(i + 1));
            s.WriteByte((byte)count);
            s.Write(profile, start, length);
        }
    }

    // ---- WebP ----

    private readonly record struct RiffChunk(string Id, int DataStart, int Size);

    // The ICCP chunk is found in the extended format (VP8X); it is the payload itself.
    private static byte[]? ReadWebP(byte[] b)
    {
        if (!IsWebP(b)) return null;
        foreach (RiffChunk chunk in WebPChunks(b))
        {
            if (chunk.Id == "ICCP") return b.AsSpan(chunk.DataStart, chunk.Size).ToArray();
        }
        return null;
    }

    private static List<RiffChunk> WebPChunks(byte[] b)
    {
        uint riffSize = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4));
        long end = Math.Min(b.Length, 8L + riffSize);

        var chunks = new List<RiffChunk>();
        int pos = 12;
        while (pos + 8 <= end)
        {
            string id = Encoding.ASCII.GetString(b, pos, 4);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(pos + 4));
            long dataStart = pos + 8;
            if (dataStart + size > end) throw new InvalidDataException("WebP chunk past the end of the file.");

            chunks.Add(new RiffChunk(id, (int)dataStart, (int)size));
            pos = (int)(dataStart + size + (size & 1));
        }
        return chunks;
    }

    private static byte[] EmbedWebP(byte[] b, byte[] profile, int width, int height)
    {
        if (!IsWebP(b)) throw new InvalidDataException("Not a WebP file.");
        List<RiffChunk> chunks = WebPChunks(b);

        var output = new List<(string Id, byte[] Data)>();
        if (!chunks.Any(c => c.Id == "VP8X"))
        {
            // Simple file: the extended header carries the ICC flag (0x20) and the canvas (width-1, height-1).
            // A lossless picture with alpha also needs the alpha flag (0x10): readers take it from VP8X.
            byte[] canvas = new byte[10];
            canvas[0] = (byte)(0x20 | (VP8LHasAlpha(b, chunks) ? 0x10 : 0));
            WriteUInt24LittleEndian(canvas.AsSpan(4), width - 1);
            WriteUInt24LittleEndian(canvas.AsSpan(7), height - 1);
            output.Add(("VP8X", canvas));
            output.Add(("ICCP", profile));
        }

        foreach (RiffChunk chunk in chunks)
        {
            if (chunk.Id == "ICCP") continue;

            byte[] data = b.AsSpan(chunk.DataStart, chunk.Size).ToArray();
            if (chunk.Id == "VP8X")
            {
                if (data.Length < 10) throw new InvalidDataException("Damaged WebP VP8X chunk.");
                data[0] |= 0x20;
                output.Add(("VP8X", data));
                output.Add(("ICCP", profile));
                continue;
            }
            output.Add((chunk.Id, data));
        }

        using var file = new MemoryStream();
        file.Write("RIFF"u8);
        file.Write(new byte[4]);      // size, filled in below
        file.Write("WEBP"u8);
        foreach ((string id, byte[] data) in output)
            WriteRiffChunk(file, id, data);

        byte[] result = file.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)(result.Length - 8));
        return result;
    }

    // VP8L header: signature 0x2F, then 32 bits (little endian): width-1 (14), height-1 (14), alpha_is_used (1).
    private static bool VP8LHasAlpha(byte[] b, List<RiffChunk> chunks)
    {
        foreach (RiffChunk chunk in chunks)
        {
            if (chunk.Id == "VP8L" && chunk.Size >= 5 && b[chunk.DataStart] == 0x2F)
                return (BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(chunk.DataStart + 1)) & (1u << 28)) != 0;
        }
        return false;
    }

    private static void WriteRiffChunk(Stream s, string id, byte[] data)
    {
        Span<byte> header = stackalloc byte[8];
        Encoding.ASCII.GetBytes(id, header[..4]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)data.Length);
        s.Write(header);
        s.Write(data);
        if ((data.Length & 1) == 1) s.WriteByte(0);
    }

    private static void WriteUInt24LittleEndian(Span<byte> target, int value)
    {
        target[0] = (byte)value;
        target[1] = (byte)(value >> 8);
        target[2] = (byte)(value >> 16);
    }

    private static bool IsWebP(byte[] b) =>
        b.Length >= 12 && b.AsSpan(0, 4).SequenceEqual("RIFF"u8) && b.AsSpan(8, 4).SequenceEqual("WEBP"u8);
}
