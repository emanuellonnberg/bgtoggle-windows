namespace BgToggle;

public sealed class ProfileUndoTracker
{
    public string? ProfileName { get; private set; }

    public void RecordSuccessfulApply(
        string? previousProfile,
        string appliedProfile,
        bool wasUndo)
    {
        if (wasUndo)
        {
            Clear();
            return;
        }

        if (previousProfile is null ||
            string.Equals(
                previousProfile,
                appliedProfile,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        ProfileName = previousProfile;
    }

    public void Clear() => ProfileName = null;
}
