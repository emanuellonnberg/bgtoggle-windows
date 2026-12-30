using Xunit;

namespace BgToggle.Tests;

/// <summary>
/// Some vendors install a recipe's processes outside the launch executable's
/// folder. The launch folder is trusted automatically, so without explicit
/// processPathPrefixes those processes are silently never matched.
/// </summary>
public class RecipeProcessPathTests
{
    public static TheoryData<string, string> InstalledProcesses => new()
    {
        { "logitech-ghub", @"%PROGRAMFILES%\LGHUB\lghub.exe" },
        { "logitech-ghub", @"%PROGRAMFILES%\LGHUB\lghub_agent.exe" },
        { "logitech-ghub", @"%PROGRAMFILES%\LGHUB\lghub_updater.exe" },
        { "logitech-ghub", @"%PROGRAMFILES%\LGHUB\system_tray\lghub_system_tray.exe" },
        { "razer-synapse", @"%PROGRAMFILES(X86)%\Razer\Synapse3\WPFUI\Framework\Razer Synapse 3 Host\Razer Synapse 3.exe" },
        { "razer-synapse", @"%PROGRAMFILES(X86)%\Razer\Synapse3\Service\Razer Synapse Service.exe" },
        { "razer-synapse", @"%PROGRAMFILES(X86)%\Razer Chroma SDK\bin\RzSDKService.exe" },
        { "epic-games-launcher", @"%PROGRAMFILES(X86)%\Epic Games\Launcher\Portal\Binaries\Win32\EpicGamesLauncher.exe" },
        { "epic-games-launcher", @"%PROGRAMFILES(X86)%\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe" },
        { "epic-games-launcher", @"%PROGRAMFILES(X86)%\Epic Games\Launcher\Engine\Binaries\Win64\EpicWebHelper.exe" },
        { "gog-galaxy", @"%PROGRAMFILES(X86)%\GOG Galaxy\GalaxyClient.exe" },
        { "gog-galaxy", @"%PROGRAMDATA%\GOG.com\Galaxy\redists\GalaxyCommunication.exe" },
    };

    [Theory]
    [MemberData(nameof(InstalledProcesses))]
    public void Tray_MatchesInstalledRecipeProcess(string recipeId, string installedPath)
    {
        var path = Environment.ExpandEnvironmentVariables(installedPath);
        var app = AppResolver.Resolve(new AppDefinition(Id: recipeId, DisplayName: recipeId, RecipeId: recipeId));
        var process = new ProcessIdentity(10, 1, Path.GetFileNameWithoutExtension(path), path);

        Assert.True(ProcessMatch.Matches(process, app.ProcessNames, app.ProcessPathPrefixes, app.ProcessPublishers));
    }

    [Theory]
    [MemberData(nameof(InstalledProcesses))]
    public void Helper_MayKillInstalledRecipeProcess(string recipeId, string installedPath)
    {
        var path = Environment.ExpandEnvironmentVariables(installedPath);
        var allowList = new HelperAllowList(
            RecipeFile.Load(Path.Combine(AppContext.BaseDirectory, "recipes.json")));
        Assert.True(allowList.TryGet(recipeId, out var recipe));

        Assert.True(KillRule.MayKill(
            new RunningProcess(10, 1, Path.GetFileNameWithoutExtension(path), path),
            clientSessionId: 1,
            listedNames: recipe.ProcessNames.ToHashSet(StringComparer.OrdinalIgnoreCase),
            recipeServicePids: new HashSet<int>(),
            pathPrefixes: recipe.ProcessPathPrefixes,
            publishers: recipe.ProcessPublishers));
    }
}
