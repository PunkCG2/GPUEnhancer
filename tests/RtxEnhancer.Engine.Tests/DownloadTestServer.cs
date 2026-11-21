using System.Net;
using System.Net.Sockets;

namespace RtxEnhancer.Engine.Tests;

/// Local HTTP server on 127.0.0.1 for the download tests. Nothing here goes beyond the loopback address.
internal sealed class DownloadTestServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Func<HttpListenerContext, Task> _respond;

    public DownloadTestServer(Func<HttpListenerContext, Task> respond)
    {
        _respond = respond;
        Port = FreePort();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _ = AcceptLoopAsync();
    }

    public int Port { get; }

    public Uri Url(string path = "file.zip") => new($"http://127.0.0.1:{Port}/{path}");

    private async Task AcceptLoopAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception)
            {
                return; // Listener stopped.
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await _respond(context);
                }
                catch (Exception)
                {
                    // The client went away; the test checks what the client received, not what the server saw.
                }
                finally
                {
                    try { context.Response.Close(); } catch (Exception) { /* already aborted */ }
                }
            });
        }
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    public void Dispose()
    {
        try { _listener.Stop(); } catch (Exception) { /* already stopped */ }
        _listener.Close();
    }
}
