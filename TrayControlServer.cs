using System.IO.Pipes;

namespace BgToggle;

public sealed class TrayControlServer : IDisposable
{
    private readonly Func<TrayControlRequest, Task<TrayControlResponse>> _handle;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _run;

    public TrayControlServer(
        Func<TrayControlRequest, Task<TrayControlResponse>> handle,
        string? pipeName = null)
    {
        _handle = handle;
        _pipeName = pipeName ?? TrayControlProtocol.PipeName;
    }

    public void Start()
    {
        _run = RunAsync(_shutdown.Token);
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        try { _run?.Wait(2000); } catch { }
        _shutdown.Dispose();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    8,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    TrayControlProtocol.MaxMessageBytes,
                    TrayControlProtocol.MaxMessageBytes,
                    TrayControlProtocol.CreatePipeSecurity());
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                _ = ServeAsync(server);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                server?.Dispose();
                Logger.Error("Tray control pipe failed", ex);
                try { await Task.Delay(1000, cancellationToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream server)
    {
        try
        {
            await using (server)
            {
                var clientPid = PipeNative.ClientPid(server);
                var clientPath = clientPid is int pid ? PipeNative.ClientPath(pid) : null;
                if (clientPath is null ||
                    !string.Equals(
                        Path.GetFullPath(clientPath),
                        Path.GetFullPath(Environment.ProcessPath!),
                        StringComparison.OrdinalIgnoreCase))
                {
                    await WriteAsync(
                        server,
                        Failure(ExitCode.Unauthorized, "client is not the BgToggle executable"));
                    return;
                }

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var request = await TrayControlWire.ReadAsync<TrayControlRequest>(
                    server,
                    timeout.Token).ConfigureAwait(false);
                var response = request is null
                    ? Failure(ExitCode.InvalidCommand, "empty request")
                    : await _handle(request).ConfigureAwait(false);
                await WriteAsync(server, response);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException)
        {
            // The caller exited or sent an invalid bounded request.
        }
        catch (Exception ex)
        {
            Logger.Error("Tray control request failed", ex);
        }
    }

    private static async Task WriteAsync(
        NamedPipeServerStream server,
        TrayControlResponse response)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await TrayControlWire.WriteAsync(server, response, timeout.Token).ConfigureAwait(false);
    }

    private static TrayControlResponse Failure(int exitCode, string error) =>
        new(TrayControlProtocol.Version, false, exitCode, Error: error);
}
