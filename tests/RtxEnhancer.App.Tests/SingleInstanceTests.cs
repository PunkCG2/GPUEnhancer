using System.Collections.Concurrent;
using RtxEnhancer.App.Services;
using Xunit;

namespace RtxEnhancer.App.Tests;

public sealed class SingleInstanceTests
{
    private static string NewName() => "RtxEnhancer-test-" + Guid.NewGuid().ToString("N");

    [Fact]
    public void Second_acquire_fails_until_the_first_is_disposed()
    {
        string name = NewName();
        SingleInstance? first = SingleInstance.TryAcquire(name);
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryAcquire(name));

        first!.Dispose();

        using SingleInstance? again = SingleInstance.TryAcquire(name);
        Assert.NotNull(again);
    }

    [Fact]
    public async Task Paths_of_later_programs_reach_the_first_one_in_order()
    {
        string name = NewName();
        using SingleInstance first = SingleInstance.TryAcquire(name)!;
        var received = new BlockingCollection<IReadOnlyList<string>>();
        first.Listen(received.Add);

        Assert.True(SingleInstance.Send(name, ["C:\\a\\uno.png", "D:\\vídeos\\dos años.mp4"], TimeSpan.FromSeconds(5)));
        Assert.True(SingleInstance.Send(name, [], TimeSpan.FromSeconds(5)));
        Assert.True(SingleInstance.Send(name, ["C:\\tres.jpg"], TimeSpan.FromSeconds(5)));

        Assert.Equal(new[] { "C:\\a\\uno.png", "D:\\vídeos\\dos años.mp4" }, await TakeAsync(received));
        Assert.Empty(await TakeAsync(received));
        Assert.Equal(new[] { "C:\\tres.jpg" }, await TakeAsync(received));
    }

    [Fact]
    public void Send_without_a_running_program_returns_false() =>
        Assert.False(SingleInstance.Send(NewName(), ["C:\\a.png"], TimeSpan.FromMilliseconds(200)));

    [Fact]
    public void Send_before_listen_waits_for_the_listener()
    {
        string name = NewName();
        using SingleInstance first = SingleInstance.TryAcquire(name)!;
        var received = new BlockingCollection<IReadOnlyList<string>>();
        Task<bool> send = Task.Run(() => SingleInstance.Send(name, ["C:\\a.png"], TimeSpan.FromSeconds(5)));
        Thread.Sleep(300);

        first.Listen(received.Add);

        Assert.True(send.GetAwaiter().GetResult());
        Assert.True(received.TryTake(out IReadOnlyList<string>? paths, TimeSpan.FromSeconds(5)));
        Assert.Equal(new[] { "C:\\a.png" }, paths);
    }

    [Fact]
    public void Default_name_has_only_safe_characters() =>
        Assert.Matches("^RtxEnhancer-[\\p{L}\\p{Nd}_]*$", SingleInstance.DefaultName);

    private static async Task<IReadOnlyList<string>> TakeAsync(BlockingCollection<IReadOnlyList<string>> source)
    {
        IReadOnlyList<string>? item = null;
        bool got = await Task.Run(() => source.TryTake(out item, TimeSpan.FromSeconds(5)));
        Assert.True(got, "No llegó el mensaje.");
        return item!;
    }
}
