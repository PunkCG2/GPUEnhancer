using GpuEnhancer.Engine;
using GpuEnhancer.FakeWorker;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

// Runs FrucWorkerHost in process on memory streams: requests in, responses out.
public sealed class FrucWorkerProtocolTests
{
    private const int Width = 2, Height = 2;            // RGBA8: 16 bytes per frame
    private static readonly ColorSpace Bt709 = new(ColorMatrix.Bt709, false);

    private static byte[] Frame(byte value) => Enumerable.Repeat(value, 16).ToArray();

    private static MemoryStream Requests(Action<MemoryStream> write)
    {
        var stream = new MemoryStream();
        write(stream);
        stream.Position = 0;
        return stream;
    }

    private static MemoryStream Responses(MemoryStream output)
    {
        output.Position = 0;
        return output;
    }

    [Fact]
    public void Handshake_ok()
    {
        MemoryStream input = Requests(s => FrucWorkerProtocol.WriteStartup(s, Width, Height, PixelFormat.Rgba8, Bt709));
        var output = new MemoryStream();

        int code = FrucWorkerHost.Run(input, output, (w, h, f, cs) => new FakeFruc(w, h, f, cs));

        Assert.Equal(0, code);
        Assert.Equal(0, FrucWorkerProtocol.ReadStatus(Responses(output), out string? message));
        Assert.Null(message);
    }

    [Fact]
    public void Handshake_bad_magic()
    {
        var bytes = new MemoryStream();
        FrucWorkerProtocol.WriteStartup(bytes, Width, Height, PixelFormat.Rgba8, Bt709);
        byte[] raw = bytes.ToArray();
        raw[0] = 0;   // magic no longer matches
        var output = new MemoryStream();

        int code = FrucWorkerHost.Run(new MemoryStream(raw), output, (w, h, f, cs) => new FakeFruc(w, h, f, cs));

        Assert.Equal(1, code);
        Assert.NotEqual(0, FrucWorkerProtocol.ReadStatus(Responses(output), out string? message));
        Assert.False(string.IsNullOrEmpty(message));
    }

    [Fact]
    public void Handshake_create_fails()
    {
        const string text = "No se pudo crear: ñandú ó";
        MemoryStream input = Requests(s => FrucWorkerProtocol.WriteStartup(s, Width, Height, PixelFormat.Rgba8, Bt709));
        var output = new MemoryStream();

        int code = FrucWorkerHost.Run(input, output,
            (_, _, _, _) => throw new InvalidOperationException(text));

        Assert.Equal(1, code);
        Assert.NotEqual(0, FrucWorkerProtocol.ReadStatus(Responses(output), out string? message));
        Assert.Equal(text, message);
    }

    [Fact]
    public void Clean_end()
    {
        // Closing the input after the handshake ends the worker with code 0.
        MemoryStream input = Requests(s => FrucWorkerProtocol.WriteStartup(s, Width, Height, PixelFormat.Rgba8, Bt709));
        var output = new MemoryStream();

        Assert.Equal(0, FrucWorkerHost.Run(input, output, (w, h, f, cs) => new FakeFruc(w, h, f, cs)));

        MemoryStream reader = Responses(output);
        Assert.Equal(0, FrucWorkerProtocol.ReadStatus(reader, out _));
        Assert.Equal(reader.Length, reader.Position);
    }

    [Fact]
    public void Frame_roundtrip()
    {
        MemoryStream input = Requests(s =>
        {
            FrucWorkerProtocol.WriteStartup(s, Width, Height, PixelFormat.Rgba8, Bt709);
            FrucWorkerProtocol.WriteFrameRequest(s, 0, double.NaN, Frame(0));     // first frame: skip
            FrucWorkerProtocol.WriteFrameRequest(s, 1000, 500, Frame(200));       // midpoint
        });
        var output = new MemoryStream();

        Assert.Equal(0, FrucWorkerHost.Run(input, output, (w, h, f, cs) => new FakeFruc(w, h, f, cs)));

        MemoryStream reader = Responses(output);
        Assert.Equal(0, FrucWorkerProtocol.ReadStatus(reader, out _));
        Assert.Equal(0, FrucWorkerProtocol.ReadFrameResponse(reader, Span<byte>.Empty, out bool skipRepeated, out _));
        Assert.False(skipRepeated);

        var pixels = new byte[16];
        Assert.Equal(0, FrucWorkerProtocol.ReadFrameResponse(reader, pixels, out bool repeated, out _));
        Assert.False(repeated);
        Assert.All(pixels, b => Assert.Equal(100, b));
        Assert.Equal(reader.Length, reader.Position);
    }

    [Fact]
    public void Skip_frame()
    {
        // Two skips and then an interpolation: the responses to the skips carry no payload, so the
        // interpolation response is read at the right offset.
        MemoryStream input = Requests(s =>
        {
            FrucWorkerProtocol.WriteStartup(s, Width, Height, PixelFormat.Rgba8, Bt709);
            FrucWorkerProtocol.WriteFrameRequest(s, 0, double.NaN, Frame(0));
            FrucWorkerProtocol.WriteFrameRequest(s, 1000, double.NaN, Frame(200));
            FrucWorkerProtocol.WriteFrameRequest(s, 2000, 1500, Frame(100));
        });
        var output = new MemoryStream();

        Assert.Equal(0, FrucWorkerHost.Run(input, output, (w, h, f, cs) => new FakeFruc(w, h, f, cs)));

        MemoryStream reader = Responses(output);
        Assert.Equal(0, FrucWorkerProtocol.ReadStatus(reader, out _));
        Assert.Equal(0, FrucWorkerProtocol.ReadFrameResponse(reader, Span<byte>.Empty, out _, out _));
        Assert.Equal(0, FrucWorkerProtocol.ReadFrameResponse(reader, Span<byte>.Empty, out _, out _));
        var pixels = new byte[16];
        Assert.Equal(0, FrucWorkerProtocol.ReadFrameResponse(reader, pixels, out _, out _));
        Assert.All(pixels, b => Assert.Equal(150, b));   // halfway between 200 and 100
        Assert.Equal(reader.Length, reader.Position);
    }

    [Fact]
    public void Process_error()
    {
        MemoryStream input = Requests(s =>
        {
            FrucWorkerProtocol.WriteStartup(s, Width, Height, PixelFormat.Rgba8, Bt709);
            FrucWorkerProtocol.WriteFrameRequest(s, 0, double.NaN, Frame(0));
            FrucWorkerProtocol.WriteFrameRequest(s, 1000, 500, Frame(10));
            FrucWorkerProtocol.WriteFrameRequest(s, 2000, 1500, Frame(20));
            FrucWorkerProtocol.WriteFrameRequest(s, 3000, 2500, Frame(30));   // fails
        });
        var output = new MemoryStream();

        int code = FrucWorkerHost.Run(input, output,
            (w, h, f, cs) => new FaultyFruc(new FakeFruc(w, h, f, cs), failAt: 3, hangAt: -1));

        Assert.Equal(1, code);
        MemoryStream reader = Responses(output);
        Assert.Equal(0, FrucWorkerProtocol.ReadStatus(reader, out _));
        Assert.Equal(0, FrucWorkerProtocol.ReadFrameResponse(reader, Span<byte>.Empty, out _, out _));
        Assert.Equal(0, FrucWorkerProtocol.ReadFrameResponse(reader, new byte[16], out _, out _));
        Assert.Equal(0, FrucWorkerProtocol.ReadFrameResponse(reader, new byte[16], out _, out _));
        int status = FrucWorkerProtocol.ReadFrameResponse(reader, new byte[16], out _, out string? message);
        Assert.NotEqual(0, status);
        Assert.Contains("fallo programado", message);
    }
}
