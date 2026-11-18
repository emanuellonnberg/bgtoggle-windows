using Xunit;

namespace BgToggle.Tests;

public class TriggerCoordinatorTests
{
    [Fact]
    public void NestedTriggers_RestoreOriginalAfterLastExit()
    {
        var coordinator = new TriggerCoordinator();
        var launcher = new Trigger("launcher", "Gaming");
        var game = new Trigger("game", "Competitive");

        Assert.Equal("Gaming", coordinator.Resolve(launcher, TriggerEvent.Running, "Working"));
        Assert.Equal("Competitive", coordinator.Resolve(game, TriggerEvent.Running, "Gaming"));
        Assert.Equal("Competitive", coordinator.Resolve(launcher, TriggerEvent.Exited, "Competitive"));
        Assert.Equal("Working", coordinator.Resolve(game, TriggerEvent.Exited, "Competitive"));
        Assert.Equal(0, coordinator.ActiveCount);
    }

    [Fact]
    public void TriggerExit_ExplicitProfileStillWins()
    {
        var coordinator = new TriggerCoordinator();
        var launcher = new Trigger("launcher", "Gaming", "Work");

        coordinator.Resolve(launcher, TriggerEvent.Running, "Default");

        Assert.Equal("Work", coordinator.Resolve(launcher, TriggerEvent.Exited, "Gaming"));
    }

    [Fact]
    public void DuplicateRunningEvent_DoesNotCreateExtraFrame()
    {
        var coordinator = new TriggerCoordinator();
        var trigger = new Trigger("game", "Gaming");

        coordinator.Resolve(trigger, TriggerEvent.Running, "Working");
        coordinator.Resolve(trigger, TriggerEvent.Running, "Gaming");

        Assert.Equal(1, coordinator.ActiveCount);
        Assert.Equal("Working", coordinator.Resolve(trigger, TriggerEvent.Exited, "Gaming"));
    }
}
