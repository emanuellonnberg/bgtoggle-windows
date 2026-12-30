using System.IO.Pipes;

namespace BgToggle.Tests;

/// <summary>
/// Serves one client the way BgToggle's pipe servers refuse one: reply, then
/// hang up without reading the request. The unbuffered input keeps the
/// client's write pending until then, so that write always fails.
/// </summary>
internal static class ReplyWithoutReading
{
    public static Task RunAsync(string pipeName, Func<Stream, Task> reply)
    {
        var server = new NamedPipeServerStream(
            pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
            inBufferSize: 0, outBufferSize: 4096);
        return ServeAsync();

        async Task ServeAsync()
        {
            await using (server)
            {
                await server.WaitForConnectionAsync();
                await Task.Delay(100);
                await reply(server);
            }
        }
    }
}
