using System.Globalization;
using RtxEnhancer.Engine;
using RtxEnhancer.FakeWorker;

// Stand-in for the FRUC worker process, used only by the engine tests.
//   --probe            exits 0; with --probe-fail it exits 1 and writes a reason to stderr
//   --fail-at N        request N (zero-based, skips included) answers with an error
//   --hang-at N        request N never gets an answer
//   --repeat-every N   every N-th interpolation is reported as a repeated frame
//   --startup-delay-ms N  the startup reply comes N milliseconds late
//   --startup-fail     the FRUC instance cannot be created: the startup reply is an error
if (args.Contains("--probe"))
{
    if (args.Contains("--probe-fail"))
    {
        Console.Error.WriteLine("El auxiliar FRUC de prueba no está disponible.");
        return 1;
    }
    return 0;
}

int failAt = OptionValue(args, "--fail-at");
int hangAt = OptionValue(args, "--hang-at");
int repeatEvery = OptionValue(args, "--repeat-every");
int startupDelayMs = OptionValue(args, "--startup-delay-ms");
bool startupFail = args.Contains("--startup-fail");

using Stream input = Console.OpenStandardInput();
using Stream output = Console.OpenStandardOutput();
return FrucWorkerHost.Run(input, output, (width, height, format, colorSpace) =>
{
    if (startupDelayMs > 0) Thread.Sleep(startupDelayMs);
    if (startupFail)
        throw new InvalidOperationException("El auxiliar FRUC de prueba no está disponible al arrancar.");
    return new FaultyFruc(new FakeFruc(width, height, format, colorSpace, repeatEvery), failAt, hangAt);
});

static int OptionValue(string[] args, string name)
{
    int index = Array.IndexOf(args, name);
    if (index < 0 || index + 1 >= args.Length) return -1;
    return int.TryParse(args[index + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
        ? value
        : -1;
}
