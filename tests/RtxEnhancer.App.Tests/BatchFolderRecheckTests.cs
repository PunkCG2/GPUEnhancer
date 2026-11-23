using System.Globalization;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;
using RtxEnhancer.App.ViewModels;
using Xunit;

namespace RtxEnhancer.App.Tests;

// The batch folder is checked again when the run starts, when it is set again (even to the same text) and when the
// language changes. The planner is the real one over a fake disk, so a folder can go missing and come back.
public sealed class BatchFolderRecheckTests
{
    private const string Batch = @"C:\x\salida";
    private const string Parent = @"C:\x";

    // The folders the test says exist. A missing folder can be created when its parent exists.
    private sealed class DiskPlanner(Localizer localizer) : IOutputPlanner
    {
        private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> Directories => _directories;

        // The real rules of the planner, with the folders of this test instead of the disk.
        private BatchOutputPlanner Disk() =>
            new(_ => false, path => _directories.Contains(path), _ => true, localizer);

        public string SubfolderFor(MediaKind kind) => kind == MediaKind.Image ? "Img" : "Video";

        public string? ValidateBatchFolder(string? folder) => Disk().ValidateBatchFolder(folder);

        public string Resolve(string batchFolder, MediaKind kind, string fileName,
            IReadOnlyCollection<string> reserved, IReadOnlyCollection<string> inputPaths) =>
            Disk().Resolve(batchFolder, kind == MediaKind.Image ? OutputKind.Image : OutputKind.Video, fileName,
                reserved, inputPaths);
    }

    private static QueueViewModel NewQueue(FakeEnhancerService fake, DiskPlanner planner, Localizer localizer) =>
        new(fake, planner, new FakeSettingsStore(new AppSettings(Batch, false)), new FakeShell(),
            TimeSpan.FromMilliseconds(10), localizer, CultureInfo.GetCultureInfo("es-ES"), AppLanguage.Es);

    [Fact]
    public async Task The_folder_is_checked_again_when_the_run_starts()
    {
        var localizer = new Localizer(AppLanguage.Es);
        var planner = new DiskPlanner(localizer);
        var fake = Samples.NewFake();
        await using var queue = NewQueue(fake, planner, localizer);
        await queue.InitializeAsync();
        await queue.AddAsync(new[] { Samples.Photo });

        // The drive is not connected: the parent folder does not exist, so the batch folder cannot be created.
        Assert.Equal(Localizer.GetFor(AppLanguage.Es, "Err_BatchFolderCannotCreate"), queue.BatchFolderError);
        Assert.False(queue.CanProcess);

        // The drive is connected: the run starts with the same folder, without typing it again.
        planner.Directories.Add(Parent);
        queue.ProcessCommand.Execute(null);

        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "el proceso de la fila");
        Assert.Null(queue.BatchFolderError);
    }

    [Fact]
    public async Task Setting_the_same_folder_again_checks_it_again()
    {
        var localizer = new Localizer(AppLanguage.Es);
        var planner = new DiskPlanner(localizer);
        var fake = Samples.NewFake();
        await using var queue = NewQueue(fake, planner, localizer);
        await queue.InitializeAsync();
        await queue.AddAsync(new[] { Samples.Photo });
        Assert.NotNull(queue.BatchFolderError);

        planner.Directories.Add(Parent);
        queue.BatchFolder = Batch;

        Assert.Null(queue.BatchFolderError);
        Assert.Null(queue.CannotProcessReason);
        Assert.True(queue.CanProcess);
    }

    [Fact]
    public async Task Language_change_gives_the_folder_reason_in_the_new_language()
    {
        var localizer = new Localizer(AppLanguage.Es);
        var planner = new DiskPlanner(localizer);
        var fake = Samples.NewFake();
        await using var queue = NewQueue(fake, planner, localizer);
        await queue.InitializeAsync();
        queue.BatchFolder = string.Empty;
        Assert.Equal(Localizer.GetFor(AppLanguage.Es, "Err_BatchFolderEmpty"), queue.BatchFolderError);

        queue.SelectedLanguage = queue.Languages.Single(language => language.Language == AppLanguage.En);

        Assert.Equal(Localizer.GetFor(AppLanguage.En, "Err_BatchFolderEmpty"), queue.BatchFolderError);
        Assert.NotEqual(Localizer.GetFor(AppLanguage.Es, "Err_BatchFolderEmpty"), queue.BatchFolderError);
    }
}
