using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace BgToggle;

public static class TrayControlProtocol
{
    public const int Version = 1;
    public const int MaxMessageBytes = 64 * 1024;

    public static string PipeName
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return "BgToggle.Control." + identity.User!.Value;
        }
    }

    public static PipeSecurity CreatePipeSecurity()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.AddAccessRule(Rule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl));
        security.AddAccessRule(Rule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl));
        security.AddAccessRule(Rule(identity.User!, PipeAccessRights.FullControl));
        return security;
    }

    private static PipeAccessRule Rule(SecurityIdentifier sid, PipeAccessRights rights) =>
        new(sid, rights, AccessControlType.Allow);
}

public record TrayControlRequest(
    int Protocol,
    string Command,
    string? Target = null,
    bool Confirmed = false,
    bool Json = false);

public record TrayControlResponse(
    int Protocol,
    bool Ok,
    int ExitCode,
    string Output = "",
    string? Error = null);

public static class TrayControlWire
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static async Task WriteAsync<T>(
        Stream stream,
        T message,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, Options);
        if (json.Length > TrayControlProtocol.MaxMessageBytes)
            throw new InvalidDataException("control message is too large");
        var bytes = new byte[json.Length + 1];
        json.CopyTo(bytes, 0);
        bytes[^1] = (byte)'\n';
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<T?> ReadAsync<T>(
        Stream stream,
        CancellationToken cancellationToken) where T : class
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var count = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                if (buffer.Length == 0) return null;
                break;
            }

            var newline = Array.IndexOf(chunk, (byte)'\n', 0, count);
            var take = newline >= 0 ? newline : count;
            if (buffer.Length + take > TrayControlProtocol.MaxMessageBytes)
                throw new InvalidDataException("control message is too large");
            buffer.Write(chunk, 0, take);
            if (newline >= 0) break;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(buffer.ToArray(), Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("control message is not valid JSON", ex);
        }
    }
}
