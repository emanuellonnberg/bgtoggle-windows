using System.Diagnostics;

namespace BgToggle;

/// <summary>The real thing, used by the installed helper service.</summary>
public sealed class SystemHelperActions : IHelperActions
{
    public void StopServices(IReadOnlyList<string> names, Action<string> log) => ServiceManager.StopMany(names, log);

    public void StartServices(IReadOnlyList<string> names, Action<string> log) => ServiceManager.StartMany(names, log);

    public int? ServiceProcessId(string serviceName) => ServiceManager.ProcessId(serviceName);

    public IReadOnlyList<RunningProcess> AllProcesses()
    {
        var list = new List<RunningProcess>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var identity = ProcessMatch.Capture(p, includePublisher: true);
                list.Add(new RunningProcess(
                    identity.Pid,
                    identity.SessionId,
                    identity.Name,
                    identity.ExecutablePath,
                    identity.Publisher));
            }
            catch { /* exited mid-enumeration */ }
            finally { p.Dispose(); }
        }
        return list;
    }

    /// <summary>
    /// The target was picked from an earlier snapshot. Re-check name and
    /// session on the opened process first, so a PID reused in between is
    /// never killed as SYSTEM.
    /// </summary>
    public void Kill(RunningProcess target, bool entireTree)
    {
        using var p = Process.GetProcessById(target.Pid);
        if (!string.Equals(ExeNames.Strip(p.ProcessName), ExeNames.Strip(target.Name), StringComparison.OrdinalIgnoreCase)
            || p.SessionId != target.SessionId
            || (target.ExecutablePath is not null
                && !string.Equals(ProcessMatch.Capture(p).ExecutablePath, target.ExecutablePath,
                    StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"PID {target.Pid} is no longer {target.Name} in session {target.SessionId}");
        }
        p.Kill(entireTree);
    }
}

/// <summary>The OS operations the helper performs; faked in tests.</summary>
public interface IHelperActions
{
    void StopServices(IReadOnlyList<string> names, Action<string> log);
    void StartServices(IReadOnlyList<string> names, Action<string> log);
    int? ServiceProcessId(string serviceName);
    IReadOnlyList<RunningProcess> AllProcesses();
    /// <summary>May throw (e.g. the process already exited).</summary>
    void Kill(RunningProcess target, bool entireTree);
}
