using AFMedia.Layout.Models;
using AFMedia.Services;
using AFMedia.Layout.Defaults;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class ApplicationTriggerMonitorServiceTests
{
    [TestMethod]
    public void TriggerRuleMatchesByProcessNameOnly()
    {
        var rules = new[]
        {
            new LayoutApplicationTrigger("Game.exe", "C:\\Games\\Game.exe")
        };
        var unrelatedProcesses = new (string ProcessName, string? ExecutablePath)[]
        {
            ("Game", "C:\\Other\\Game.exe"),
            ("Other", "C:\\Games\\Game.exe")
        };

        Assert.IsTrue(ApplicationTriggerMonitorService.MatchesAnyRule(rules, unrelatedProcesses));
        Assert.IsTrue(ApplicationTriggerMonitorService.MatchesAnyRule(
            rules,
            [("Game", (string?)"C:\\Other\\Game.exe")]));
    }

    [TestMethod]
    public void NameOnlyRuleDoesNotRequireExecutablePathAccess()
    {
        Assert.IsTrue(ApplicationTriggerMonitorService.MatchesAnyRule(
            [new LayoutApplicationTrigger("Game")],
            [("Game", null)]));
    }

    [TestMethod]
    public void UpdateRulesRecognizesMatchingProcessAlreadyRunningAtStartup()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var container = profile.Containers[1] with
        {
            ApplicationTriggers = [new LayoutApplicationTrigger("MusicApp.exe")]
        };
        profile = profile with
        {
            Containers = profile.Containers
                .Select((candidate, index) => index == 1 ? container : candidate)
                .ToArray()
        };
        using var service = new ApplicationTriggerMonitorService(
            () => [("MusicApp", (string?)null)]);

        service.UpdateRules(profile);

        Assert.IsTrue(service.IsTriggered(container.InstanceId));
    }
}
