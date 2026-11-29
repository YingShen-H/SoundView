using SoundView.Platform.Windows;

namespace SoundView.Platform.Tests.Windows;

public sealed class MonitorOperationGateTests
{
    [Fact]
    public async Task GatePreventsConcurrentWritesForSameMonitorAndAllowsOtherMonitors()
    {
        var gate = new MonitorOperationGate();
        var operationCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        var firstOperation = gate.RunAsync("monitor-a", () =>
        {
            calls++;
            return operationCompletion.Task;
        });
        var duplicateOperation = gate.RunAsync("monitor-a", () =>
        {
            calls++;
            return Task.CompletedTask;
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => duplicateOperation);
        await gate.RunAsync("monitor-b", () => Task.CompletedTask);
        Assert.Equal(1, calls);

        operationCompletion.SetResult(true);
        await firstOperation;

        await gate.RunAsync("monitor-a", () => Task.CompletedTask);
        Assert.Equal(1, calls);
    }
}
