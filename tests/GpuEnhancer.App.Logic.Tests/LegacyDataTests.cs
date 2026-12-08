using GpuEnhancer.App.Logic;
using Xunit;

namespace GpuEnhancer.App.Logic.Tests;

public sealed class LegacyDataTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Copies_old_settings_when_the_new_file_is_missing()
    {
        string oldPath = _temp.File("RtxEnhancer", "settings.json");
        string newPath = _temp.File("GpuEnhancer", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        File.WriteAllText(oldPath, "{\"batchFolder\":\"D:\\Fotos\"}");

        Assert.True(LegacyData.CopySettings(oldPath, newPath));

        Assert.Equal(File.ReadAllText(oldPath), File.ReadAllText(newPath));
    }

    [Fact]
    public void Does_not_overwrite_an_existing_new_file()
    {
        string oldPath = _temp.File("RtxEnhancer", "settings.json");
        string newPath = _temp.File("GpuEnhancer", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(newPath)!);
        File.WriteAllText(oldPath, "old");
        File.WriteAllText(newPath, "new");

        Assert.False(LegacyData.CopySettings(oldPath, newPath));

        Assert.Equal("new", File.ReadAllText(newPath));
    }

    [Fact]
    public void Missing_old_file_returns_false_without_throwing()
    {
        string oldPath = _temp.File("RtxEnhancer", "settings.json");
        string newPath = _temp.File("GpuEnhancer", "settings.json");

        Assert.False(LegacyData.CopySettings(oldPath, newPath));

        Assert.False(File.Exists(newPath));
    }
}
