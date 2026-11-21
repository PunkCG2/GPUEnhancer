using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class FfmpegLocatorTests : IDisposable
{
    private readonly TestMedia _media = new();

    // The order changed with M13: PATH comes before the application's own "ffmpeg\" folder. The old test that
    // expected the application copy for ffmpeg.exe is now a test of a name with no PATH copy, and ffmpeg.exe itself
    // is only found where a usable build (ffmpeg.exe and ffprobe.exe with NVENC) sits.
    [Fact]
    public void App_folder_is_used_when_path_has_no_copy()
    {
        string folder = Path.Combine(_media.Dir, "ffmpeg");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "herramienta-app-xyz.exe"), "x");

        string found = FfmpegLocator.Find("herramienta-app-xyz.exe", _media.Dir, "");

        Assert.Equal(Path.Combine(folder, "herramienta-app-xyz.exe"), found);
    }

    [Fact]
    public void Application_copy_without_ffprobe_is_not_found()
    {
        string folder = Path.Combine(_media.Dir, "ffmpeg");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "ffmpeg.exe"), "no es un ejecutable");

        Assert.Throws<EngineException>(() => FfmpegLocator.Find("ffmpeg.exe", _media.Dir, ""));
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

    [Fact]
    public void Relative_path_entries_are_skipped()
    {
        // A copy reachable only through a relative PATH entry must not be used. The folder is under the current
        // folder, so that a relative entry really points at it.
        string name = "rel-" + Guid.NewGuid().ToString("N");
        string folder = Path.Combine(Environment.CurrentDirectory, name);
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "herramienta-xyz.exe"), "no es un ejecutable");

            Assert.Throws<EngineException>(() => FfmpegLocator.Find("herramienta-xyz.exe", _media.Dir, name + ";."));
            Assert.Equal(Path.Combine(folder, "herramienta-xyz.exe"),
                FfmpegLocator.Find("herramienta-xyz.exe", _media.Dir, name + ";" + folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Path_wins_over_the_application_copy()
    {
        // Changed with M13: the application's own copy is now the fallback, after PATH.
        string onPath = Path.Combine(_media.Dir, "bin");
        Directory.CreateDirectory(onPath);
        File.WriteAllText(Path.Combine(onPath, "herramienta-abc.exe"), "x");
        Assert.Equal(Path.Combine(onPath, "herramienta-abc.exe"), FfmpegLocator.Find("herramienta-abc.exe", _media.Dir, onPath));

        string own = Path.Combine(_media.Dir, "ffmpeg");
        Directory.CreateDirectory(own);
        File.WriteAllText(Path.Combine(own, "herramienta-abc.exe"), "x");
        Assert.Equal(Path.Combine(onPath, "herramienta-abc.exe"), FfmpegLocator.Find("herramienta-abc.exe", _media.Dir, onPath));
    }

    [Fact]
    public void Cached_path_is_dropped_when_the_file_goes()
    {
        string first = Path.Combine(_media.Dir, "a");
        string second = Path.Combine(_media.Dir, "b");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        File.WriteAllText(Path.Combine(first, "herramienta-def.exe"), "x");
        File.WriteAllText(Path.Combine(second, "herramienta-def.exe"), "x");
        string path = first + ";" + second;
        Assert.Equal(Path.Combine(first, "herramienta-def.exe"), FfmpegLocator.Find("herramienta-def.exe", _media.Dir, path));

        File.Delete(Path.Combine(first, "herramienta-def.exe"));
        Assert.Equal(Path.Combine(second, "herramienta-def.exe"), FfmpegLocator.Find("herramienta-def.exe", _media.Dir, path));
    }

    public void Dispose() => _media.Dispose();
}
