using GpuEnhancer.App.Logic;
using Xunit;

namespace GpuEnhancer.App.Logic.Tests;

public sealed class PathExpanderTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Files_kept_in_order()
    {
        string b = _temp.File("b.png");
        string a = _temp.File("a.mp4");
        File.WriteAllText(b, "x");
        File.WriteAllText(a, "x");

        Assert.Equal([b, a], PathExpander.Expand([b, a]));
    }

    [Fact]
    public void Folder_direct_files_sorted_by_name()
    {
        string folder = _temp.File("lote");
        Directory.CreateDirectory(folder);
        string c = Path.Combine(folder, "c.mp4");
        string a = Path.Combine(folder, "A.png");
        string b = Path.Combine(folder, "b.png");
        File.WriteAllText(c, "x");
        File.WriteAllText(a, "x");
        File.WriteAllText(b, "x");

        Assert.Equal([a, b, c], PathExpander.Expand([folder]));
    }

    [Fact]
    public void Folder_expansion_is_not_recursive()
    {
        string folder = _temp.File("lote");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        string top = Path.Combine(folder, "top.png");
        File.WriteAllText(top, "x");
        File.WriteAllText(Path.Combine(folder, "sub", "inner.png"), "x");

        Assert.Equal([top], PathExpander.Expand([folder]));
    }

    [Fact]
    public void Missing_paths_are_dropped()
    {
        string file = _temp.File("ok.png");
        File.WriteAllText(file, "x");

        Assert.Equal([file], PathExpander.Expand([_temp.File("no-existe.png"), file]));
    }

    [Fact]
    public void Mixed_files_and_folders()
    {
        string first = _temp.File("1.png");
        string folder = _temp.File("carpeta");
        Directory.CreateDirectory(folder);
        string inside = Path.Combine(folder, "x.mp4");
        string last = _temp.File("2.png");
        File.WriteAllText(first, "x");
        File.WriteAllText(inside, "x");
        File.WriteAllText(last, "x");

        Assert.Equal([first, inside, last], PathExpander.Expand([first, folder, last]));
    }

    [Fact]
    public void Duplicates_are_kept()
    {
        string file = _temp.File("dup.png");
        File.WriteAllText(file, "x");

        Assert.Equal([file, file], PathExpander.Expand([file, file]));
    }
}
