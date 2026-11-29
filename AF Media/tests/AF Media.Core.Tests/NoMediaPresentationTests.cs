using AFMedia.Layout.Defaults;
using AFMedia.Layout.Models;
using AFMedia.Models;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class NoMediaPresentationTests
{
    [TestMethod]
    public void DefaultsKeepExistingNoMediaPresentationAndUseLocalizedCopy()
    {
        var settings = WindowSettings.Default;

        Assert.AreEqual(string.Empty, settings.NoMediaTitle);
        Assert.AreEqual(string.Empty, settings.NoMediaSubtitle);
        Assert.AreEqual(NoMediaPresentationMode.CustomContent, settings.NoMediaMode);
        Assert.IsTrue(settings.NoMediaStateEnabled);
        Assert.IsFalse(settings.HideArtworkWhenNoMedia);
        Assert.IsFalse(settings.HideMiddleContainerWhenNoMedia);
        Assert.IsFalse(settings.HideTrailingContainerWhenNoMedia);
        var state = NoMediaPresentationService.Resolve(settings, hasMediaSession: false);
        Assert.IsTrue(state.ShowArtwork);
        Assert.IsTrue(state.ShowMiddleContainer);
        Assert.IsTrue(state.ShowTrailingContainer);
        Assert.IsTrue(state.UseCustomContent);
        Assert.IsFalse(state.TriggerMiddleContainer);
    }

    [TestMethod]
    public void TriggerContainerModeShowsTriggeredSlotAndDisablesMiddleContainerHide()
    {
        var settings = WindowSettings.Default with
        {
            NoMediaMode = NoMediaPresentationMode.TriggeredContainer,
            HideMiddleContainerWhenNoMedia = true
        };

        var state = NoMediaPresentationService.Resolve(settings, hasMediaSession: false);
        var slots = NoMediaPresentationService.ResolveVisibleSlotIndexes(
            pointerNear: false,
            applicationTriggered: false,
            noMediaTriggered: state.TriggerMiddleContainer);

        Assert.IsTrue(state.ShowMiddleContainer);
        Assert.IsFalse(state.UseCustomContent);
        Assert.IsTrue(state.TriggerMiddleContainer);
        CollectionAssert.AreEqual(new[] { 2 }, slots.ToArray());
    }

    [TestMethod]
    [DataRow(NoMediaPresentationMode.CustomContent)]
    [DataRow(NoMediaPresentationMode.TriggeredContainer)]
    public void DisabledNoMediaStateDoesNotApplyCustomContentOrTriggerMiddleContainer(
        NoMediaPresentationMode mode)
    {
        var settings = WindowSettings.Default with
        {
            NoMediaStateEnabled = false,
            NoMediaMode = mode,
            NoMediaTitle = "Saved custom title",
            NoMediaSubtitle = "Saved custom subtitle"
        };

        var state = NoMediaPresentationService.Resolve(settings, hasMediaSession: false);

        Assert.IsTrue(state.IsNoMedia);
        Assert.IsTrue(state.ShowMiddleContainer);
        Assert.IsFalse(state.UseCustomContent);
        Assert.IsFalse(state.TriggerMiddleContainer);
        CollectionAssert.AreEqual(
            new[] { 0 },
            NoMediaPresentationService.ResolveVisibleSlotIndexes(
                pointerNear: false,
                applicationTriggered: false,
                noMediaTriggered: state.TriggerMiddleContainer).ToArray());
    }

    [TestMethod]
    [DataRow(NoMediaPresentationMode.CustomContent)]
    [DataRow(NoMediaPresentationMode.TriggeredContainer)]
    public void EnabledNoMediaStateKeepsMiddleVisibleAndUsesOnlySelectedPresentationMode(
        NoMediaPresentationMode mode)
    {
        var settings = WindowSettings.Default with
        {
            NoMediaStateEnabled = true,
            NoMediaMode = mode,
            HideMiddleContainerWhenNoMedia = true
        };

        var state = NoMediaPresentationService.Resolve(settings, hasMediaSession: false);

        Assert.IsTrue(state.ShowMiddleContainer);
        Assert.AreEqual(mode == NoMediaPresentationMode.CustomContent, state.UseCustomContent);
        Assert.AreEqual(mode == NoMediaPresentationMode.TriggeredContainer, state.TriggerMiddleContainer);
    }

    [TestMethod]
    [DataRow(NoMediaPresentationMode.CustomContent)]
    [DataRow(NoMediaPresentationMode.TriggeredContainer)]
    public void DisabledNoMediaStateAllowsMiddleHideForEitherSavedMode(NoMediaPresentationMode mode)
    {
        var settings = WindowSettings.Default with
        {
            NoMediaStateEnabled = false,
            NoMediaMode = mode,
            HideMiddleContainerWhenNoMedia = true
        };

        var state = NoMediaPresentationService.Resolve(settings, hasMediaSession: false);

        Assert.IsFalse(state.ShowMiddleContainer);
        Assert.IsFalse(state.UseCustomContent);
        Assert.IsFalse(state.TriggerMiddleContainer);
    }

    [TestMethod]
    [DataRow(NoMediaPresentationMode.CustomContent)]
    [DataRow(NoMediaPresentationMode.TriggeredContainer)]
    public void ExistingMediaSessionDoesNotApplyEitherNoMediaPresentationMode(NoMediaPresentationMode mode)
    {
        var settings = WindowSettings.Default with
        {
            NoMediaStateEnabled = true,
            NoMediaMode = mode
        };

        var state = NoMediaPresentationService.Resolve(settings, hasMediaSession: true);

        Assert.IsFalse(state.IsNoMedia);
        Assert.IsTrue(state.ShowMiddleContainer);
        Assert.IsFalse(state.UseCustomContent);
        Assert.IsFalse(state.TriggerMiddleContainer);
    }

    [TestMethod]
    [DataRow(NoMediaPresentationMode.CustomContent)]
    [DataRow(NoMediaPresentationMode.TriggeredContainer)]
    public void NormalizeEnabledNoMediaStateClosesConflictingMiddleHide(NoMediaPresentationMode mode)
    {
        var settings = WindowSettings.Default with
        {
            NoMediaStateEnabled = true,
            NoMediaMode = mode,
            HideMiddleContainerWhenNoMedia = true
        };

        var normalized = NoMediaPresentationService.NormalizeSettings(settings);

        Assert.IsTrue(normalized.NoMediaStateEnabled);
        Assert.IsFalse(normalized.HideMiddleContainerWhenNoMedia);
        Assert.AreEqual(mode, normalized.NoMediaMode);
    }

    [TestMethod]
    [DataRow(NoMediaPresentationMode.CustomContent)]
    [DataRow(NoMediaPresentationMode.TriggeredContainer)]
    public void NormalizeDisabledNoMediaStatePreservesMiddleHide(NoMediaPresentationMode mode)
    {
        var settings = WindowSettings.Default with
        {
            NoMediaStateEnabled = false,
            NoMediaMode = mode,
            HideMiddleContainerWhenNoMedia = true
        };

        var normalized = NoMediaPresentationService.NormalizeSettings(settings);

        Assert.AreEqual(settings, normalized);
    }

    [TestMethod]
    [DataRow(NoMediaPresentationMode.CustomContent)]
    [DataRow(NoMediaPresentationMode.TriggeredContainer)]
    public void NormalizeAllowsBothNoMediaOptionsToRemainOff(NoMediaPresentationMode mode)
    {
        var settings = WindowSettings.Default with
        {
            NoMediaStateEnabled = false,
            NoMediaMode = mode,
            HideMiddleContainerWhenNoMedia = false
        };

        var normalized = NoMediaPresentationService.NormalizeSettings(settings);

        Assert.AreEqual(settings, normalized);
    }

    [TestMethod]
    public void NoMediaNearStateTakesPriorityOverTriggeredContainerMode()
    {
        var slots = NoMediaPresentationService.ResolveVisibleSlotIndexes(
            pointerNear: true,
            applicationTriggered: false,
            noMediaTriggered: true);

        CollectionAssert.AreEqual(new[] { 1 }, slots.ToArray());
    }

    [TestMethod]
    public void ExistingPausedSessionKeepsNoMediaOptionsInactive()
    {
        var settings = WindowSettings.Default with
        {
            NoMediaStateEnabled = false,
            HideArtworkWhenNoMedia = true,
            HideMiddleContainerWhenNoMedia = true,
            HideTrailingContainerWhenNoMedia = true
        };

        var state = NoMediaPresentationService.Resolve(settings, hasMediaSession: true);

        Assert.IsFalse(state.IsNoMedia);
        Assert.IsTrue(state.ShowArtwork);
        Assert.IsTrue(state.ShowMiddleContainer);
        Assert.IsTrue(state.ShowTrailingContainer);
    }

    [TestMethod]
    public void RuntimeVisibilityRemovesConfiguredRegionsWithoutChangingSavedProfile()
    {
        var savedProfile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var settings = WindowSettings.Default with
        {
            NoMediaStateEnabled = false,
            HideArtworkWhenNoMedia = true,
            HideMiddleContainerWhenNoMedia = true,
            HideTrailingContainerWhenNoMedia = true
        };

        var runtimeProfile = NoMediaPresentationService.ApplyRuntimeVisibility(
            savedProfile,
            settings,
            hasMediaSession: false);

        Assert.HasCount(0, runtimeProfile.Containers);
        Assert.HasCount(3, savedProfile.Containers);
    }

    [TestMethod]
    public void RuntimeVisibilityRestoresAllRegionsWhenMediaSessionReturns()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var settings = WindowSettings.Default with
        {
            NoMediaStateEnabled = false,
            HideArtworkWhenNoMedia = true,
            HideMiddleContainerWhenNoMedia = true,
            HideTrailingContainerWhenNoMedia = true
        };

        var runtimeProfile = NoMediaPresentationService.ApplyRuntimeVisibility(
            profile,
            settings,
            hasMediaSession: true);

        Assert.HasCount(profile.Containers.Count, runtimeProfile.Containers);
        CollectionAssert.AreEqual(
            profile.Containers.Select(container => container.InstanceId).ToArray(),
            runtimeProfile.Containers.Select(container => container.InstanceId).ToArray());
    }

    [TestMethod]
    public void MatchingTriggerKeepsItsContainerVisibleWhileOtherNoMediaRegionsStayHidden()
    {
        var profile = LayoutDefaultTemplates.LoadDocument().Horizontal;
        var triggerContainer = profile.Containers
            .Single(container => container.InstanceId == NoMediaPresentationService.MiddleContainerId) with
        {
            ApplicationTriggers = [new LayoutApplicationTrigger("MusicApp")]
        };
        profile = profile with
        {
            Containers = profile.Containers
                .Select(container => container.InstanceId == triggerContainer.InstanceId ? triggerContainer : container)
                .ToArray()
        };
        var settings = WindowSettings.Default with
        {
            NoMediaStateEnabled = false,
            HideArtworkWhenNoMedia = true,
            HideMiddleContainerWhenNoMedia = true,
            HideTrailingContainerWhenNoMedia = true
        };

        var runtimeProfile = NoMediaPresentationService.ApplyRuntimeVisibility(
            profile,
            settings,
            hasMediaSession: false,
            applicationTriggeredContainerIds: new HashSet<string>([triggerContainer.InstanceId], StringComparer.Ordinal));

        CollectionAssert.AreEqual(
            new[] { triggerContainer.InstanceId },
            runtimeProfile.Containers.Select(container => container.InstanceId).ToArray());
    }

    [TestMethod]
    public void TriggeredContainerDisplaysOnlyTriggeredSlot()
    {
        CollectionAssert.AreEqual(
            new[] { 2 },
            NoMediaPresentationService.ResolveVisibleSlotIndexes(
                pointerNear: false,
                applicationTriggered: false,
                noMediaTriggered: true).ToArray());
    }

    [TestMethod]
    public void NearSlotTakesPriorityWhenPointerIsNearAndApplicationIsTriggered()
    {
        CollectionAssert.AreEqual(
            new[] { 1 },
            NoMediaPresentationService.ResolveVisibleSlotIndexes(
                pointerNear: true,
                applicationTriggered: true,
                noMediaTriggered: true).ToArray());
    }

    [TestMethod]
    public void NearContainerDisplaysOnlyNearSlotWhenNotTriggered()
    {
        CollectionAssert.AreEqual(
            new[] { 1 },
            NoMediaPresentationService.ResolveVisibleSlotIndexes(pointerNear: true, applicationTriggered: false).ToArray());
    }

    [TestMethod]
    public void AwayContainerDisplaysOnlyLeaveSlotWhenNotTriggered()
    {
        CollectionAssert.AreEqual(
            new[] { 0 },
            NoMediaPresentationService.ResolveVisibleSlotIndexes(pointerNear: false, applicationTriggered: false).ToArray());
    }
}
