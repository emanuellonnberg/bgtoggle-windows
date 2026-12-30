namespace BgToggle;

/// <summary>
/// Resolves nested trigger entry/exit events into one desired profile.
/// The original pre-trigger profile is restored only after the last trigger
/// exits; a lower trigger exiting early leaves the upper trigger's profile.
/// </summary>
internal sealed class TriggerCoordinator
{
    private readonly List<Trigger> _active = new();
    private string? _baseProfile;

    public int ActiveCount => _active.Count;

    public string? Resolve(Trigger trigger, TriggerEvent ev, string? currentProfile)
    {
        var existing = _active.FindIndex(t =>
            string.Equals(t.ExeName, trigger.ExeName, StringComparison.OrdinalIgnoreCase));

        if (ev == TriggerEvent.Running)
        {
            if (_active.Count == 0) _baseProfile = currentProfile;
            if (existing >= 0) _active.RemoveAt(existing);
            _active.Add(trigger);
            return trigger.WhileRunningProfile;
        }

        if (existing >= 0) _active.RemoveAt(existing);

        if (trigger.OnExitProfile is not null)
            return trigger.OnExitProfile;

        if (_active.Count > 0)
            return _active[^1].WhileRunningProfile;

        var target = _baseProfile;
        _baseProfile = null;
        return target;
    }

    public void Reset()
    {
        _active.Clear();
        _baseProfile = null;
    }
}
