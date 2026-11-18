using Xunit;

namespace BgToggle.Tests;

public class ConfigValidatorTests
{
    [Fact]
    public void Validate_DuplicateProfileAndUndoHotkeys_AreReported()
    {
        var config = new Config(
            Apps: new(),
            Profiles: new()
            {
                new("Working", new HashSet<string>(), "Ctrl+Alt+1"),
                new("Gaming", new HashSet<string>(), "CTRL+ALT+1")
            },
            UndoHotkey: "ctrl+alt+1");

        var issues = ConfigValidator.Validate(config);

        Assert.Contains(issues, i => i.Message.Contains("assigned to both"));
        Assert.Contains(issues, i => i.Message.Contains("Undo hotkey"));
    }

    [Fact]
    public void ReplaceAppReferences_UpdatesProfileMemberships()
    {
        var config = new Config(
            new() { new("old-id", "App") },
            new() { new("Gaming", new HashSet<string> { "OLD-ID" }) });
        var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["old-id"] = "new-id"
        };

        var updated = ConfigValidator.ReplaceAppReferences(config, renames);

        Assert.Equal("new-id", Assert.Single(Assert.Single(updated.Profiles).AppIds));
    }

    [Fact]
    public void Validate_DuplicateAppIds_AreReportedCaseInsensitively()
    {
        var config = new Config(
            new()
            {
                new("Spotify", "Spotify"),
                new("spotify", "Spotify 2")
            },
            new());

        Assert.Contains(ConfigValidator.Validate(config), i =>
            i.Severity == "ERROR" && i.Message.Contains("Duplicate app id"));
    }

    [Fact]
    public void Validate_ProfileAndTriggerReferences_AreChecked()
    {
        var config = new Config(
            Apps: new() { new("app", "App") },
            Profiles: new() { new("Working", new HashSet<string> { "missing" }) },
            ActiveProfile: "Old",
            Triggers: new()
            {
                new("game", "Missing", "Other")
            });

        var issues = ConfigValidator.Validate(config);

        Assert.Contains(issues, i => i.Message.Contains("references missing app"));
        Assert.Contains(issues, i => i.Message.Contains("Active profile"));
        Assert.Contains(issues, i => i.Message.Contains("references missing profile"));
        Assert.Contains(issues, i => i.Message.Contains("missing exit profile"));
    }

    [Fact]
    public void Validate_DuplicateEnabledTriggers_AreReported()
    {
        var config = new Config(
            new(),
            new() { new("Gaming", new HashSet<string>()) },
            Triggers: new()
            {
                new("game", "Gaming"),
                new("GAME", "Gaming")
            });

        Assert.Contains(ConfigValidator.Validate(config), i =>
            i.Message.Contains("Multiple enabled triggers"));
    }

    [Fact]
    public void ReplaceProfileReferences_UpdatesActiveProfileAndTriggers()
    {
        var config = new Config(
            new(),
            new() { new("Working", new HashSet<string>()) },
            ActiveProfile: "Working",
            Triggers: new() { new("game", "Working", "Working") });

        var renamed = ConfigValidator.ReplaceProfileReferences(config, "Working", "Focus");

        Assert.Equal("Focus", renamed.ActiveProfile);
        Assert.Equal("Focus", Assert.Single(renamed.Profiles).Name);
        Assert.Equal("Focus", Assert.Single(renamed.Triggers!).WhileRunningProfile);
        Assert.Equal("Focus", Assert.Single(renamed.Triggers!).OnExitProfile);
        Assert.Empty(ConfigValidator.Validate(renamed));
    }
}
