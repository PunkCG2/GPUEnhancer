using System.Diagnostics;
using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

/// Helpers for the tests that start the fake worker process.
internal static class FakeWorkerTools
{
    /// The fake worker is copied next to the test assembly by the ProjectReference.
    public static string ExePath => Path.Combine(AppContext.BaseDirectory, "RtxEnhancer.FakeWorker.exe");

    public static WorkerCommand Command(params string[] args) => new(ExePath, args);

    // Passes when the process has exited, or when it no longer exists.
    public static void AssertExited(int pid)
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.HasExited) return;
            }
            catch (ArgumentException)
            {
                return;
            }
            Thread.Sleep(100);
        }
        Assert.Fail($"El proceso auxiliar {pid} sigue vivo.");
    }
}
