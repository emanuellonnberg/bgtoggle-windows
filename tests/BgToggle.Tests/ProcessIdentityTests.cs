using Xunit;

namespace BgToggle.Tests;

public class ProcessIdentityTests
{
    [Fact]
    public void Matches_LegacyRecipe_UsesNameOnly()
    {
        var process = new ProcessIdentity(10, 1, "node", @"C:\Anywhere\node.exe");

        Assert.True(ProcessMatch.Matches(process, new[] { "node.exe" }));
    }

    [Fact]
    public void Matches_ConstrainedRecipe_RequiresTrustedPath()
    {
        var trusted = new ProcessIdentity(10, 1, "node", @"C:\Program Files\Adobe\node.exe");
        var unrelated = new ProcessIdentity(11, 1, "node", @"D:\Projects\api\node.exe");
        var unreadable = new ProcessIdentity(12, 1, "node");
        var prefixes = new[] { @"C:\Program Files\Adobe" };

        Assert.True(ProcessMatch.Matches(trusted, new[] { "node" }, prefixes));
        Assert.False(ProcessMatch.Matches(unrelated, new[] { "node" }, prefixes));
        Assert.False(ProcessMatch.Matches(unreadable, new[] { "node" }, prefixes));
    }

    [Fact]
    public void Matches_PathConstraint_UsesDirectoryBoundary()
    {
        var lookalike = new ProcessIdentity(10, 1, "agent", @"C:\Program Files\Vendor-old\Agent.exe");

        Assert.False(ProcessMatch.Matches(
            lookalike,
            new[] { "agent" },
            new[] { @"C:\Program Files\Vendor" }));
    }

    [Fact]
    public void Matches_TrustedPublisher_IsAnAlternativeConstraint()
    {
        var process = new ProcessIdentity(
            10, 1, "node", @"D:\Custom Install\node.exe", "Adobe Inc.");

        Assert.True(ProcessMatch.Matches(
            process,
            new[] { "node" },
            new[] { @"C:\Program Files\Adobe" },
            new[] { "adobe inc." }));
    }

    [Fact]
    public void KillRule_ConstrainedRecipe_RejectsUnrelatedSameName()
    {
        var process = new RunningProcess(10, 1, "node", @"D:\Projects\node.exe");

        Assert.False(KillRule.MayKill(
            process,
            clientSessionId: 1,
            listedNames: new HashSet<string>(new[] { "node" }, StringComparer.OrdinalIgnoreCase),
            recipeServicePids: new HashSet<int>(),
            pathPrefixes: new[] { @"C:\Program Files\Adobe" },
            publishers: Array.Empty<string>()));
    }
}

public class RecipeIdentityValidationTests
{
    [Fact]
    public void Validate_AmbiguousNameWithoutConstraint_IsAnError()
    {
        var recipe = new Recipe("custom", "Custom", new[] { "node" });

        var issues = RecipeValidator.Validate(new[] { recipe });

        Assert.Contains(issues, i => i.Severity == "ERROR" && i.Message.Contains("processPathPrefixes"));
    }

    [Fact]
    public void Validate_AmbiguousNameWithConstraint_IsAllowed()
    {
        var recipe = new Recipe(
            "custom", "Custom", new[] { "node" },
            ProcessPathPrefixes: new[] { @"C:\Program Files\Custom" });

        var issues = RecipeValidator.Validate(new[] { recipe });

        Assert.DoesNotContain(issues, i => i.Message.Contains("ambiguous process name"));
    }
}
