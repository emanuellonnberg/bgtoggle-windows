namespace BgToggle;

public record ConfigIssue(string Severity, string Message)
{
    public override string ToString() => $"[{Severity}] {Message}";
}

/// <summary>
/// Referential and identity checks for hand-edited and UI-edited config.
/// Validation does not rewrite user data; callers can show issues or refuse
/// a save while preserving the original configuration.
/// </summary>
public static class ConfigValidator
{
    public static Config ReplaceAppReferences(
        Config config,
        IReadOnlyDictionary<string, string> renames)
    {
        if (renames.Count == 0) return config;
        return config with
        {
            Profiles = config.Profiles
                .Select(profile => profile with
                {
                    AppIds = new HashSet<string>(
                        profile.AppIds.Select(id =>
                            renames.TryGetValue(id, out var renamed) ? renamed : id),
                        StringComparer.OrdinalIgnoreCase)
                })
                .ToList()
        };
    }

    public static List<ConfigIssue> Validate(Config config)
    {
        var issues = new List<ConfigIssue>();
        var appIds = (config.Apps ?? new()).Select(a => a.Id).ToList();
        var profileNames = (config.Profiles ?? new()).Select(p => p.Name).ToList();

        AddEmptyAndDuplicate(issues, appIds, "app id");
        AddEmptyAndDuplicate(issues, profileNames, "profile name");

        var knownApps = appIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var knownProfiles = profileNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hotkeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in config.Profiles ?? new())
        {
            if (string.IsNullOrWhiteSpace(profile.Hotkey)) continue;
            if (hotkeys.TryGetValue(profile.Hotkey, out var owner))
                issues.Add(new(
                    "ERROR",
                    $"Hotkey '{profile.Hotkey}' is assigned to both '{owner}' and '{profile.Name}'."));
            else
                hotkeys[profile.Hotkey] = profile.Name;
        }
        if (!string.IsNullOrWhiteSpace(config.UndoHotkey))
        {
            if (hotkeys.TryGetValue(config.UndoHotkey, out var owner))
                issues.Add(new(
                    "ERROR",
                    $"Undo hotkey '{config.UndoHotkey}' is already assigned to '{owner}'."));
            else
                hotkeys[config.UndoHotkey] = "Undo";
        }

        foreach (var profile in config.Profiles ?? new())
        {
            foreach (var appId in profile.AppIds ?? new HashSet<string>())
            {
                if (!knownApps.Contains(appId))
                    issues.Add(new("ERROR", $"Profile '{profile.Name}' references missing app '{appId}'."));
            }
        }

        if (!string.IsNullOrWhiteSpace(config.ActiveProfile) &&
            !knownProfiles.Contains(config.ActiveProfile))
        {
            issues.Add(new("WARNING", $"Active profile '{config.ActiveProfile}' does not exist."));
        }

        var triggerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var trigger in config.Triggers ?? new())
        {
            var name = trigger.ExeName;
            if (string.IsNullOrWhiteSpace(name))
                issues.Add(new("ERROR", "A trigger has an empty executable name."));
            else if (trigger.Enabled && !triggerNames.Add(name))
                issues.Add(new("ERROR", $"Multiple enabled triggers target '{name}'."));

            if (!knownProfiles.Contains(trigger.WhileRunningProfile))
                issues.Add(new("ERROR", $"Trigger '{name}' references missing profile '{trigger.WhileRunningProfile}'."));
            if (!string.IsNullOrWhiteSpace(trigger.OnExitProfile) &&
                !knownProfiles.Contains(trigger.OnExitProfile))
            {
                issues.Add(new("ERROR", $"Trigger '{name}' references missing exit profile '{trigger.OnExitProfile}'."));
            }
        }

        return issues;
    }

    public static Config ReplaceProfileReferences(Config config, string oldName, string newName)
    {
        var profiles = config.Profiles
            .Select(p => string.Equals(p.Name, oldName, StringComparison.OrdinalIgnoreCase)
                ? p with { Name = newName }
                : p)
            .ToList();
        var triggers = config.Triggers?
            .Select(t => t with
            {
                WhileRunningProfile = string.Equals(
                    t.WhileRunningProfile, oldName, StringComparison.OrdinalIgnoreCase)
                    ? newName
                    : t.WhileRunningProfile,
                OnExitProfile = string.Equals(
                    t.OnExitProfile, oldName, StringComparison.OrdinalIgnoreCase)
                    ? newName
                    : t.OnExitProfile
            })
            .ToList();

        return config with
        {
            Profiles = profiles,
            Triggers = triggers,
            ActiveProfile = string.Equals(config.ActiveProfile, oldName, StringComparison.OrdinalIgnoreCase)
                ? newName
                : config.ActiveProfile
        };
    }

    private static void AddEmptyAndDuplicate(
        List<ConfigIssue> issues,
        IEnumerable<string> values,
        string label)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
                issues.Add(new("ERROR", $"A {label} is empty."));
            else if (!seen.Add(value))
                issues.Add(new("ERROR", $"Duplicate {label} '{value}'."));
        }
    }
}
