using RtxEnhancer.App.Logic;
using Xunit;

namespace RtxEnhancer.App.Logic.Tests;

public sealed class RecentFoldersTests
{
    [Fact]
    public void New_folder_goes_first() =>
        Assert.Equal(new[] { @"D:\b", @"D:\a" }, RecentFolders.Add([@"D:\a"], @"D:\b"));

    [Fact]
    public void Known_folder_moves_to_the_front_without_repeating()
    {
        IReadOnlyList<string> list = RecentFolders.Add([@"D:\a", @"D:\b", @"D:\c"], @"d:\B\");

        Assert.Equal(new[] { @"d:\B\", @"D:\a", @"D:\c" }, list);
    }

    [Fact]
    public void Drive_root_and_a_folder_in_it_are_two_entries() =>
        Assert.Equal(2, RecentFolders.Add([@"D:\"], @"D:\datos").Count);

    [Fact]
    public void Empty_folder_adds_nothing_and_null_list_is_empty()
    {
        Assert.Empty(RecentFolders.Add(null, "  "));
        Assert.Equal(new[] { @"D:\a" }, RecentFolders.Add([@"D:\a", " "], null));
    }

    [Fact]
    public void List_is_cut_at_the_maximum()
    {
        IReadOnlyList<string> list = [];
        for (int i = 0; i < 20; i++)
        {
            list = RecentFolders.Add(list, @"D:\c" + i);
        }

        Assert.Equal(RecentFolders.Max, list.Count);
        Assert.Equal(@"D:\c19", list[0]);
        Assert.Equal(@"D:\c12", list[^1]);
    }
}

// The recent folders in the settings file.
public sealed class RecentFoldersInSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rtxenh-recent-" + Guid.NewGuid().ToString("N"));

    public RecentFoldersInSettingsTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string File_ => Path.Combine(_dir, "settings.json");

    [Fact]
    public void Roundtrip_in_order()
    {
        var store = new JsonSettingsStore(File_);
        store.Save(new StoredSettings("A", true, null, [@"D:\Uno", @"D:\Dos ñandú", @"E:\Tres"]));

        Assert.Equal(new[] { @"D:\Uno", @"D:\Dos ñandú", @"E:\Tres" }, store.Load().RecentBatchFolders);
    }

    [Fact]
    public void Absent_or_not_a_list_is_null()
    {
        File.WriteAllText(File_, """{"batchFolder":"X","openFolderWhenDone":false}""");
        Assert.Null(new JsonSettingsStore(File_).Load().RecentBatchFolders);

        File.WriteAllText(File_, """{"batchFolder":"X","recentBatchFolders":"D:\\a"}""");
        Assert.Null(new JsonSettingsStore(File_).Load().RecentBatchFolders);
    }

    [Fact]
    public void Bad_entries_and_duplicates_are_skipped_and_the_list_stops_at_the_maximum()
    {
        string many = string.Join(",", Enumerable.Range(1, 12).Select(i => "\"D:\\\\c" + i + "\""));
        File.WriteAllText(File_, """{"recentBatchFolders":[7,"","D:\\a",null,"d:\\A\\",""" + many + "]}");

        IReadOnlyList<string>? recent = new JsonSettingsStore(File_).Load().RecentBatchFolders;

        Assert.NotNull(recent);
        Assert.Equal(RecentFolders.Max, recent!.Count);
        Assert.Equal(@"D:\a", recent[0]);
        Assert.Equal(@"D:\c1", recent[1]);
    }
}
