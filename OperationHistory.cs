namespace BgToggle;

public enum OperationKind
{
    StartApp,
    StopApp,
    ApplyProfile,
    EnableAutostart,
    DisableAutostart
}

public record OperationHistoryEntry(
    DateTime Timestamp,
    OperationKind Kind,
    string? AppId,
    string Target,
    bool Success,
    string Detail,
    bool ShouldRun,
    bool CanRetry);

public sealed class OperationHistory
{
    public const int DefaultCapacity = 100;
    private readonly int _capacity;
    private readonly List<OperationHistoryEntry> _entries = new();

    public OperationHistory(int capacity = DefaultCapacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
    }

    public IReadOnlyList<OperationHistoryEntry> Entries =>
        _entries.AsReadOnly();

    public void Add(OperationHistoryEntry entry)
    {
        _entries.Add(entry);
        if (_entries.Count > _capacity)
            _entries.RemoveRange(0, _entries.Count - _capacity);
    }

    public OperationHistoryEntry? LastFailedRetryable() =>
        _entries.LastOrDefault(e => !e.Success && e.CanRetry && e.AppId is not null);
}
