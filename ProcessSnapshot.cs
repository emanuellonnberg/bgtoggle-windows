using System.Diagnostics;

namespace BgToggle;

/// <summary>
/// Names of all running processes at one moment. Process.GetProcessesByName
/// enumerates every process on each call, so checking 30 apps × several
/// names one by one means dozens of full enumerations; take one snapshot
/// per pass instead.
/// </summary>
public sealed class ProcessSnapshot
{
    private readonly Dictionary<string, List<ProcessIdentity>> _processes;

    public ProcessSnapshot(IEnumerable<string> processNames)
    {
        _processes = processNames
            .Select(name => new ProcessIdentity(0, -1, ExeNames.Strip(name)))
            .GroupBy(p => ExeNames.Strip(p.Name), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
    }

    public static ProcessSnapshot Take(IEnumerable<ResolvedApp>? apps = null)
    {
        var constrained = (apps ?? Array.Empty<ResolvedApp>())
            .Where(a => a.ProcessPathPrefixes is { Length: > 0 } ||
                        a.ProcessPublishers is { Length: > 0 })
            .ToList();
        var constrainedNames = constrained
            .SelectMany(a => a.ProcessNames)
            .Select(ExeNames.Strip)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var needsPublisher = constrained.Any(a => a.ProcessPublishers is { Length: > 0 });

        var identities = new List<ProcessIdentity>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var capturePath = constrainedNames.Contains(p.ProcessName);
                identities.Add(ProcessMatch.Capture(
                    p,
                    includePath: capturePath,
                    includePublisher: capturePath && needsPublisher));
            }
            catch { /* exited mid-enumeration */ }
            finally { p.Dispose(); }
        }
        var snapshot = new ProcessSnapshot(Array.Empty<string>());
        snapshot.Add(identities);
        return snapshot;
    }

    private void Add(IEnumerable<ProcessIdentity> identities)
    {
        foreach (var identity in identities)
        {
            var name = ExeNames.Strip(identity.Name);
            if (!_processes.TryGetValue(name, out var list))
                _processes[name] = list = new();
            list.Add(identity);
        }
    }

    public bool Contains(string exeName) =>
        _processes.ContainsKey(ExeNames.Strip(exeName));

    public bool ContainsAny(IEnumerable<string> exeNames) =>
        exeNames.Any(Contains);

    public bool ContainsAny(
        IEnumerable<string> exeNames,
        IEnumerable<string>? pathPrefixes,
        IEnumerable<string>? publishers)
    {
        var constrained = (pathPrefixes?.Any() ?? false) || (publishers?.Any() ?? false);
        if (!constrained) return ContainsAny(exeNames);

        foreach (var name in exeNames)
        {
            if (!_processes.TryGetValue(ExeNames.Strip(name), out var processes)) continue;
            if (processes.Any(p => ProcessMatch.Matches(p, exeNames, pathPrefixes, publishers)))
                return true;
        }
        return false;
    }
}
