using Xunit;

namespace BgToggle.Tests;

public class TrayCliTests
{
    [Theory]
    [InlineData("status", "status")]
    [InlineData("list profiles", "listProfiles")]
    [InlineData("profile list", "listProfiles")]
    [InlineData("list apps", "listApps")]
    [InlineData("apps list", "listApps")]
    public void Parse_ReadCommands(string raw, string expected)
    {
        var args = raw.Split(' ');

        Assert.True(TrayCli.TryParse(args, out var command));
        Assert.Equal(expected, command.Request.Command);
    }

    [Fact]
    public void Parse_ApplyRequiresExplicitConfirmationFlag()
    {
        Assert.True(TrayCli.TryParse(
            new[] { "apply", "Gaming" },
            out var unconfirmed));
        Assert.False(unconfirmed.Request.Confirmed);

        Assert.True(TrayCli.TryParse(
            new[] { "profile", "apply", "Gaming", "--yes", "--json" },
            out var confirmed));
        Assert.True(confirmed.Request.Confirmed);
        Assert.True(confirmed.Request.Json);
        Assert.Equal("Gaming", confirmed.Request.Target);
    }

    [Fact]
    public void Parse_InstallerFlags_DoNotBecomeCliCommands()
    {
        var parsed = TrayCli.TryParse(
            new[] { "--first-run", "--start-at-logon=keep", "--exit-after-setup" },
            out _);

        Assert.False(parsed);
    }

    [Fact]
    public async Task ControlPipe_RoundTripsRequestAndResponse()
    {
        var pipeName = "BgToggle.Control.Test." + Guid.NewGuid().ToString("N");
        using var server = new TrayControlServer(
            request => Task.FromResult(new TrayControlResponse(
                request.Protocol,
                true,
                ExitCode.Success,
                request.Command)),
            pipeName);
        server.Start();

        var response = await TrayCliClient.SendAsync(
            new TrayControlRequest(TrayControlProtocol.Version, "status"),
            pipeName);

        Assert.NotNull(response);
        Assert.True(response!.Ok);
        Assert.Equal("status", response.Output);
    }
}
