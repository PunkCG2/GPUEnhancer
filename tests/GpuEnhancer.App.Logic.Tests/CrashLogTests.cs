using GpuEnhancer.App.Logic;
using Xunit;

namespace GpuEnhancer.App.Logic.Tests;

public sealed class CrashLogTests
{
    private static readonly DateTime FixedTime = new(2026, 3, 14, 9, 26, 53, 589, DateTimeKind.Local);

    [Fact]
    public void Write_creates_named_file_with_exception_details()
    {
        using var temp = new TempFolder();
        var inner = new InvalidOperationException("inner problem");
        var outer = new ApplicationException("outer problem", inner);

        string? path = CrashLog.Write(temp.Root, outer, "Dispatcher", "1.2.3", FixedTime);

        Assert.NotNull(path);
        Assert.Equal("crash-20260314-092653-589.txt", Path.GetFileName(path));
        Assert.True(File.Exists(path));
        string text = File.ReadAllText(path);
        Assert.StartsWith("GPU Enhancer crash report", text, StringComparison.Ordinal);
        Assert.Contains("Source: Dispatcher", text, StringComparison.Ordinal);
        Assert.Contains("Version: 1.2.3", text, StringComparison.Ordinal);
        Assert.Contains("ApplicationException", text, StringComparison.Ordinal);
        Assert.Contains("outer problem", text, StringComparison.Ordinal);
        Assert.Contains("inner problem", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_does_not_contain_user_name_when_message_has_none()
    {
        using var temp = new TempFolder();

        string? path = CrashLog.Write(temp.Root, new Exception("plain message"), "AppDomain", null, FixedTime);

        Assert.NotNull(path);
        string text = File.ReadAllText(path);
        Assert.DoesNotContain(Environment.UserName, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Write_returns_null_when_folder_cannot_be_created()
    {
        using var temp = new TempFolder();
        string blocker = temp.File("a-file.txt");
        File.WriteAllText(blocker, "not a folder");

        string? path = CrashLog.Write(Path.Combine(blocker, "logs"), new Exception("x"), "Task", "1.0", FixedTime);

        Assert.Null(path);
    }

    [Fact]
    public void Prune_keeps_newest_and_deletes_the_rest()
    {
        using var temp = new TempFolder();
        for (int i = 1; i <= 5; i++)
        {
            File.WriteAllText(temp.File($"crash-20260101-00000{i}-000.txt"), "x");
        }
        File.WriteAllText(temp.File("notes.txt"), "keep me");

        CrashLog.Prune(temp.Root, 2);

        string[] left = Directory.GetFiles(temp.Root).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "crash-20260101-000004-000.txt", "crash-20260101-000005-000.txt", "notes.txt" }, left);
    }

    [Fact]
    public void Prune_on_missing_folder_does_nothing_and_does_not_throw()
    {
        using var temp = new TempFolder();

        CrashLog.Prune(temp.File("missing"), 5);

        Assert.False(Directory.Exists(temp.File("missing")));
    }

    [Fact]
    public void Default_folder_is_under_local_application_data()
    {
        string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GpuEnhancer", "logs");

        Assert.Equal(expected, CrashLog.DefaultFolder);
    }

    [Fact]
    public void Profile_folder_in_a_message_is_not_written()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var error = new InvalidOperationException("No se pudo abrir " + Path.Combine(profile, "Videos", "clip.mp4"));

        using var temp = new TempFolder();
        string? path = CrashLog.Write(temp.Root, error, "Dispatcher", "1.0.0.0", FixedTime);

        Assert.NotNull(path);
        string text = File.ReadAllText(path!);
        Assert.DoesNotContain(profile, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("%USERPROFILE%", text);
        Assert.Contains("clip.mp4", text);
    }
}
