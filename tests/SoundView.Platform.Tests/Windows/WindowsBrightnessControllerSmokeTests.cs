using SoundView.Platform.Windows;
using Xunit.Abstractions;

namespace SoundView.Platform.Tests.Windows;

public sealed class WindowsBrightnessControllerSmokeTests
{
    private readonly ITestOutputHelper _output;

    public WindowsBrightnessControllerSmokeTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task GetStatesAsync_EnumeratesDisplaysWithoutChangingBrightness()
    {
        foreach (var target in new MonitorEnumerator().GetPhysicalDisplayTargets())
        {
            _output.WriteLine($"Target: {target.DisplayName} | Internal={target.IsInternal} | {target.Id}");
        }

        var states = await new WindowsBrightnessController().GetStatesAsync(CancellationToken.None);

        foreach (var state in states)
        {
            _output.WriteLine($"{state.DisplayName} | {state.Id} | {state.Percent?.ToString("F0") ?? "-"}% | {state.StatusMessage ?? "可调"}");
        }

        Assert.NotEmpty(states);
        Assert.Equal(states.Count, states.Select(state => state.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(states.Where(state => state.Percent.HasValue), state =>
            Assert.InRange(state.Percent!.Value, 0, 100));
    }
}
