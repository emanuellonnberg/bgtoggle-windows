using Xunit;

namespace BgToggle.Tests;

/// <summary>
/// A default launch path is only a guess at where an app is installed. It may
/// widen an identity constraint, but must not create one by itself, except
/// for process names too generic to match on their own.
/// </summary>
public class LaunchFolderTrustTests
{
    [Theory]
    [InlineData("spotify", @"C:\Program Files\WindowsApps\SpotifyAB.SpotifyMusic_1.314.3042.0_x64__zpdnekdrzrea0\Spotify.exe")]
    [InlineData("onedrive", @"C:\Program Files\Microsoft OneDrive\OneDrive.exe")]
    public void Tray_UnconstrainedRecipe_MatchesInstallOutsideLaunchFolder(string recipeId, string path)
    {
        var app = AppResolver.Resolve(new AppDefinition(Id: recipeId, DisplayName: recipeId, RecipeId: recipeId));

        Assert.True(TrayMatches(app, path));
    }

    [Fact]
    public void Helper_UnconstrainedRecipe_MatchesInstallOutsideLaunchFolder()
    {
        var recipe = new Recipe("vendor", "Vendor", new[] { "vendorapp" },
            DefaultLaunchPath: @"C:\Program Files\Vendor\vendorapp.exe");

        Assert.True(HelperMayKill(recipe, @"D:\Apps\Vendor\vendorapp.exe"));
    }

    [Theory]
    [InlineData("node.exe")]
    [InlineData("Agent")]
    [InlineData("Launcher")]
    public void Tray_GenericName_MatchesOnlyInLaunchFolder(string exeName)
    {
        var fileName = Path.ChangeExtension(exeName, ".exe");
        var app = AppResolver.Resolve(new AppDefinition(
            Id: "custom", DisplayName: "Custom", ExeName: exeName,
            LaunchPath: @"C:\Tools\Custom\" + fileName));

        Assert.True(TrayMatches(app, @"C:\Tools\Custom\" + fileName));
        Assert.False(TrayMatches(app, @"D:\Projects\api\" + fileName));
    }

    [Fact]
    public void Helper_GenericName_MatchesOnlyInLaunchFolder()
    {
        var recipe = new Recipe("vendor", "Vendor", new[] { "agent" },
            DefaultLaunchPath: @"C:\Program Files\Vendor\agent.exe");

        Assert.True(HelperMayKill(recipe, @"C:\Program Files\Vendor\agent.exe"));
        Assert.False(HelperMayKill(recipe, @"D:\Other\agent.exe"));
    }

    [Fact]
    public void Tray_ConstrainedRecipe_AlsoTrustsCustomLaunchFolder()
    {
        var recipe = new Recipe("vendor", "Vendor", new[] { "vendorapp" },
            ProcessPathPrefixes: new[] { @"C:\Program Files\Vendor" });
        var app = AppResolver.Resolve(
            new AppDefinition(Id: "vendor", DisplayName: "Vendor", RecipeId: "vendor",
                LaunchPath: @"D:\Apps\Vendor\vendorapp.exe"),
            recipe);

        Assert.True(TrayMatches(app, @"C:\Program Files\Vendor\vendorapp.exe"));
        Assert.True(TrayMatches(app, @"D:\Apps\Vendor\vendorapp.exe"));
        Assert.False(TrayMatches(app, @"D:\Other\vendorapp.exe"));
    }

    [Fact]
    public void Tray_PublisherOnlyRecipe_AlsoTrustsLaunchFolder()
    {
        var recipe = new Recipe("vendor", "Vendor", new[] { "vendorapp" },
            DefaultLaunchPath: @"C:\Program Files\Vendor\vendorapp.exe",
            ProcessPublishers: new[] { "Vendor Corp" });
        var app = AppResolver.Resolve(
            new AppDefinition(Id: "vendor", DisplayName: "Vendor", RecipeId: "vendor"), recipe);

        Assert.True(TrayMatches(app, @"C:\Program Files\Vendor\vendorapp.exe"));
        Assert.False(TrayMatches(app, @"D:\Other\vendorapp.exe"));
    }

    private static bool TrayMatches(ResolvedApp app, string path) =>
        ProcessMatch.Matches(
            new ProcessIdentity(10, 1, Path.GetFileNameWithoutExtension(path), path),
            app.ProcessNames, app.ProcessPathPrefixes, app.ProcessPublishers);

    private static bool HelperMayKill(Recipe recipe, string path)
    {
        Assert.True(new HelperAllowList(new[] { recipe }).TryGet(recipe.Id, out var allowed));
        return KillRule.MayKill(
            new RunningProcess(10, 1, Path.GetFileNameWithoutExtension(path), path),
            clientSessionId: 1,
            listedNames: allowed.ProcessNames.ToHashSet(StringComparer.OrdinalIgnoreCase),
            recipeServicePids: new HashSet<int>(),
            pathPrefixes: allowed.ProcessPathPrefixes,
            publishers: allowed.ProcessPublishers);
    }
}
