using AFMedia.Models;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class FontAndFormattingTests
{
    [TestMethod]
    [DataRow(100, FontSettings.MinWeight)]
    [DataRow(FontSettings.DefaultWeight, FontSettings.DefaultWeight)]
    [DataRow(1200, FontSettings.MaxWeight)]
    public void NormalizeWeight_ClampsToSupportedRange(int value, int expected)
    {
        Assert.AreEqual(expected, FontSettings.NormalizeWeight(value));
    }

    [TestMethod]
    public void ResolveText_PutsLatinFontBeforeCjkFallbacks()
    {
        var resolved = FontSettings.ResolveText(
            LatinFontPreset.Arial,
            CjkFontPreset.MicrosoftYaHei);

        Assert.StartsWith("Arial, Microsoft YaHei UI", resolved, StringComparison.Ordinal);
        Assert.Contains("Microsoft JhengHei", resolved, StringComparison.Ordinal);
    }

    [TestMethod]
    public void MetricFormatter_FormatsLargeProcessMemoryInGigabytes()
    {
        var sample = new SystemMetricsSnapshot(40, 12, 8, 1536);

        Assert.AreEqual("APP 1.5G", MetricTextFormatter.Format(sample, MetricKind.ProcessMemory));
    }

    [TestMethod]
    public void MetricFormatter_FormatsGameFpsAndUnavailablePlaceholders()
    {
        var unavailable = new SystemMetricsSnapshot(40, null, null, 0);
        var available = unavailable with { GameFramesPerSecond = 144 };

        Assert.AreEqual("CPU --", MetricTextFormatter.Format(unavailable, MetricKind.SystemCpu));
        Assert.AreEqual("GPU --", MetricTextFormatter.Format(unavailable, MetricKind.SystemGpu));
        Assert.AreEqual("FPS --", MetricTextFormatter.Format(unavailable, MetricKind.GameFps));
        Assert.AreEqual("FPS 144", MetricTextFormatter.Format(available, MetricKind.GameFps));
    }

    [TestMethod]
    public void MetricFormatter_FormatsCpuAndGpuTemperatures()
    {
        var unavailable = new SystemMetricsSnapshot(40, null, null, 0);
        var available = unavailable with
        {
            CpuTemperatureCelsius = 65,
            GpuTemperatureCelsius = 43
        };

        Assert.AreEqual("CPU --°C", MetricTextFormatter.Format(unavailable, MetricKind.CpuTemperature));
        Assert.AreEqual("GPU --°C", MetricTextFormatter.Format(unavailable, MetricKind.GpuTemperature));
        Assert.AreEqual("CPU 65°C", MetricTextFormatter.Format(available, MetricKind.CpuTemperature));
        Assert.AreEqual("GPU 43°C", MetricTextFormatter.Format(available, MetricKind.GpuTemperature));
    }

    [TestMethod]
    public void MetricFormatter_RotatesTemperatureMetricsWithoutChangingLegacyOrder()
    {
        var sample = new SystemMetricsSnapshot(40, 12, 8, 1536)
        {
            GameFramesPerSecond = 144,
            CpuTemperatureCelsius = 65,
            GpuTemperatureCelsius = 43
        };
        var settings = MetricSettings.Default with
        {
            ShowSystemMemory = false,
            ShowSystemCpu = true,
            ShowSystemGpu = false,
            ShowProcessMemory = false,
            ShowCpuTemperature = true,
            ShowGpuTemperature = true,
            ShowGameFps = true
        };

        Assert.AreEqual(4, settings.SelectedCount);
        Assert.AreEqual("CPU 12%", MetricTextFormatter.Format(sample, settings, 0));
        Assert.AreEqual("CPU 65°C", MetricTextFormatter.Format(sample, settings, 1));
        Assert.AreEqual("GPU 43°C", MetricTextFormatter.Format(sample, settings, 2));
        Assert.AreEqual("FPS 144", MetricTextFormatter.Format(sample, settings, 3));
    }

    [TestMethod]
    [DataRow(0, 0)]
    [DataRow(120, 1)]
    [DataRow(-240, 2)]
    [DataRow(121, 2)]
    public void WheelInput_NormalizesStepMagnitude(int delta, int expected)
    {
        Assert.AreEqual(expected, WheelInput.GetStepCount(delta));
    }

    [TestMethod]
    public void WheelInput_MovesCircularlyInBothDirections()
    {
        Assert.AreEqual(0, WheelInput.MoveCircular(2, 1, 3));
        Assert.AreEqual(2, WheelInput.MoveCircular(0, -1, 3));
    }
}
