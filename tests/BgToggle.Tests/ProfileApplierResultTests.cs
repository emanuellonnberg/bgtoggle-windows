using Xunit;

namespace BgToggle.Tests;

public class ProfileApplierResultTests
{
    private static ResolvedApp App(string id) => new(
        id, id, new[] { id }, null, null, ShutdownStrategy.Graceful, null,
        Array.Empty<string>(), Array.Empty<string>(), 100,
        AutostartMethod.None, null, false, null);

    [Fact]
    public void Apply_FalseOperation_IsReportedAsFailure_AndContinues()
    {
        var stop = App("stop");
        var start = App("start");
        var operations = new FakeProfileOperations
        {
            StopResult = false,
            StartResult = true
        };

        var result = ProfileApplier.Apply(
            new DiffResult(new[] { start }, new[] { stop }, Array.Empty<ResolvedApp>()),
            operations,
            log: null);

        Assert.False(result.Success);
        Assert.Single(result.Failures);
        Assert.False(result.Failures[0].Success);
        Assert.Equal(new[] { "stop" }, operations.Stopped);
        Assert.Equal(new[] { "start" }, operations.Started);
    }

    [Fact]
    public void Apply_ReportsCompletedProgressForEachChangedApp()
    {
        var progress = new List<(int completed, int total, string message)>();

        ProfileApplier.Apply(
            new DiffResult(
                new[] { App("start") },
                new[] { App("stop") },
                Array.Empty<ResolvedApp>()),
            new FakeProfileOperations(),
            log: null,
            (completed, total, message) => progress.Add((completed, total, message)));

        Assert.Equal(2, progress.Count);
        Assert.Equal(new[] { 1, 2 }, progress.Select(p => p.completed));
        Assert.All(progress, p => Assert.Equal(2, p.total));
    }

    [Fact]
    public void Apply_AutostartException_IsReported_AndProcessActionStillRuns()
    {
        var app = App("app") with
        {
            Autostart = AutostartMethod.RegistryRunUser,
            AutostartKey = "Vendor"
        };
        var operations = new FakeProfileOperations { ThrowOnEnable = true };

        var result = ProfileApplier.Apply(
            new DiffResult(new[] { app }, Array.Empty<ResolvedApp>(), Array.Empty<ResolvedApp>()),
            operations,
            log: null);

        Assert.False(result.Success);
        Assert.Equal(new[] { "app" }, operations.Started);
        Assert.Contains(result.Failures[0].Errors, e => e.Contains("enable autostart failed"));
    }

    [Fact]
    public void Apply_NoChanges_Succeeds()
    {
        var result = ProfileApplier.Apply(
            new DiffResult(
                Array.Empty<ResolvedApp>(),
                Array.Empty<ResolvedApp>(),
                new[] { App("ok") }),
            new FakeProfileOperations(),
            log: null);

        Assert.True(result.Success);
        Assert.Empty(result.Apps);
    }

    private sealed class FakeProfileOperations : IProfileOperations
    {
        public bool StopResult { get; init; } = true;
        public bool StartResult { get; init; } = true;
        public bool ThrowOnEnable { get; init; }
        public List<string> Stopped { get; } = new();
        public List<string> Started { get; } = new();

        public void DisableAutostart(ResolvedApp app) { }
        public void EnableAutostart(ResolvedApp app)
        {
            if (ThrowOnEnable) throw new InvalidOperationException("denied");
        }

        public bool Stop(ResolvedApp app, Action<string>? log)
        {
            Stopped.Add(app.Id);
            return StopResult;
        }

        public bool Start(ResolvedApp app, Action<string>? log)
        {
            Started.Add(app.Id);
            return StartResult;
        }
    }
}
