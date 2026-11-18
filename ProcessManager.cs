using System.Diagnostics;

namespace BgToggle;

public static class ProcessManager
{
    private static readonly TimeSpan StartupVerificationTimeout = TimeSpan.FromSeconds(10);
    /// <summary>
    /// The elevated helper, set by the tray at startup. Null (or not running)
    /// means every operation is done locally, as unelevated BgToggle can.
    /// </summary>
    public static IHelperClient? Helper { get; set; }

    /// <summary>Processes matching the given names. Callers must dispose them.</summary>
    public static IReadOnlyList<Process> FindRunning(ResolvedApp app)
    {
        return FindRunning(app.ProcessNames, app.ProcessPathPrefixes, app.ProcessPublishers);
    }

    public static IReadOnlyList<ProcessIdentity> FindRunningIdentities(IEnumerable<string> exeNames)
    {
        var wanted = exeNames.Select(ExeNames.Strip).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var identities = new List<ProcessIdentity>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (wanted.Contains(process.ProcessName))
                    identities.Add(ProcessMatch.Capture(process, includePublisher: true));
            }
            catch
            {
                // Processes may exit between enumeration and identity capture.
            }
            finally
            {
                process.Dispose();
            }
        }

        return identities;
    }

    public static IReadOnlyList<Process> FindRunning(
        IEnumerable<string> exeNames,
        IEnumerable<string>? pathPrefixes = null,
        IEnumerable<string>? publishers = null)
    {
        var wanted = exeNames.Select(ExeNames.Strip).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = new List<Process>();
        foreach (var p in Process.GetProcesses())
        {
            bool match;
            try
            {
                match = wanted.Contains(p.ProcessName) && ProcessMatch.Matches(
                    ProcessMatch.Capture(
                        p,
                        includePath: pathPrefixes?.Any() == true || publishers?.Any() == true,
                        includePublisher: publishers?.Any() == true),
                    exeNames,
                    pathPrefixes,
                    publishers);
            }
            catch { match = false; /* exited mid-enumeration */ }

            if (match) list.Add(p);
            else p.Dispose();
        }
        return list;
    }

    public static bool IsRunning(string exeName) => ProcessSnapshot.Take().Contains(exeName);

    public static bool IsRunning(IEnumerable<string> exeNames) => ProcessSnapshot.Take().ContainsAny(exeNames);

    /// <summary>
    /// Whether the app counts as "on". Service-only apps have no UI process
    /// to look for, so their service state decides. Pass a snapshot when
    /// checking many apps at once.
    /// </summary>
    public static bool IsRunning(ResolvedApp app, ProcessSnapshot? snapshot = null) =>
        app.Shutdown == ShutdownStrategy.StopServiceOnly && app.ServiceNames.Length > 0
            ? app.ServiceNames.Any(ServiceManager.IsRunning)
            : (app.Shutdown == ShutdownStrategy.StopServiceThenKill &&
               app.ServiceNames.Any(ServiceManager.IsRunning))
              || (snapshot ?? ProcessSnapshot.Take(new[] { app })).ContainsAny(
                  app.ProcessNames,
                  app.ProcessPathPrefixes,
                  app.ProcessPublishers);

    private static bool AreProcessesRunning(ResolvedApp app, ProcessSnapshot? snapshot = null) =>
        (snapshot ?? ProcessSnapshot.Take(new[] { app })).ContainsAny(
            app.ProcessNames,
            app.ProcessPathPrefixes,
            app.ProcessPublishers);

    /// <summary>
    /// Turn an app on: the reverse of <see cref="Stop"/>. Service-stop
    /// strategies get their services started first, since the UI usually
    /// needs its watchdog service to work.
    /// </summary>
    public static bool Start(ResolvedApp app, Action<string>? log = null) =>
        Start(app, log, StartupVerificationTimeout);

    internal static bool Start(
        ResolvedApp app,
        Action<string>? log,
        TimeSpan startupVerificationTimeout)
    {
        var usesServices = app.Shutdown is ShutdownStrategy.StopServiceOnly or ShutdownStrategy.StopServiceThenKill;
        var servicesOk = true;
        if (usesServices && app.ServiceNames.Length > 0)
        {
            if (!TryHelper(app, HelperProtocol.StartServices, log))
                ServiceManager.StartMany(app.ServiceNames, log);
            servicesOk = app.ServiceNames.All(ServiceManager.IsRunning);
        }

        // Service-only apps normally have nothing to launch.
        if (app.Shutdown == ShutdownStrategy.StopServiceOnly && string.IsNullOrWhiteSpace(app.LaunchPath))
            return servicesOk;

        if (!Launch(app)) return false;
        return WaitForRunningProcesses(app, startupVerificationTimeout) && servicesOk;
    }

    public static bool Launch(ResolvedApp app)
    {
        if (string.IsNullOrWhiteSpace(app.LaunchPath))
        {
            Logger.Warn($"No LaunchPath for {app.DisplayName}; cannot start.");
            return false;
        }

        var psi = new ProcessStartInfo
        {
            FileName = app.LaunchPath,
            Arguments = app.LaunchArgs ?? string.Empty,
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(app.LaunchPath) ?? string.Empty
        };

        try
        {
            using var process = Process.Start(psi);
            return process is not null;
        }
        catch (Exception ex)
        {
            Logger.Error($"Launch failed for {app.DisplayName} ({app.LaunchPath})", ex);
            return false;
        }
    }

    /// <summary>
    /// Stop an app using its resolved shutdown strategy. Logs progress via the
    /// optional callback and swallows per-process exceptions so a single bad
    /// process doesn't abort a profile apply.
    /// </summary>
    public static bool Stop(ResolvedApp app, Action<string>? log = null)
    {
        StopLocally(app, log);

        // Whatever survived (elevated vendor UI, a service host whose stop
        // timed out) is the helper's job, if it may act for this app.
        if (CanUseHelper(app) && IsRunning(app))
            TryHelper(app, HelperProtocol.KillProcesses, log);

        var stopped = !IsRunning(app);
        if (!stopped) log?.Invoke($"{app.DisplayName}: still running after stop");
        return stopped;
    }

    private static bool StopLocally(ResolvedApp app, Action<string>? log)
    {
        return app.Shutdown switch
        {
            ShutdownStrategy.Command => StopViaCommand(app, log),
            ShutdownStrategy.StopServiceOnly => StopServices(app, log),
            ShutdownStrategy.StopServiceThenKill => StopServiceThenKill(app, log),
            ShutdownStrategy.KillTree => KillTree(app, log),
            _ => Graceful(app, log)
        };
    }

    private static bool StopServices(ResolvedApp app, Action<string>? log)
    {
        if (!TryHelper(app, HelperProtocol.StopServices, log))
            ServiceManager.StopMany(app.ServiceNames, log);
        return app.ServiceNames.All(name => !ServiceManager.IsRunning(name));
    }

    private static bool StopServiceThenKill(ResolvedApp app, Action<string>? log)
    {
        var servicesStopped = StopServices(app, log);
        var processesStopped = KillTree(app, log);
        return servicesStopped && processesStopped;
    }

    /// <summary>
    /// Only apps whose recipe came from the bundled file go to the helper:
    /// it acts on its own installed copy, keyed by id.
    /// </summary>
    private static bool CanUseHelper(ResolvedApp app) =>
        app.HelperEligible && app.RecipeId is not null && Helper?.Status == HelperStatus.Running;

    /// <summary>True if the helper did it; false means do it locally (or give up).</summary>
    private static bool TryHelper(ResolvedApp app, string op, Action<string>? log)
    {
        if (!CanUseHelper(app)) return false;

        var response = Helper!.Send(op, app.RecipeId);
        if (response is null)
        {
            log?.Invoke($"{app.DisplayName}: helper unavailable for {op}; trying locally");
            return false;
        }
        foreach (var line in response.Log ?? new())
            log?.Invoke($"{app.DisplayName} (helper): {line}");
        if (!response.Ok)
            log?.Invoke($"{app.DisplayName}: helper refused {op}: {response.Error}");
        return response.Ok;
    }

    private static bool StopViaCommand(ResolvedApp app, Action<string>? log)
    {
        if (string.IsNullOrWhiteSpace(app.LaunchPath) || string.IsNullOrWhiteSpace(app.ShutdownCommand))
        {
            log?.Invoke($"{app.DisplayName}: command shutdown but no LaunchPath/ShutdownCommand; falling back to kill tree");
            return KillTree(app, log);
        }

        try
        {
            log?.Invoke($"{app.DisplayName}: invoking {Path.GetFileName(app.LaunchPath)} {app.ShutdownCommand}");
            var psi = new ProcessStartInfo
            {
                FileName = app.LaunchPath,
                Arguments = app.ShutdownCommand,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(app.LaunchPath) ?? string.Empty
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
        }
        catch (Exception ex)
        {
            log?.Invoke($"{app.DisplayName}: shutdown command failed: {ex.Message}");
        }

        if (WaitForExit(app, 5000)) return true;
        log?.Invoke($"{app.DisplayName} did not exit after command; killing tree");
        return KillTree(app, log);
    }

    /// <summary>
    /// WM_CLOSE to every top-level window of every process, one shared wait,
    /// then kill whatever is left. If nothing could be asked to close there
    /// is nothing to wait for, so kill straight away.
    /// </summary>
    private static bool Graceful(ResolvedApp app, Action<string>? log)
    {
        var posted = 0;
        var procs = FindRunning(app);
        foreach (var p in procs)
        {
            try { posted += WindowCloser.PostClose(p.Id); }
            catch (Exception ex) { log?.Invoke($"{app.DisplayName} close failed (PID {p.Id}): {ex.Message}"); }
            finally { p.Dispose(); }
        }

        if (posted == 0)
        {
            log?.Invoke($"{app.DisplayName}: no windows to close; killing tree");
        }
        else
        {
            log?.Invoke($"{app.DisplayName}: sent WM_CLOSE to {posted} window(s); waiting up to {app.GracefulTimeoutMs} ms");
            if (WaitForExit(app, app.GracefulTimeoutMs)) return true;
            log?.Invoke($"{app.DisplayName}: still running after {app.GracefulTimeoutMs} ms; killing tree");
        }
        return KillTree(app, log);
    }

    private static bool KillTree(ResolvedApp app, Action<string>? log)
    {
        var procs = FindRunning(app);
        foreach (var p in procs)
        {
            try { p.Kill(entireProcessTree: true); }
            catch (Exception ex) { log?.Invoke($"{app.DisplayName} kill failed (PID {p.Id}): {ex.Message}"); }
            finally { p.Dispose(); }
        }
        return WaitForExit(app, 5000);
    }

    private static bool WaitForExit(ResolvedApp app, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (!AreProcessesRunning(app)) return true;
            Thread.Sleep(200);
        }
        return !AreProcessesRunning(app);
    }

    private static bool WaitForRunningProcesses(ResolvedApp app, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (AreProcessesRunning(app))
            {
                return true;
            }
            Thread.Sleep(200);
        }

        return AreProcessesRunning(app);
    }
}
