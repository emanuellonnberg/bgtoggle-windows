using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace BgToggle;

public static class ExitCode
{
    public const int Success = 0;
    public const int GeneralError = 1;
    public const int InvalidCommand = 2;
    public const int ConfirmationRequired = 3;
    public const int NotRunning = 4;
    public const int Unauthorized = 5;
}

public record TrayCliCommand(TrayControlRequest Request, bool Help = false);

public static class TrayCli
{
    public static bool TryParse(string[] args, out TrayCliCommand command)
    {
        command = null!;
        if (args.Length == 0) return false;
        if (args.All(a => a.StartsWith("--", StringComparison.Ordinal) &&
                          !KnownCliOption(a)))
        {
            return false;
        }

        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var confirmed = args.Contains("--yes", StringComparer.OrdinalIgnoreCase);
        var values = args
            .Where(a => !a.StartsWith("--", StringComparison.Ordinal))
            .ToArray();

        if (values.Length == 1 &&
            values[0].Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            command = new TrayCliCommand(
                new TrayControlRequest(TrayControlProtocol.Version, "help", Json: json),
                Help: true);
            return true;
        }

        if (values is ["status"])
        {
            command = Request("status", json: json);
            return true;
        }

        if (values is ["profile" or "profiles", "list"] ||
            values is ["list", "profiles"])
        {
            command = Request("listProfiles", json: json);
            return true;
        }

        if (values is ["app" or "apps", "list"] ||
            values is ["list", "apps"])
        {
            command = Request("listApps", json: json);
            return true;
        }

        if (values is ["profile" or "profiles", "apply", var profile])
        {
            command = Request(
                "applyProfile",
                profile,
                confirmed,
                json);
            return true;
        }
        if (values is ["apply", var directProfile])
        {
            command = Request(
                "applyProfile",
                directProfile,
                confirmed,
                json);
            return true;
        }

        if (values.Length > 0)
        {
            command = Request("invalid", json: json);
            return true;
        }

        return false;
    }

    public static string Usage => """
        Usage:
          BgToggle.exe status [--json]
          BgToggle.exe list profiles [--json]
          BgToggle.exe list apps [--json]
          BgToggle.exe apply <profile> --yes [--json]
        
        Profile changes require --yes. Run commands while BgToggle is running.
        """;

    public static async Task<int> RunAsync(TrayCliCommand command)
    {
        ConsoleBridge.Attach();
        if (command.Help)
        {
            Console.Out.WriteLine(Usage);
            return ExitCode.Success;
        }

        try
        {
            var response = await TrayCliClient.SendAsync(command.Request)
                .ConfigureAwait(false);
            if (response is null)
            {
                Console.Error.WriteLine("BgToggle closed the control connection.");
                return ExitCode.GeneralError;
            }
            if (command.Request.Json)
            {
                Console.Out.WriteLine(JsonSerializer.Serialize(
                    response,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(response.Output))
                    Console.Out.WriteLine(response.Output);
                if (response.Error is not null)
                    Console.Error.WriteLine(response.Error);
            }
            return response.ExitCode;
        }
        catch (TimeoutException)
        {
            Console.Error.WriteLine("BgToggle is not responding.");
            return ExitCode.NotRunning;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Console.Error.WriteLine("BgToggle is not running.");
            return ExitCode.NotRunning;
        }
    }

    private static TrayCliCommand Request(
        string command,
        string? target = null,
        bool confirmed = false,
        bool json = false) =>
        new(new TrayControlRequest(
            TrayControlProtocol.Version,
            command,
            target,
            confirmed,
            json));

    private static bool KnownCliOption(string value) =>
        value.Equals("--yes", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("--json", StringComparison.OrdinalIgnoreCase);
}

public static class TrayCliClient
{
    public static async Task<TrayControlResponse?> SendAsync(
        TrayControlRequest request,
        string? pipeName = null)
    {
        using var pipe = new NamedPipeClientStream(
            ".",
            pipeName ?? TrayControlProtocol.PipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);
        await pipe.ConnectAsync(1500).ConfigureAwait(false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try
        {
            await TrayControlWire.WriteAsync(pipe, request, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (IOException)
        {
            // A refusal is sent without reading the request; it can still be read below.
        }
        return await TrayControlWire.ReadAsync<TrayControlResponse>(
            pipe,
            timeout.Token).ConfigureAwait(false);
    }
}

internal static class ConsoleBridge
{
    private const int AttachParentProcess = -1;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int processId);

    public static void Attach()
    {
        if (!AttachConsole(AttachParentProcess)) return;
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
    }
}
