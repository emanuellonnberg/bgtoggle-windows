using Xunit;

namespace BgToggle.Tests;

public class RecipeScannerTests
{
    private static Recipe R(string? defaultPath) => new("x", "X", new[] { "x" }, DefaultLaunchPath: defaultPath);

    [Fact]
    public void LaunchPath_PrefersRecipeDefault_WhenItExists() =>
        // The detected process may be a helper (e.g. lghub_agent), not the
        // app's real entry point (lghub_system_tray).
        Assert.Equal(@"C:\App\tray.exe",
            RecipeScanner.ChooseLaunchPath(R(@"C:\App\tray.exe"), @"C:\App\agent.exe", _ => true));

    [Fact]
    public void LaunchPath_FallsBackToDetected_WhenDefaultMissing() =>
        Assert.Equal(@"D:\Custom\agent.exe",
            RecipeScanner.ChooseLaunchPath(R(@"C:\App\tray.exe"), @"D:\Custom\agent.exe", _ => false));

    [Fact]
    public void LaunchPath_NoDetected_UsesDefaultEvenIfMissing() =>
        Assert.Equal(@"C:\App\tray.exe",
            RecipeScanner.ChooseLaunchPath(R(@"C:\App\tray.exe"), null, _ => false));
}
