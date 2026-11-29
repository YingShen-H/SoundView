using System.Diagnostics;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class PresentMonFpsTests
{
    [TestMethod]
    [DataRow("AFMediaFps_1", true)]
    [DataRow("AFMediaFps_52852", true)]
    [DataRow("AFMediaFps", false)]
    [DataRow("AFMediaFps_", false)]
    [DataRow("AFMediaFps_current", false)]
    [DataRow("Other_52852", false)]
    public void LegacySessionMatcherOnlyAcceptsPidBasedAfMediaNames(string name, bool expected)
    {
        Assert.AreEqual(expected, EtwTraceSessionService.IsLegacyPresentMonSessionName(name));
    }

    [TestMethod]
    public void PresentMonUsesOneStableTraceSessionNameAcrossRestarts()
    {
        Assert.AreEqual("AFMediaFps", PresentMonFpsService.TraceSessionName);

        var startInfo = new ProcessStartInfo();
        PresentMonFpsService.AddArguments(startInfo, 42);

        CollectionAssert.Contains(startInfo.ArgumentList, "--stop_existing_session");
        CollectionAssert.Contains(startInfo.ArgumentList, "--no_track_display");
        CollectionAssert.Contains(startInfo.ArgumentList, PresentMonFpsService.TraceSessionName);
    }

    [TestMethod]
    public void PresentMonCsvCalculatorUsesDominantSwapChainAndOneSecondWindow()
    {
        var calculator = new PresentMonCsvFpsCalculator();
        calculator.ProcessLine("Application,ProcessID,SwapChainAddress,CPUStartQPCTime,MsBetweenAppStart");
        for (var index = 0; index <= 60; index++)
        {
            calculator.ProcessLine($"game.exe,42,0xMAIN,{index * (1000d / 60d):0.0000},16.6667");
            if (index % 20 == 0)
            {
                calculator.ProcessLine($"game.exe,42,0xOVERLAY,{index * (1000d / 60d):0.0000},333.3333");
            }
        }

        Assert.IsTrue(calculator.TryGetFramesPerSecond(out var fps));
        Assert.AreEqual(60, fps);
    }

    [TestMethod]
    public void PresentMonCsvCalculatorHandlesQuotedFieldsAndReset()
    {
        var calculator = new PresentMonCsvFpsCalculator();
        calculator.ProcessLine("Application,ProcessID,SwapChainAddress,CPUStartQPCTime");
        calculator.ProcessLine("\"game,client.exe\",42,0x1,0");
        calculator.ProcessLine("\"game,client.exe\",42,0x1,500");
        calculator.ProcessLine("\"game,client.exe\",42,0x1,1000");

        Assert.IsTrue(calculator.TryGetFramesPerSecond(out var fps));
        Assert.AreEqual(2, fps);

        calculator.Reset();
        Assert.IsFalse(calculator.TryGetFramesPerSecond(out _));
    }
}
