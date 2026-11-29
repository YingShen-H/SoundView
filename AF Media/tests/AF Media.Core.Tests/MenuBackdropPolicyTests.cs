using AFMedia.Models;
using AFMedia.Services;
using SoundView.Shared;

namespace AFMedia.Tests;

[TestClass]
public sealed class MenuBackdropPolicyTests
{
    private static readonly SystemBackdropPolicy Allowed = new(true, true, false, 0, false);

    [TestMethod]
    public void SystemRestrictionsOverrideTheSavedBackdropPreference()
    {
        var theme = new ThemeSettings { EnableMenuBackdrop = true };
        SystemBackdropPolicy[] restricted =
        [
            Allowed with { AdvancedEffectsEnabled = false },
            Allowed with { TransparencyEnabled = false },
            Allowed with { HighContrast = true },
            Allowed with { EnergySaverStatus = 1 },
            Allowed with { EnergySaverStatus = 2 },
            Allowed with { RemoteSession = true }
        ];

        foreach (var policy in restricted)
        {
            Assert.IsFalse(MenuBackdropService.ShouldEnable(theme, false, policy), policy.Reason);
        }
        Assert.IsTrue(theme.EnableMenuBackdrop, "A system restriction must not overwrite the user's switch.");
    }

    [TestMethod]
    public void RestoredPolicyRespectsPlatformAndUserSwitch()
    {
        var theme = new ThemeSettings { EnableMenuBackdrop = true };
        Assert.AreEqual(MenuBackdropService.IsSupported,
            MenuBackdropService.ShouldEnable(theme, false, Allowed));
        Assert.IsFalse(MenuBackdropService.ShouldEnable(theme, true, Allowed));
        Assert.IsFalse(MenuBackdropService.ShouldEnable(theme with { EnableMenuBackdrop = false }, false, Allowed));
    }

    [TestMethod]
    public void StatusExplainsTheRelevantRecoveryAction()
    {
        var theme = new ThemeSettings { EnableMenuBackdrop = true };
        Assert.AreEqual("Settings.Appearance.BackdropTransparencyDisabled",
            MenuBackdropService.GetStatusResourceKey(theme, false,
                Allowed with { TransparencyEnabled = false }, nativeSupported: true));
        Assert.AreEqual("Settings.Appearance.BackdropEnergySaver",
            MenuBackdropService.GetStatusResourceKey(theme, false,
                Allowed with { EnergySaverStatus = 2 }, nativeSupported: true));
        Assert.IsNull(MenuBackdropService.GetStatusResourceKey(theme, false, Allowed, nativeSupported: true));
        Assert.IsNull(MenuBackdropService.GetStatusResourceKey(
            theme with { EnableMenuBackdrop = false }, false,
            Allowed with { TransparencyEnabled = false }, nativeSupported: true));
    }
}
