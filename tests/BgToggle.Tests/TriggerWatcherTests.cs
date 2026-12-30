using Xunit;

namespace BgToggle.Tests;

public class TriggerWatcherTests
{
    private static (TriggerWatcher Watcher, List<(Trigger Trigger, TriggerEvent Event)> Events)
        Create(
            List<Trigger> triggers,
            Dictionary<string, bool> running,
            Action? snapshotTaken = null)
    {
        var events = new List<(Trigger, TriggerEvent)>();
        var watcher = new TriggerWatcher(
            () => triggers,
            names =>
            {
                snapshotTaken?.Invoke();
                return names.ToDictionary(
                    name => name,
                    name => running.TryGetValue(name, out var value) && value,
                    StringComparer.OrdinalIgnoreCase);
            },
            (trigger, ev) => events.Add((trigger, ev)));
        return (watcher, events);
    }

    [Fact]
    public void Prime_DoesNotFireEvents()
    {
        var (watcher, events) = Create(
            new() { new("game", "Gaming") },
            new(StringComparer.OrdinalIgnoreCase) { ["game"] = true });

        watcher.Prime();
        watcher.PollOnce();

        Assert.Empty(events);
    }

    [Fact]
    public void Poll_FiresOnlyStateTransitions()
    {
        var running = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { ["game"] = false };
        var (watcher, events) = Create(new() { new("game", "Gaming") }, running);
        watcher.Prime();

        running["game"] = true;
        watcher.PollOnce();
        watcher.PollOnce();
        running["game"] = false;
        watcher.PollOnce();

        Assert.Equal(new[] { TriggerEvent.Running, TriggerEvent.Exited }, events.Select(e => e.Event));
    }

    [Fact]
    public void Poll_UsesOneSnapshotForEveryTrigger()
    {
        var snapshots = 0;
        var (watcher, events) = Create(
            new() { new("launcher", "Gaming"), new("game", "Gaming") },
            new(StringComparer.OrdinalIgnoreCase),
            () => snapshots++);
        watcher.Prime();

        watcher.PollOnce();

        Assert.Equal(2, snapshots);
        Assert.Empty(events);
    }

    [Fact]
    public void Poll_DisabledTrigger_IsIgnoredAndRemovedFromState()
    {
        var trigger = new Trigger("game", "Gaming", Enabled: true);
        var triggers = new List<Trigger> { trigger };
        var running = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { ["game"] = false };
        var (watcher, events) = Create(triggers, running);
        watcher.Prime();

        triggers[0] = trigger with { Enabled = false };
        running["game"] = true;
        watcher.PollOnce();
        running["game"] = false;
        watcher.PollOnce();

        Assert.Empty(events);
    }

    [Fact]
    public void Poll_OverlappingTriggers_RetainsIndependentTransitions()
    {
        var running = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["launcher"] = false,
            ["game"] = false
        };
        var (watcher, events) = Create(
            new() { new("launcher", "Gaming"), new("game", "Gaming") },
            running);
        watcher.Prime();

        running["launcher"] = true;
        watcher.PollOnce();
        running["game"] = true;
        watcher.PollOnce();
        running["game"] = false;
        watcher.PollOnce();
        running["launcher"] = false;
        watcher.PollOnce();

        Assert.Equal(
            new[]
            {
                ("launcher", TriggerEvent.Running),
                ("game", TriggerEvent.Running),
                ("game", TriggerEvent.Exited),
                ("launcher", TriggerEvent.Exited)
            },
            events.Select(e => (e.Trigger.ExeName, e.Event)));
    }
}

public class ConfigTriggerSerializationTests
{
    [Fact]
    public void Config_Without_Triggers_Roundtrips()
    {
        var cfg = new Config(
            Apps: new(),
            Profiles: new() { new("Default", new HashSet<string>()) }
        );
        var json = System.Text.Json.JsonSerializer.Serialize(cfg);
        var back = System.Text.Json.JsonSerializer.Deserialize<Config>(json);

        Assert.NotNull(back);
        var list = back!.Triggers ?? new List<Trigger>();
        Assert.Empty(list);
    }

    [Fact]
    public void Config_With_Triggers_Roundtrips()
    {
        var cfg = new Config(
            Apps: new(),
            Profiles: new() { new("Default", new HashSet<string>()) },
            Triggers: new() { new Trigger("Cyberpunk2077", "Gaming", "Working") }
        );
        var json = System.Text.Json.JsonSerializer.Serialize(cfg);
        var back = System.Text.Json.JsonSerializer.Deserialize<Config>(json);

        Assert.NotNull(back);
        Assert.NotNull(back!.Triggers);
        Assert.Single(back.Triggers!);
        Assert.Equal("Cyberpunk2077", back.Triggers![0].ExeName);
        Assert.Equal("Gaming", back.Triggers[0].WhileRunningProfile);
        Assert.Equal("Working", back.Triggers[0].OnExitProfile);
        Assert.True(back.Triggers[0].Enabled);
    }
}
