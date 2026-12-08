using System.Diagnostics;
using System.Globalization;
using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

public sealed class IccProfileTests : IDisposable
{
    private const string RealProfilePath = @"C:\Windows\System32\spool\drivers\color\sRGB Color Space Profile.icm";

    private readonly TestMedia _media = TestMedia.WithSamples();

    private string Out(string name) => Path.Combine(_media.Dir, name);

    // A deterministic 140000-byte profile: three JPEG APP2 segments, not a valid ICC file (the bytes are never read).
    private static byte[] SyntheticProfile()
    {
        var p = new byte[140000];
        for (int i = 0; i < p.Length; i++)
            p[i] = (byte)(i * 31 + i / 7);
        return p;
    }

    // The real sRGB profile from Windows, or null when this machine does not have it.
    private static byte[]? RealProfile() => File.Exists(RealProfilePath) ? File.ReadAllBytes(RealProfilePath) : null;

    private static void SkipNote(string what) =>
        Console.WriteLine($"SKIPPED {what}: the file '{RealProfilePath}' is missing.");

    public static IEnumerable<object[]> Formats() =>
    [
        [ImageFormat.Png, "png"],
        [ImageFormat.Jpg, "jpg"],
        [ImageFormat.WebP, "webp"],
    ];

    // ---- Byte round trip with the synthetic profile ----

    [Theory]
    [InlineData(ImageFormat.Png, true, false, "a.png")]
    [InlineData(ImageFormat.Png, false, false, "b.png")]
    [InlineData(ImageFormat.Jpg, false, false, "c.jpg")]
    [InlineData(ImageFormat.WebP, false, false, "d.webp")]
    [InlineData(ImageFormat.WebP, true, false, "e.webp")]
    [InlineData(ImageFormat.WebP, false, true, "f.webp")]
    [InlineData(ImageFormat.WebP, true, true, "g.webp")]
    public void Read_gives_back_the_same_bytes_after_encode(ImageFormat format, bool keepAlpha, bool lossless, string name)
    {
        RgbaImage img = ImageIo.Decode(keepAlpha ? _media.AlphaPng : _media.OpaquePng);
        byte[] profile = SyntheticProfile();
        string path = Out(name);

        ImageIo.Encode(path, img, format, 80, keepAlpha, lossless: lossless, iccProfile: profile);

        Assert.Equal(profile, IccProfile.Read(path, format));
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void Read_returns_null_without_profile(ImageFormat format, string ext)
    {
        RgbaImage img = ImageIo.Decode(_media.OpaquePng);
        string path = Out("plain." + ext);

        ImageIo.Encode(path, img, format, 80, keepAlpha: false);

        Assert.Null(IccProfile.Read(path, format));
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void Probe_and_decode_still_work_with_profile(ImageFormat format, string ext)
    {
        RgbaImage img = ImageIo.Decode(_media.AlphaPng);
        string path = Out("probe." + ext);

        ImageIo.Encode(path, img, format, 100, keepAlpha: true, lossless: true, iccProfile: SyntheticProfile());

        ImageInfo info = ImageIo.Probe(path);
        Assert.Equal((64, 48), (info.Width, info.Height));
        Assert.Equal(format, info.Format);
        // JPG has no alpha: the encoder drops it.
        Assert.Equal(format != ImageFormat.Jpg, info.HasAlpha);
    }

    [Theory]
    [InlineData(true, "alpha-flag.webp")]
    [InlineData(false, "no-alpha-flag.webp")]
    public void Lossless_webp_keeps_the_alpha_flag_when_it_becomes_extended(bool keepAlpha, string name)
    {
        RgbaImage img = ImageIo.Decode(keepAlpha ? _media.AlphaPng : _media.OpaquePng);
        string path = Out(name);

        ImageIo.Encode(path, img, ImageFormat.WebP, 100, keepAlpha, lossless: true, iccProfile: SyntheticProfile());

        // RIFF header (12 bytes), then the VP8X chunk header (8 bytes): its first data byte holds the flags.
        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal("VP8X", System.Text.Encoding.ASCII.GetString(bytes, 12, 4));
        Assert.Equal(0x20, bytes[20] & 0x20);
        Assert.Equal(keepAlpha ? 0x10 : 0, bytes[20] & 0x10);
    }

    [Theory]
    [InlineData(ImageFormat.Png, "pixels.png")]
    [InlineData(ImageFormat.WebP, "pixels.webp")]
    public void Lossless_pixels_are_the_same_with_and_without_profile(ImageFormat format, string name)
    {
        RgbaImage img = ImageIo.Decode(_media.AlphaPng);
        string plain = Out("plain_" + name);
        string tagged = Out("tagged_" + name);

        ImageIo.Encode(plain, img, format, 100, keepAlpha: true, lossless: true);
        ImageIo.Encode(tagged, img, format, 100, keepAlpha: true, lossless: true, iccProfile: SyntheticProfile());

        Assert.Equal(ImageIo.Decode(plain).Pixels, ImageIo.Decode(tagged).Pixels);
    }

    [Theory]
    [InlineData(ImageFormat.Png, "re.png")]
    [InlineData(ImageFormat.Jpg, "re.jpg")]
    [InlineData(ImageFormat.WebP, "re.webp")]
    public void Embed_again_replaces_the_profile(ImageFormat format, string name)
    {
        RgbaImage img = ImageIo.Decode(_media.OpaquePng);
        string path = Out(name);
        byte[] first = SyntheticProfile();
        byte[] second = first.Reverse().ToArray();

        ImageIo.Encode(path, img, format, 80, keepAlpha: false, iccProfile: first);
        IccProfile.Embed(path, format, second, 64, 48);

        Assert.Equal(second, IccProfile.Read(path, format));
        Assert.Equal((64, 48), (ImageIo.Probe(path).Width, ImageIo.Probe(path).Height));
    }

    [Theory]
    [InlineData(ImageFormat.Png, "bad.png")]
    [InlineData(ImageFormat.Jpg, "bad.jpg")]
    [InlineData(ImageFormat.WebP, "bad.webp")]
    public void Read_returns_null_for_a_damaged_file(ImageFormat format, string name)
    {
        string path = Out(name);
        File.WriteAllText(path, "esto no es una imagen con perfil");

        Assert.Null(IccProfile.Read(path, format));
    }

    [Fact]
    public void Read_returns_null_for_a_truncated_jpeg_profile()
    {
        RgbaImage img = ImageIo.Decode(_media.OpaquePng);
        string path = Out("cut.jpg");
        ImageIo.Encode(path, img, ImageFormat.Jpg, 80, keepAlpha: false, iccProfile: SyntheticProfile());

        byte[] bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, bytes[..(bytes.Length / 3)]);

        // Either no profile or a short one is wrong: the reader must not throw.
        byte[]? read = IccProfile.Read(path, ImageFormat.Jpg);
        Assert.True(read is null || read.Length < 140000);
    }

    // ---- Real sRGB profile from Windows ----

    [Theory]
    [MemberData(nameof(Formats))]
    public void Real_profile_is_kept(ImageFormat format, string ext)
    {
        byte[]? profile = RealProfile();
        if (profile is null) { SkipNote("Real_profile_is_kept"); return; }

        RgbaImage img = ImageIo.Decode(_media.OpaquePng);
        string path = Out("real." + ext);

        ImageIo.Encode(path, img, format, 90, keepAlpha: false, iccProfile: profile);

        Assert.Equal(profile, IccProfile.Read(path, format));
    }

    [Theory]
    [InlineData(ImageFormat.Png, "ffprobe.png")]
    [InlineData(ImageFormat.Jpg, "ffprobe.jpg")]
    [InlineData(ImageFormat.WebP, "ffprobe.webp")]
    public void Ffprobe_reports_the_icc_side_data(ImageFormat format, string name)
    {
        byte[]? profile = RealProfile();
        if (profile is null) { SkipNote("Ffprobe_reports_the_icc_side_data"); return; }

        RgbaImage img = ImageIo.Decode(_media.OpaquePng);
        string path = Out(name);
        ImageIo.Encode(path, img, format, 90, keepAlpha: false, iccProfile: profile);

        string text = FfprobeFrames(path);

        // PNG and JPG are the formats ffmpeg's decoders export as ICC side data. WebP is only logged.
        if (format == ImageFormat.WebP)
            Console.WriteLine("ffprobe WebP side data: " + (text.Contains("ICC", StringComparison.OrdinalIgnoreCase) ? "ICC" : "none"));
        else
            Assert.Contains("ICC", text, StringComparison.OrdinalIgnoreCase);
    }

    private static string FfprobeFrames(string path)
    {
        var psi = new ProcessStartInfo(FfmpegLocator.Find("ffprobe.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string a in new[] { "-v", "error", "-select_streams", "v", "-show_frames", "-of", "default", path })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar ffprobe.");
        string text = p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        return text;
    }

    // ---- ImageProcessor end to end (fake core) ----

    [Theory]
    [InlineData(ImageFormat.Png, "proc.png", false)]
    [InlineData(ImageFormat.Jpg, "proc.jpg", true)]
    public void Processor_keeps_the_source_profile(ImageFormat outFormat, string name, bool convert)
    {
        byte[]? profile = RealProfile();
        if (profile is null) { SkipNote("Processor_keeps_the_source_profile"); return; }

        string source = Out("source_icc.png");
        ImageIo.Encode(source, ImageIo.Decode(_media.OpaquePng), ImageFormat.Png, 92, keepAlpha: false, iccProfile: profile);

        var core = new FakeCore();
        var processor = new ImageProcessor(core);
        string output = Out(name);
        processor.Process(new ImageJob(source, output, new ScaleRequest.Factor(2), 4,
            Compression: 90, OutputFormat: convert ? outFormat : null));

        Assert.Equal(outFormat, ImageIo.Probe(output).Format);
        Assert.Equal(profile, IccProfile.Read(output, outFormat));
    }

    public void Dispose() => _media.Dispose();
}
