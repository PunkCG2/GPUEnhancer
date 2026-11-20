using RtxEnhancer.App.Logic;
using Xunit;

namespace RtxEnhancer.App.Logic.Tests;

public sealed class BatchOutputPlannerTests
{
    private static BatchOutputPlanner Planner(
        IEnumerable<string>? files = null,
        IEnumerable<string>? directories = null,
        IEnumerable<string>? readOnly = null)
    {
        var fileSet = new HashSet<string>(files ?? [], StringComparer.OrdinalIgnoreCase);
        var dirSet = new HashSet<string>(directories ?? [], StringComparer.OrdinalIgnoreCase);
        var readOnlySet = new HashSet<string>(readOnly ?? [], StringComparer.OrdinalIgnoreCase);
        return new BatchOutputPlanner(
            fileExists: fileSet.Contains,
            directoryExists: dirSet.Contains,
            canWrite: p => !readOnlySet.Contains(p));
    }

    [Fact]
    public void Subfolders_are_exact()
    {
        Assert.Equal("Img", BatchOutputPlanner.SubfolderFor(OutputKind.Image));
        Assert.Equal("Video", BatchOutputPlanner.SubfolderFor(OutputKind.Video));
    }

    [Fact]
    public void Resolve_video_in_video_folder()
    {
        string result = Planner().Resolve(@"D:\out", OutputKind.Video, "clip_2x.mp4", [], []);

        Assert.Equal(@"D:\out\Video\clip_2x.mp4", result);
    }

    [Fact]
    public void Resolve_image_in_img_folder()
    {
        string result = Planner().Resolve(@"D:\out", OutputKind.Image, "foto_2x.jpg", [], []);

        Assert.Equal(@"D:\out\Img\foto_2x.jpg", result);
    }

    [Fact]
    public void Resolve_adds_counter_when_file_exists()
    {
        var planner = Planner(files: [@"D:\out\Video\clip_2x.mp4"]);
        Assert.Equal(@"D:\out\Video\clip_2x (2).mp4",
            planner.Resolve(@"D:\out", OutputKind.Video, "clip_2x.mp4", [], []));

        var planner2 = Planner(files: [@"D:\out\Video\clip_2x.mp4", @"D:\out\Video\clip_2x (2).mp4"]);
        Assert.Equal(@"D:\out\Video\clip_2x (3).mp4",
            planner2.Resolve(@"D:\out", OutputKind.Video, "clip_2x.mp4", [], []));
    }

    [Fact]
    public void Resolve_skips_reserved_names_in_any_case()
    {
        string result = Planner().Resolve(@"D:\out", OutputKind.Video, "clip_2x.mp4",
            [@"d:\OUT\video\CLIP_2X.MP4"], []);

        Assert.Equal(@"D:\out\Video\clip_2x (2).mp4", result);
    }

    [Fact]
    public void Resolve_never_returns_an_input_path()
    {
        string result = Planner().Resolve(@"D:\out", OutputKind.Video, "clip_2x.mp4",
            [], [@"D:\out\Video\clip_2x.mp4"]);

        Assert.Equal(@"D:\out\Video\clip_2x (2).mp4", result);
    }

    [Fact]
    public void Resolve_handles_names_with_several_dots()
    {
        string result = Planner(files: [@"D:\out\Img\a.b.c.png"])
            .Resolve(@"D:\out", OutputKind.Image, "a.b.c.png", [], []);

        Assert.Equal(@"D:\out\Img\a.b.c (2).png", result);
    }

    [Fact]
    public void Resolve_handles_names_without_extension()
    {
        string result = Planner(files: [@"D:\out\Img\foto"])
            .Resolve(@"D:\out", OutputKind.Image, "foto", [], []);

        Assert.Equal(@"D:\out\Img\foto (2)", result);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(@"a\b.mp4")]
    [InlineData("a/b.mp4")]
    public void Resolve_rejects_bad_names(string fileName)
    {
        Assert.Throws<ArgumentException>(() =>
            Planner().Resolve(@"D:\out", OutputKind.Video, fileName, [], []));
    }

    [Fact]
    public void Validate_rejects_null_or_empty()
    {
        var planner = Planner();

        Assert.NotNull(planner.ValidateBatchFolder(null));
        Assert.NotNull(planner.ValidateBatchFolder(""));
    }

    [Fact]
    public void Validate_rejects_relative_path()
    {
        Assert.NotNull(Planner().ValidateBatchFolder(@"relativa\x"));
    }

    [Fact]
    public void Validate_accepts_existing_writable_folder()
    {
        var planner = Planner(directories: [@"D:\out"]);

        Assert.Null(planner.ValidateBatchFolder(@"D:\out"));
    }

    [Fact]
    public void Validate_rejects_existing_read_only_folder()
    {
        var planner = Planner(directories: [@"D:\out"], readOnly: [@"D:\out"]);

        Assert.NotNull(planner.ValidateBatchFolder(@"D:\out"));
    }

    [Fact]
    public void Validate_accepts_missing_folder_with_writable_parent()
    {
        var planner = Planner(directories: [@"D:\out"]);

        Assert.Null(planner.ValidateBatchFolder(@"D:\out\nuevo"));
    }

    [Fact]
    public void Validate_rejects_missing_folder_without_existing_ancestor()
    {
        var planner = Planner();

        Assert.NotNull(planner.ValidateBatchFolder(@"Z:\no\existe"));
    }

    [Fact]
    public void Validate_rejects_missing_folder_with_read_only_parent()
    {
        var planner = Planner(directories: [@"D:\out"], readOnly: [@"D:\out"]);

        Assert.NotNull(planner.ValidateBatchFolder(@"D:\out\nuevo"));
    }

    [Fact]
    public void Constructor_rejects_null_functions()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new BatchOutputPlanner(null!, _ => false, _ => true));
    }
}
