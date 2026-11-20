using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class FfmpegLocatorTests : IDisposable
{
    private readonly TestMedia _media = new();

    [Fact]
    public void Prefers_app_folder()
    {
        string folder = Path.Combine(_media.Dir, "ffmpeg");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "ffmpeg.exe"), "no es un ejecutable");

        string found = FfmpegLocator.Find("ffmpeg.exe", _media.Dir);

        Assert.Equal(Path.Combine(folder, "ffmpeg.exe"), found);
    }

    [Fact]
    public void Falls_back_to_path()
    {
        string found = FfmpegLocator.Find("ffmpeg.exe", _media.Dir);

        Assert.True(File.Exists(found));
    }

    [Fact]
    public void Missing_throws()
    {
        var ex = Assert.Throws<EngineException>(() => FfmpegLocator.Find("no-existe-xyz.exe", _media.Dir));

        Assert.Contains("ffmpeg", ex.Message);
    }

    public void Dispose() => _media.Dispose();
}
