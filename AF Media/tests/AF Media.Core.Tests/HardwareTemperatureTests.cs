using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class HardwareTemperatureTests
{
    [TestMethod]
    public void SnapshotParserReadsSupportedIntegerTemperatures()
    {
        var parsed = HardwareTemperatureService.TryParseSnapshot(
            "{\"cpu\":65,\"gpu\":43}",
            out var snapshot);

        Assert.IsTrue(parsed);
        Assert.AreEqual(65, snapshot.CpuTemperatureCelsius);
        Assert.AreEqual(43, snapshot.GpuTemperatureCelsius);
    }

    [TestMethod]
    [DataRow("{\"cpu\":null,\"gpu\":43}", null, 43)]
    [DataRow("{\"cpu\":-21,\"gpu\":151}", null, null)]
    [DataRow("{\"cpu\":65.5,\"gpu\":\"43\"}", null, null)]
    public void SnapshotParserTreatsUnsupportedValuesAsUnavailable(
        string json,
        int? expectedCpu,
        int? expectedGpu)
    {
        var parsed = HardwareTemperatureService.TryParseSnapshot(json, out var snapshot);

        Assert.IsTrue(parsed);
        Assert.AreEqual(expectedCpu, snapshot.CpuTemperatureCelsius);
        Assert.AreEqual(expectedGpu, snapshot.GpuTemperatureCelsius);
    }

    [TestMethod]
    [DataRow("[]")]
    [DataRow("null")]
    public void SnapshotParserRejectsNonObjectJson(string json)
    {
        var parsed = HardwareTemperatureService.TryParseSnapshot(json, out var snapshot);

        Assert.IsFalse(parsed);
        Assert.IsNull(snapshot.CpuTemperatureCelsius);
        Assert.IsNull(snapshot.GpuTemperatureCelsius);
    }

    [TestMethod]
    public void SnapshotParserRejectsMalformedJson()
    {
        var parsed = HardwareTemperatureService.TryParseSnapshot(
            "not-json",
            out var snapshot);

        Assert.IsFalse(parsed);
        Assert.IsNull(snapshot.CpuTemperatureCelsius);
        Assert.IsNull(snapshot.GpuTemperatureCelsius);
    }
}
