namespace BgToggle;

public sealed class ProfileUndoTracker
{
    public string? ProfileName { get; private set; }

    public void RecordSuccessfulApply(
        string? previousProfile,
        string appliedProfile,
        bool wasUndo)
    {
        ProfileName = wasUndo
            ? null
            : previousProfile is not null &&
              !string.Equals(
                  previousProfile,
                  appliedProfile,
                  StringComparison.OrdinalIgnoreCase)
                ? previousProfile
                : null;
    }

    public void Clear() => ProfileName = null;
}
