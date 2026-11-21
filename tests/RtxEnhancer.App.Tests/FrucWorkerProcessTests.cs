using System.Collections.Concurrent;
using System.Diagnostics;
using RtxEnhancer.App.Services;
using Xunit;

namespace RtxEnhancer.App.Tests;

// The FRUC worker is the application itself: RtxEnhancer.exe fruc-worker. These tests run the built program directly.
public sealed class FrucWorkerProcessTests
{
    private const int ExitUsage = 2;
    private static readonly TimeSpan RunLimit = TimeSpan.FromMinutes(1);
    private static readonly string Exe = Path.Combine(TestTools.AppDirectory, "RtxEnhancer.exe");

    private sealed record RunResult(int ExitCode, string Stdout, string Stderr);

    private static async Task<RunResult> RunAsync(params string[] args)
    {
        Assert.True(File.Exists(Exe), $"Falta {Exe}; compile RtxEnhancer.App.");
        var psi = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar RtxEnhancer.exe.");
        process.StandardInput.Close();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(RunLimit))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Already exited.
            }
            throw new TimeoutException($"RtxEnhancer.exe {string.Join(' ', args)} superó {RunLimit.TotalMinutes} min.");
        }
        return new RunResult(process.ExitCode, await stdout, await stderr);
    }

    [Fact]
    public async Task Probe_exits_zero()
    {
        RunResult r = await RunAsync("fruc-worker", "--probe");

        Assert.Equal(0, r.ExitCode);
    }

    [Fact]
    public async Task Unknown_option_exits_with_usage_code_and_writes_only_to_stderr()
    {
        RunResult r = await RunAsync("fruc-worker", "--bad");

        Assert.Equal(ExitUsage, r.ExitCode);
        Assert.Equal(string.Empty, r.Stdout);
        Assert.Contains("fruc-worker", r.Stderr);
        Assert.Contains("--bad", r.Stderr);
    }

    // The application holds this mutex while it runs; the worker must not wait for it, take it, or hand its
    // arguments to the running copy (a second program would do that and exit with 0 without probing anything).
    [Fact]
    public async Task Probe_runs_while_the_single_instance_mutex_is_held()
    {
        using SingleInstance? holder = SingleInstance.TryAcquire(SingleInstance.DefaultName);
        Assert.True(holder is not null, "Hay otra copia de RtxEnhancer abierta: ciérrela antes de ejecutar la prueba.");
        var handedOff = new BlockingCollection<IReadOnlyList<string>>();
        holder.Listen(handedOff.Add);

        RunResult r = await RunAsync("fruc-worker", "--probe");

        Assert.Equal(0, r.ExitCode);
        Assert.False(handedOff.TryTake(out _, TimeSpan.FromMilliseconds(300)), "El auxiliar entregó sus argumentos a otra copia.");
    }
}
