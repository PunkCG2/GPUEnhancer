using GpuEnhancer.App.Services;
using Xunit;

namespace GpuEnhancer.App.Tests;

public sealed class PreviewFoldersTests : IDisposable
{
    private readonly string _parent = Path.Combine(Path.GetTempPath(), "gpuenh-preview-folders-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_parent)) Directory.Delete(_parent, recursive: true);
    }

    private string Folder(string name, string file = "a.png")
    {
        string folder = Path.Combine(_parent, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, file), "x");
        return folder;
    }

    [Fact]
    public void Folder_of_a_running_process_is_kept_and_the_rest_is_removed()
    {
        string running = Folder("100");
        string dead = Folder("200");
        string foreign = Folder("no-es-un-id");
        string loose = Path.Combine(_parent, "viejo.png");
        File.WriteAllText(loose, "x");

        PreviewFolders.RemoveStale(_parent, id => id == 100);

        Assert.True(File.Exists(Path.Combine(running, "a.png")));
        Assert.False(Directory.Exists(dead));
        Assert.False(Directory.Exists(foreign));
        Assert.False(File.Exists(loose));
    }

    [Fact]
    public void Parent_is_removed_only_when_empty()
    {
        Folder("100");
        PreviewFolders.RemoveParentIfEmpty(_parent);
        Assert.True(Directory.Exists(_parent));

        Directory.Delete(Path.Combine(_parent, "100"), recursive: true);
        PreviewFolders.RemoveParentIfEmpty(_parent);
        Assert.False(Directory.Exists(_parent));
    }

    [Fact]
    public void Missing_parent_is_not_an_error() =>
        PreviewFolders.RemoveStale(Path.Combine(_parent, "no-existe"), _ => false);

    [Fact]
    public void Each_process_has_its_own_folder()
    {
        Assert.NotEqual(PreviewFolders.ForProcess(_parent, 1), PreviewFolders.ForProcess(_parent, 2));
        Assert.EndsWith(Environment.ProcessId.ToString(), PreviewFolders.ForCurrentProcess);
        Assert.StartsWith(PreviewFolders.Parent, PreviewFolders.ForCurrentProcess);
    }

    [Fact]
    public void This_process_runs_and_an_unused_id_does_not()
    {
        Assert.True(PreviewFolders.IsThisProgramRunning(Environment.ProcessId));
        Assert.False(PreviewFolders.IsThisProgramRunning(int.MaxValue - 7));
    }
}
