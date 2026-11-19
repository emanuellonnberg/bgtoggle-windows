using System.Text.Json;

namespace BgToggle;

public enum PreviewAction { Start, Stop, None }

public record AppPreview(
    ResolvedApp App,
    PreviewAction Action,
    bool HasIdentityConstraint,
    IReadOnlyList<string> Warnings);

public record ProfilePreview(
    string ProfileName,
    DiffResult Diff,
    IReadOnlyList<AppPreview> Apps,
    string ConfigFingerprint)
{
    public int ChangeCount => Diff.ToStart.Count + Diff.ToStop.Count;
}

public static class ProfilePreviewBuilder
{
    public static ProfilePreview Build(Profile profile, Config config)
    {
        var diff = ProfileApplier.Diff(profile, config);
        var warningsByApp = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var app in config.Apps.Select(AppResolver.Resolve))
        {
            var warnings = new List<string>();
            var constrained =
                app.ProcessPathPrefixes is { Length: > 0 } ||
                app.ProcessPublishers is { Length: > 0 };
            if (!constrained)
                warnings.Add("Process name is matched without a trusted path or publisher.");
            if (app.RequiresAdmin && ProcessManager.Helper?.Status != HelperStatus.Running)
                warnings.Add("Elevated operations require the helper or an administrator.");
            if (profile.Includes(app.Id) && string.IsNullOrWhiteSpace(app.LaunchPath) &&
                app.Shutdown != ShutdownStrategy.StopServiceOnly)
            {
                warnings.Add("No launch path is configured.");
            }
            warningsByApp[app.Id] = warnings;
        }

        var toStart = diff.ToStart.Select(a => (a.Id, Action: PreviewAction.Start)).ToList();
        var toStop = diff.ToStop.Select(a => (a.Id, Action: PreviewAction.Stop)).ToList();
        var actions = toStart.Concat(toStop)
            .ToDictionary(pair => pair.Id, pair => pair.Action, StringComparer.OrdinalIgnoreCase);

        var apps = config.Apps
            .Select(AppResolver.Resolve)
            .Select(app =>
            {
                var action = actions.GetValueOrDefault(app.Id, PreviewAction.None);
                var warnings = warningsByApp.GetValueOrDefault(app.Id, new List<string>());
                return new AppPreview(
                    app,
                    action,
                    HasIdentityConstraint:
                        app.ProcessPathPrefixes is { Length: > 0 } ||
                        app.ProcessPublishers is { Length: > 0 },
                    warnings);
            })
            .ToList();

        var fingerprint = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(
                    JsonSerializer.Serialize(config, ConfigStore.OptionsForValidation) +
                    "|" +
                    string.Join(",", diff.ToStart.Select(app => app.Id)) +
                    "|" +
                    string.Join(",", diff.ToStop.Select(app => app.Id)))));
        return new ProfilePreview(profile.Name, diff, apps, fingerprint);
    }
}
