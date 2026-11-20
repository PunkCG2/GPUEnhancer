namespace RtxEnhancer.App;

// Command-line self-test. Not available until M5 task 3 rebuilds it on the queue: it reports that and exits with 1.
internal static class SelfTest
{
    private const int ExitNotAvailable = 1;

    public static Task<int> RunAsync(IReadOnlyList<string> args)
    {
        Console.Error.WriteLine("Error: la autoprueba no está disponible todavía (M5, tarea 3).");
        return Task.FromResult(ExitNotAvailable);
    }
}
