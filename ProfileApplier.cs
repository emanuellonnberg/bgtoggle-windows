namespace BgToggle;

public record DiffResult(
    IReadOnlyList<ResolvedApp> ToStart,
    IReadOnlyList<ResolvedApp> ToStop,
    IReadOnlyList<ResolvedApp> AlreadyOk
);

public record AppApplyResult(ResolvedApp App, bool ShouldRun, bool Success, IReadOnlyList<string> Errors);

public record ProfileApplyResult(IReadOnlyList<AppApplyResult> Apps)
{
    public bool Success => Apps.All(a => a.Success);
    public IReadOnlyList<AppApplyResult> Failures => Apps.Where(a => !a.Success).ToList();
}

internal interface IProfileOperations
{
    void DisableAutostart(ResolvedApp app);
    void EnableAutostart(ResolvedApp app);
    bool Stop(ResolvedApp app, Action<string>? log);
    bool Start(ResolvedApp app, Action<string>? log);
}

internal sealed class SystemProfileOperations : IProfileOperations
{
    public static SystemProfileOperations Instance { get; } = new();
    public void DisableAutostart(ResolvedApp app) => AutostartManager.Disable(app);
    public void EnableAutostart(ResolvedApp app) => AutostartManager.Enable(app);
    public bool Stop(ResolvedApp app, Action<string>? log) => ProcessManager.Stop(app, log);
    public bool Start(ResolvedApp app, Action<string>? log) => ProcessManager.Start(app, log);
}

public static class ProfileApplier
{
    /// <summary>
    /// Compute the diff between current state (what's actually running) and the
    /// target profile. Apps not in the config are ignored.
    /// </summary>
    public static DiffResult Diff(Profile target, Config config, ProcessSnapshot? snapshot = null)
    {
        var toStart = new List<ResolvedApp>();
        var toStop = new List<ResolvedApp>();
        var ok = new List<ResolvedApp>();
        snapshot ??= ProcessSnapshot.Take(config.Apps.Select(AppResolver.Resolve));

        foreach (var app in config.Apps)
        {
            var resolved = AppResolver.Resolve(app);
            var shouldRun = target.Includes(app.Id);
            var isRunning = ProcessManager.IsRunning(resolved, snapshot);

            if (shouldRun && !isRunning) toStart.Add(resolved);
            else if (!shouldRun && isRunning) toStop.Add(resolved);
            else ok.Add(resolved);
        }

        return new DiffResult(toStart, toStop, ok);
    }

    public static ProfileApplyResult Apply(Profile target, Config config, Action<string>? log = null) =>
        Apply(Diff(target, config), log);

    /// <summary>
    /// Apply a precomputed diff, e.g. the one the user just confirmed.
    /// Touches no UI, so it is safe to run off the UI thread.
    /// </summary>
    public static ProfileApplyResult Apply(
        DiffResult diff,
        Action<string>? log = null,
        Action<int, int, string>? progress = null) =>
        Apply(diff, SystemProfileOperations.Instance, log, progress);

    internal static ProfileApplyResult Apply(
        DiffResult diff,
        IProfileOperations operations,
        Action<string>? log,
        Action<int, int, string>? progress = null)
    {
        var results = new List<AppApplyResult>();
        var total = diff.ToStop.Count + diff.ToStart.Count;
        var completed = 0;

        // Stop first so apps freeing up VRAM/RAM/audio devices do so before we
        // start the new ones.
        foreach (var app in diff.ToStop)
        {
            log?.Invoke($"Stopping {app.DisplayName}");
            results.Add(ApplyOne(
                app,
                shouldRun: false,
                () => operations.DisableAutostart(app),
                () => operations.Stop(app, log),
                log));
            progress?.Invoke(++completed, total, $"Stopping {app.DisplayName}");
        }

        foreach (var app in diff.ToStart)
        {
            log?.Invoke($"Starting {app.DisplayName}");
            results.Add(ApplyOne(
                app,
                shouldRun: true,
                () => operations.EnableAutostart(app),
                () => operations.Start(app, log),
                log));
            progress?.Invoke(++completed, total, $"Starting {app.DisplayName}");
        }

        return new ProfileApplyResult(results);
    }

    /// <summary>
    /// One app failing (e.g. an HKLM autostart write while not elevated)
    /// must not abort the rest of the profile.
    /// </summary>
    private static AppApplyResult ApplyOne(
        ResolvedApp app,
        bool shouldRun,
        Action autostart,
        Func<bool> processAction,
        Action<string>? log)
    {
        var errors = new List<string>();
        if (app.Autostart != AutostartMethod.None)
        {
            try { autostart(); }
            catch (Exception ex)
            {
                RecordFailure(app, $"{(shouldRun ? "enable" : "disable")} autostart", ex, errors, log);
            }
        }

        try
        {
            if (!processAction())
                errors.Add($"{(shouldRun ? "start" : "stop")} did not reach the requested state");
        }
        catch (Exception ex)
        {
            RecordFailure(app, shouldRun ? "start" : "stop", ex, errors, log);
        }

        return new AppApplyResult(app, shouldRun, errors.Count == 0, errors);
    }

    private static void RecordFailure(
        ResolvedApp app,
        string what,
        Exception ex,
        List<string> errors,
        Action<string>? log)
    {
        var msg = $"{app.DisplayName}: {what} failed: {ex.GetType().Name}: {ex.Message}";
        errors.Add(msg);
        (log ?? Logger.Warn)(msg);
    }
}
