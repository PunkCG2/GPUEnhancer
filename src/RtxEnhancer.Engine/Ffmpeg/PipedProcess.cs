using System.Diagnostics;

namespace RtxEnhancer.Engine;

/// How every helper process is started: no shell, no window, the three standard streams redirected, and each
/// argument passed as its own item (never joined into a command line by hand).
internal static class PipedProcess
{
    public static ProcessStartInfo StartInfo(string exePath, IEnumerable<string> arguments)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments) psi.ArgumentList.Add(argument);
        return psi;
    }
}
