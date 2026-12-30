using System.Diagnostics;

namespace BgToggle;

/// <summary>Identity details captured for one process before an action is taken.</summary>
public record ProcessIdentity(
    int Pid,
    int SessionId,
    string Name,
    string? ExecutablePath = null,
    string? Publisher = null);

/// <summary>
/// Matches process names and, when a recipe provides them, additional
/// identity constraints. A constrained recipe is deliberately fail-closed
/// when the process path and publisher cannot be inspected.
/// </summary>
public static class ProcessMatch
{
    private static readonly HashSet<string> GenericNames =
        new(StringComparer.OrdinalIgnoreCase) { "agent", "launcher", "node" };

    /// <summary>True for names shared by unrelated software, which must never match by name alone.</summary>
    public static bool IsGenericName(string name) => GenericNames.Contains(ExeNames.Strip(name));

    /// <summary>
    /// Folders an app's processes may run from; empty means no path constraint.
    /// The launch folder is only a guess at the install location, so it widens
    /// an existing constraint but creates one only for generic process names.
    /// </summary>
    public static string[] TrustedFolders(
        IEnumerable<string> names,
        IEnumerable<string>? pathPrefixes,
        IEnumerable<string>? publishers,
        string? launchPath)
    {
        var folders = (pathPrefixes ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(Environment.ExpandEnvironmentVariables)
            .ToList();

        var constrained = folders.Count > 0 ||
                          publishers?.Any(p => !string.IsNullOrWhiteSpace(p)) == true ||
                          names.Any(IsGenericName);
        if (constrained &&
            !string.IsNullOrWhiteSpace(launchPath) &&
            string.Equals(Path.GetExtension(launchPath), ".exe", StringComparison.OrdinalIgnoreCase) &&
            Path.GetDirectoryName(Environment.ExpandEnvironmentVariables(launchPath)) is { } launchFolder)
        {
            folders.Add(launchFolder);
        }

        return folders.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static bool Matches(
        ProcessIdentity process,
        IEnumerable<string> names,
        IEnumerable<string>? pathPrefixes = null,
        IEnumerable<string>? publishers = null)
    {
        var namesSet = names.Select(ExeNames.Strip).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!namesSet.Contains(ExeNames.Strip(process.Name))) return false;

        var trustedPaths = (pathPrefixes ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(Environment.ExpandEnvironmentVariables)
            .ToArray();
        var trustedPublishers = (publishers ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (trustedPaths.Length == 0 && trustedPublishers.Count == 0) return true;

        var pathTrusted = process.ExecutablePath is not null &&
                          trustedPaths.Any(prefix => IsWithin(process.ExecutablePath, prefix));
        var publisherTrusted = process.Publisher is not null &&
                               trustedPublishers.Contains(process.Publisher);
        return pathTrusted || publisherTrusted;
    }

    public static ProcessIdentity Capture(
        Process process,
        bool includePath = true,
        bool includePublisher = false)
    {
        string? path = null;
        string? publisher = null;
        if (includePath)
        {
            try
            {
                path = process.MainModule?.FileName;
                if (includePublisher && path is not null)
                    publisher = FileVersionInfo.GetVersionInfo(path).CompanyName;
            }
            catch
            {
                // Elevated processes and processes exiting during enumeration are
                // expected. Constrained recipes intentionally fail closed.
            }
        }

        int sessionId;
        try { sessionId = process.SessionId; }
        catch { sessionId = -1; }

        return new ProcessIdentity(process.Id, sessionId, process.ProcessName, path, publisher);
    }

    public static bool IsWithin(string path, string prefix)
    {
        try
        {
            var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullPrefix = Path.GetFullPath(prefix).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(fullPath, fullPrefix, StringComparison.OrdinalIgnoreCase)) return true;

            return fullPath.StartsWith(
                fullPrefix + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
