using System.Buffers.Binary;
using System.Text;

namespace RtxEnhancer.Engine;

// Binary protocol between the engine and a FRUC lane process. All integers and doubles are little-endian.
//   Startup, engine -> lane: int32 magic, int32 version, int32 width, int32 height, int32 pixelFormat,
//                            int32 matrix, int32 fullRange.
//   Startup reply:           int32 status; if status != 0, int32 length and the UTF-8 message.
//   Frame, engine -> lane:   double timestampMs, double outTimestampMs (NaN = only advance), then the frame bytes.
//   Frame reply:             int32 status; if status != 0, int32 length and the UTF-8 message. If status == 0 and an
//                            output was requested: int32 repeated, then the frame bytes. A skip has no payload.
// The lane answers each request before it reads the next one; the input ends with a clean close (exit code 0).
internal static class FrucWorkerProtocol
{
    public const int Magic = 0x43555246;   // "FRUC" read as little-endian bytes
    public const int Version = 1;

    private const int MaxMessageBytes = 1 << 20;

    internal readonly record struct StartupRequest(int Width, int Height, PixelFormat Format, ColorSpace ColorSpace);

    public static void WriteStartup(Stream stream, int width, int height, PixelFormat format, ColorSpace colorSpace)
    {
        WriteInt32(stream, Magic);
        WriteInt32(stream, Version);
        WriteInt32(stream, width);
        WriteInt32(stream, height);
        WriteInt32(stream, (int)format);
        WriteInt32(stream, (int)colorSpace.Matrix);
        WriteInt32(stream, colorSpace.FullRange ? 1 : 0);
        stream.Flush();
    }

    /// Reads the startup request. Throws InvalidDataException when the header is not this protocol.
    public static StartupRequest ReadStartup(Stream stream)
    {
        int magic = ReadInt32(stream);
        if (magic != Magic)
            throw new InvalidDataException("La cabecera de arranque no es del protocolo FRUC.");
        int version = ReadInt32(stream);
        if (version != Version)
            throw new InvalidDataException($"Versión de protocolo FRUC no admitida: {version}.");

        int width = ReadInt32(stream);
        int height = ReadInt32(stream);
        int format = ReadInt32(stream);
        int matrix = ReadInt32(stream);
        int fullRange = ReadInt32(stream);
        if (width <= 0 || height <= 0)
            throw new InvalidDataException("Dimensiones de fotograma no válidas.");
        if (format is not ((int)PixelFormat.Rgba8) and not ((int)PixelFormat.Nv12))
            throw new InvalidDataException("Formato de píxel no válido.");

        return new StartupRequest(width, height, (PixelFormat)format,
            new ColorSpace(matrix == (int)ColorMatrix.Bt601 ? ColorMatrix.Bt601 : ColorMatrix.Bt709, fullRange != 0));
    }

    /// Status reply with no payload when status is 0; otherwise the message follows.
    public static void WriteStatus(Stream stream, int status, string? message = null)
    {
        WriteInt32(stream, status);
        if (status != 0)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(message ?? "");
            WriteInt32(stream, bytes.Length);
            stream.Write(bytes, 0, bytes.Length);
        }
        stream.Flush();
    }

    /// Reads a status reply. On failure the message is returned; on success message is null.
    public static int ReadStatus(Stream stream, out string? message)
    {
        int status = ReadInt32(stream);
        message = status == 0 ? null : ReadMessage(stream);
        return status;
    }

    public static void WriteFrameRequest(Stream stream, double timestampMs, double outTimestampMs,
        ReadOnlySpan<byte> frame)
    {
        Span<byte> header = stackalloc byte[16];
        BinaryPrimitives.WriteDoubleLittleEndian(header[..8], timestampMs);
        BinaryPrimitives.WriteDoubleLittleEndian(header[8..], outTimestampMs);
        stream.Write(header);
        stream.Write(frame);
        stream.Flush();
    }

    /// Reads the header of a frame request. Returns false when the input ended cleanly before it.
    public static bool ReadFrameHeader(Stream stream, out double timestampMs, out double outTimestampMs)
    {
        Span<byte> header = stackalloc byte[16];
        int total = 0;
        while (total < header.Length)
        {
            int n = stream.Read(header[total..]);
            if (n == 0)
            {
                if (total == 0)
                {
                    timestampMs = 0;
                    outTimestampMs = 0;
                    return false;
                }
                throw new EndOfStreamException("La entrada FRUC terminó a mitad de una cabecera.");
            }
            total += n;
        }
        timestampMs = BinaryPrimitives.ReadDoubleLittleEndian(header[..8]);
        outTimestampMs = BinaryPrimitives.ReadDoubleLittleEndian(header[8..]);
        return true;
    }

    public static void WriteFrameResponse(Stream stream, bool repeated, ReadOnlySpan<byte> frame)
    {
        WriteInt32(stream, 0);
        WriteInt32(stream, repeated ? 1 : 0);
        stream.Write(frame);
        stream.Flush();
    }

    /// Reads a frame reply. An empty pixels span means a skip was sent: no payload is expected after a 0 status.
    /// A non-zero status carries the message in message; otherwise repeated tells whether the frame was repeated.
    public static int ReadFrameResponse(Stream stream, Span<byte> pixels, out bool repeated, out string? message)
    {
        int status = ReadInt32(stream);
        repeated = false;
        message = null;
        if (status != 0)
        {
            message = ReadMessage(stream);
            return status;
        }
        if (pixels.Length > 0)
        {
            repeated = ReadInt32(stream) != 0;
            ReadExactly(stream, pixels);
        }
        return 0;
    }

    public static void ReadExactly(Stream stream, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer[total..]);
            if (n == 0) throw new EndOfStreamException("La conexión con el auxiliar FRUC se cerró.");
            total += n;
        }
    }

    private static string ReadMessage(Stream stream)
    {
        int length = ReadInt32(stream);
        if (length < 0 || length > MaxMessageBytes)
            throw new InvalidDataException("Mensaje FRUC demasiado largo o no válido.");
        var bytes = new byte[length];
        ReadExactly(stream, bytes);
        return Encoding.UTF8.GetString(bytes);
    }

    private static void WriteInt32(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static int ReadInt32(Stream stream)
    {
        Span<byte> bytes = stackalloc byte[4];
        ReadExactly(stream, bytes);
        return BinaryPrimitives.ReadInt32LittleEndian(bytes);
    }
}
