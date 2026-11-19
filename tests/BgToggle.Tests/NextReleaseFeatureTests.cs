using Xunit;

namespace BgToggle.Tests;

public class ProfilePreviewTests
{
    [Fact]
    public void Build_UsesOneDiffForAllReturnedAppActions()
    {
        var config = new Config(
            Apps: new()
            {
                new("off", "Off", ExeName: Environment.ProcessPath is { } ? Path.GetFileName(Environment.ProcessPath) : "self")
            },
            Profiles: new());
        var preview = ProfilePreviewBuilder.Build(
            new Profile("All off", new HashSet<string>()),
            config);

        Assert.Equal(preview.ChangeCount, preview.Diff.ToStart.Count + preview.Diff.ToStop.Count);
        Assert.Equal(
            preview.Diff.ToStop.Select(a => a.Id),
            preview.Apps
                .Where(a => a.Action == PreviewAction.Stop)
                .Select(a => a.App.Id));
    }

    [Fact]
    public void Build_UnconstrainedCustomApp_HasIdentityWarning()
    {
        var config = new Config(
            new() { new("custom", "Custom", ExeName: "bgtoggle-no-such-app") },
            new());

        var preview = ProfilePreviewBuilder.Build(
            new Profile("P", new HashSet<string>()),
            config);

        var app = Assert.Single(preview.Apps);
        Assert.False(app.HasIdentityConstraint);
        Assert.Contains(app.Warnings, warning => warning.Contains("without a trusted path"));
    }

    [Fact]
    public void Build_SameConfiguration_ProducesStableFingerprint()
    {
        var config = new Config(
            Apps: new() { new("app", "App", ExeName: "app") },
            Profiles: new());
        var profile = new Profile("P", new HashSet<string>());

        var first = ProfilePreviewBuilder.Build(profile, config);
        var second = ProfilePreviewBuilder.Build(profile, config);

        Assert.Equal(first.ConfigFingerprint, second.ConfigFingerprint);
    }
}

public class AppIdentityOverrideTests
{
    [Fact]
    public void Resolve_AppIdentityOverrides_AreCombinedWithRecipeIdentity()
    {
        var app = new AppDefinition(
            "vendor",
            "Vendor",
            RecipeId: "vendor",
            TrustedProcessPathPrefixes: new[] { @"D:\Vendor" },
            TrustedProcessPublishers: new[] { "Custom Publisher" });
        var recipe = new Recipe(
            "vendor",
            "Vendor",
            new[] { "vendor" },
            ProcessPathPrefixes: new[] { @"C:\Program Files\Vendor" },
            ProcessPublishers: new[] { "Vendor Corp" });

        var resolved = AppResolver.Resolve(app, recipe);

        Assert.Contains(@"D:\Vendor", resolved.ProcessPathPrefixes!);
        Assert.Contains(@"C:\Program Files\Vendor", resolved.ProcessPathPrefixes!);
        Assert.Contains("Custom Publisher", resolved.ProcessPublishers!);
        Assert.Contains("Vendor Corp", resolved.ProcessPublishers!);
    }
}

public class OperationHistoryTests
{
    [Fact]
    public void Add_BoundsEntriesAndKeepsNewest()
    {
        var history = new OperationHistory(capacity: 2);

        history.Add(Entry(1));
        history.Add(Entry(2));
        history.Add(Entry(3));

        Assert.Equal(new[] { "2", "3" }, history.Entries.Select(e => e.Target));
    }

    [Fact]
    public void LastFailedRetryable_ReturnsLatestEligibleEntry()
    {
        var history = new OperationHistory();
        history.Add(Entry(1, success: false, retry: false));
        history.Add(Entry(2, success: false, retry: true));
        history.Add(Entry(3, success: true, retry: false));

        Assert.Equal("2", history.LastFailedRetryable()!.Target);
    }

    private static OperationHistoryEntry Entry(
        int number,
        bool success = true,
        bool retry = false) =>
        new(
            DateTime.UtcNow,
            OperationKind.StartApp,
            "app-" + number,
            number.ToString(),
            success,
            success ? "ok" : "failed",
            ShouldRun: true,
            CanRetry: retry);
}

public class ProfileUndoTrackerTests
{
    [Fact]
    public void SuccessfulApply_RecordsDifferentPreviousProfile()
    {
        var undo = new ProfileUndoTracker();

        undo.RecordSuccessfulApply("Working", "Gaming", wasUndo: false);

        Assert.Equal("Working", undo.ProfileName);
    }

    [Fact]
    public void Undo_ClearsUndoTarget()
    {
        var undo = new ProfileUndoTracker();
        undo.RecordSuccessfulApply("Working", "Gaming", wasUndo: false);

        undo.RecordSuccessfulApply("Gaming", "Working", wasUndo: true);

        Assert.Null(undo.ProfileName);
    }

    [Fact]
    public void ApplyingCurrentOrWithoutPreviousProfile_DoesNotOfferUndo()
    {
        var undo = new ProfileUndoTracker();
        undo.RecordSuccessfulApply(null, "Gaming", wasUndo: false);
        Assert.Null(undo.ProfileName);
    }

    [Fact]
    public void ReapplyingCurrentProfile_PreservesExistingUndo()
    {
        var undo = new ProfileUndoTracker();
        undo.RecordSuccessfulApply("Working", "Gaming", wasUndo: false);

        undo.RecordSuccessfulApply("Gaming", "GAMING", wasUndo: false);

        Assert.Equal("Working", undo.ProfileName);
    }
}
