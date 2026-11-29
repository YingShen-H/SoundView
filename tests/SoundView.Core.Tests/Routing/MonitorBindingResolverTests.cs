using System.Text.Json;
using SoundView.Core.Models;
using SoundView.Core.Routing;

namespace SoundView.Core.Tests.Routing;

public sealed class MonitorBindingResolverTests
{
    [Fact]
    public void Synchronize_ThreeMonitorsRenumbered_KeepsAudioWithPhysicalHardware()
    {
        MonitorDeviceMapping[] saved =
        [
            Mapping("DISPLAY1", "serial:a", "path:a", "endpoint:a"),
            Mapping("DISPLAY2", "serial:b", "path:b", "endpoint:b"),
            Mapping("DISPLAY3", "serial:c", "path:c", "endpoint:c")
        ];
        MonitorInfo[] monitors =
        [
            Monitor("DISPLAY1", "serial:c", "path:c"),
            Monitor("DISPLAY2", "serial:a", "path:a"),
            Monitor("DISPLAY3", "serial:b", "path:b")
        ];

        var actual = MonitorBindingResolver.Synchronize(saved, monitors);

        Assert.Equal(3, actual.Count);
        Assert.Equal("endpoint:c", actual.Single(x => x.IsPresent && x.MonitorId == "DISPLAY1").OutputDeviceId);
        Assert.Equal("endpoint:a", actual.Single(x => x.IsPresent && x.MonitorId == "DISPLAY2").OutputDeviceId);
        Assert.Equal("endpoint:b", actual.Single(x => x.IsPresent && x.MonitorId == "DISPLAY3").OutputDeviceId);
        Assert.All(actual, x => Assert.False(x.RequiresConfirmation));
    }

    [Fact]
    public void Synchronize_DisconnectedThenReconnected_PreservesOriginalEndpoint()
    {
        var saved = Mapping("DISPLAY2", "serial:a", "path:a", "endpoint:missing");

        var disconnected = MonitorBindingResolver.Synchronize([saved], []);
        var reconnected = MonitorBindingResolver.Synchronize(disconnected, [Monitor("DISPLAY1", "serial:a", "path:a")]);

        Assert.False(Assert.Single(disconnected).IsPresent);
        var restored = Assert.Single(reconnected);
        Assert.True(restored.IsPresent);
        Assert.Equal("DISPLAY1", restored.MonitorId);
        Assert.Equal("endpoint:missing", restored.OutputDeviceId);
        Assert.Equal("Original audio", restored.SavedOutputDeviceName);
    }

    [Fact]
    public void Synchronize_ReliableHardwareMovesToAnotherConnector_RestoresBinding()
    {
        var saved = Mapping("DISPLAY1", "serial:a", "path:old", "endpoint:a");

        var actual = MonitorBindingResolver.Synchronize([saved], [Monitor("DISPLAY4", "serial:a", "path:new")]);

        var restored = Assert.Single(actual);
        Assert.True(restored.IsPresent);
        Assert.Equal("endpoint:a", restored.OutputDeviceId);
        Assert.Equal("path:new", restored.HardwareIdentity!.ConnectionId);
        Assert.Equal("Current DISPLAY4", restored.MonitorName);
    }

    [Fact]
    public void Synchronize_SameModelWithDifferentSerial_DoesNotInheritBinding()
    {
        var saved = Mapping("DISPLAY1", "DEL:1234:serial-a", "path:old", "endpoint:a");

        var actual = MonitorBindingResolver.Synchronize([saved], [Monitor("DISPLAY1", "DEL:1234:serial-b", "path:new")]);

        Assert.False(actual.Single(x => x.OutputDeviceId == "endpoint:a").IsPresent);
        var current = Assert.Single(actual.Where(x => x.IsPresent));
        Assert.Null(current.OutputDeviceId);
        Assert.True(current.RequiresConfirmation);
    }

    [Fact]
    public void Synchronize_LegacyMappingWithSameDisplayNumber_StaysOfflineUntilUserConfirmsNewRow()
    {
        var legacy = new MonitorDeviceMapping("DISPLAY1", "Old monitor", "endpoint:legacy", true, "Old audio");

        var actual = MonitorBindingResolver.Synchronize([legacy], [Monitor("DISPLAY1", "serial:a", "path:a")]);

        Assert.Equal(2, actual.Count);
        var retained = actual.Single(x => x.OutputDeviceId == "endpoint:legacy");
        Assert.False(retained.IsPresent);
        Assert.Null(retained.HardwareIdentity);
        Assert.True(retained.RequiresConfirmation);
        var current = Assert.Single(actual.Where(x => x.IsPresent));
        Assert.Null(current.OutputDeviceId);
        Assert.Equal("serial:a", current.HardwareIdentity!.HardwareId);
        Assert.True(current.RequiresConfirmation);
    }

    [Fact]
    public void Synchronize_UnboundLegacyRowWithUnknownCurrentIdentity_StaysOffline()
    {
        var legacy = new MonitorDeviceMapping("DISPLAY1", "Old monitor", null, true);
        var unknown = Monitor("DISPLAY1", null, null) with { HardwareIdentity = null };

        var first = MonitorBindingResolver.Synchronize([legacy], [unknown]);
        var second = MonitorBindingResolver.Synchronize(first, [unknown]);

        Assert.Equal(2, second.Count);
        Assert.False(second.Single(x => x.HardwareIdentity is null).IsPresent);
        var current = Assert.Single(second.Where(x => x.IsPresent));
        Assert.False(MonitorBindingResolver.CanBind(current.HardwareIdentity));
    }

    [Fact]
    public void Synchronize_IdentityQueryFails_DoesNotEraseSavedIdentityOrEndpoint()
    {
        var saved = Mapping("DISPLAY1", "serial:a", "path:a", "endpoint:a");
        var unknown = Monitor("DISPLAY1", null, null) with { HardwareIdentity = null };

        var actual = MonitorBindingResolver.Synchronize([saved], [unknown]);

        var retained = actual.Single(x => x.OutputDeviceId == "endpoint:a");
        Assert.False(retained.IsPresent);
        Assert.Equal("serial:a", retained.HardwareIdentity!.HardwareId);
        Assert.Equal("path:a", retained.HardwareIdentity.ConnectionId);
        Assert.Null(Assert.Single(actual.Where(x => x.IsPresent)).OutputDeviceId);
    }

    [Fact]
    public void Synchronize_RepeatedUnknownSnapshot_DoesNotAddAnotherUnboundRowEveryRefresh()
    {
        var saved = Mapping("DISPLAY1", "serial:a", "path:a", "endpoint:a");
        var unknown = Monitor("DISPLAY1", null, null) with { HardwareIdentity = null };

        var first = MonitorBindingResolver.Synchronize([saved], [unknown]);
        var second = MonitorBindingResolver.Synchronize(first, [unknown]);
        var third = MonitorBindingResolver.Synchronize(second, [unknown]);

        Assert.Equal(2, first.Count);
        Assert.Equal(2, second.Count);
        Assert.Equal(2, third.Count);
        Assert.Single(third.Where(x => x.IsPresent));
        Assert.Equal("endpoint:a", third.Single(x => !x.IsPresent).OutputDeviceId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Synchronize_UnknownIdentityReturnsAfterOfflineSnapshot_ReusesUnboundPlaceholder(bool knownWhileOffline)
    {
        var unknown = Monitor("DISPLAY1", null, null) with { HardwareIdentity = null };
        var first = MonitorBindingResolver.Synchronize([], [unknown]);
        var intermediate = MonitorBindingResolver.Synchronize(first,
            knownWhileOffline ? [Monitor("DISPLAY1", "serial:a", "path:a")] : []);

        var secondUnknown = MonitorBindingResolver.Synchronize(intermediate, [unknown]);
        var secondIntermediate = MonitorBindingResolver.Synchronize(secondUnknown,
            knownWhileOffline ? [Monitor("DISPLAY1", "serial:a", "path:a")] : []);
        var thirdUnknown = MonitorBindingResolver.Synchronize(secondIntermediate, [unknown]);

        Assert.Equal(knownWhileOffline ? 2 : 1, thirdUnknown.Count);
        Assert.Single(thirdUnknown.Where(x => x.IsPresent));
        Assert.All(thirdUnknown, x => Assert.Null(x.OutputDeviceId));
    }

    [Theory]
    [InlineData("path:a", true)]
    [InlineData("path:b", false)]
    public void Synchronize_NoSerial_CanOnlyRestoreOnTheSameConnector(string connection, bool expectedRestored)
    {
        var saved = Mapping("DISPLAY1", null, "path:a", "endpoint:a");

        var actual = MonitorBindingResolver.Synchronize([saved], [Monitor("DISPLAY3", null, connection)]);

        var current = Assert.Single(actual.Where(x => x.IsPresent));
        Assert.Equal(expectedRestored ? "endpoint:a" : null, current.OutputDeviceId);
        Assert.False(current.RequiresConfirmation);
        Assert.Equal(expectedRestored ? 1 : 2, actual.Count);
    }

    [Fact]
    public void Synchronize_AnotherHardwareUsesSameConnector_DoesNotInheritBinding()
    {
        var saved = Mapping("DISPLAY1", "serial:a", "path:shared", "endpoint:a");

        var actual = MonitorBindingResolver.Synchronize([saved], [Monitor("DISPLAY1", "serial:b", "path:shared")]);

        Assert.False(actual.Single(x => x.OutputDeviceId == "endpoint:a").IsPresent);
        Assert.Null(Assert.Single(actual.Where(x => x.IsPresent)).OutputDeviceId);
    }

    [Fact]
    public void Synchronize_Base64HardwareKeysDifferOnlyByCase_AreDifferentPhysicalHardware()
    {
        var saved = Mapping("DISPLAY1", "EDID:QUJD:MTIz:QQ==", "path:a", "endpoint:a");

        var actual = MonitorBindingResolver.Synchronize([saved],
            [Monitor("DISPLAY1", "EDID:qujd:MTIz:QQ==", "path:a")]);

        Assert.False(actual.Single(x => x.OutputDeviceId == "endpoint:a").IsPresent);
        Assert.Null(Assert.Single(actual.Where(x => x.IsPresent)).OutputDeviceId);
    }

    [Fact]
    public void Synchronize_Base64HardwareKeysDifferOnlyByCase_DoNotCreateFalseSerialCollision()
    {
        MonitorDeviceMapping[] saved =
        [
            Mapping("DISPLAY1", "EDID:QUJD:MTIz:QQ==", "path:a", "endpoint:a"),
            Mapping("DISPLAY2", "EDID:qujd:MTIz:QQ==", "path:b", "endpoint:b")
        ];

        var actual = MonitorBindingResolver.Synchronize(saved,
        [
            Monitor("DISPLAY1", "EDID:QUJD:MTIz:QQ==", "path:b"),
            Monitor("DISPLAY2", "EDID:qujd:MTIz:QQ==", "path:a")
        ]);

        Assert.Equal("endpoint:a", actual.Single(x => x.MonitorId == "DISPLAY1").OutputDeviceId);
        Assert.Equal("endpoint:b", actual.Single(x => x.MonitorId == "DISPLAY2").OutputDeviceId);
        Assert.All(actual, x => Assert.False(x.HardwareIdentity!.IsAmbiguous));
    }

    [Fact]
    public void Synchronize_CurrentSerialCollision_UsesConnectionsAndRemembersCollisionAfterUnplug()
    {
        MonitorDeviceMapping[] saved =
        [
            Mapping("DISPLAY1", "serial:duplicate", "path:a", "endpoint:a"),
            Mapping("DISPLAY2", "serial:duplicate", "path:b", "endpoint:b")
        ];

        var bothConnected = MonitorBindingResolver.Synchronize(saved,
        [
            Monitor("DISPLAY1", "serial:duplicate", "path:b"),
            Monitor("DISPLAY2", "serial:duplicate", "path:a")
        ]);
        var oneMoved = MonitorBindingResolver.Synchronize(bothConnected,
            [Monitor("DISPLAY1", "serial:duplicate", "path:new")]);

        Assert.Equal("endpoint:b", bothConnected.Single(x => x.MonitorId == "DISPLAY1").OutputDeviceId);
        Assert.Equal("endpoint:a", bothConnected.Single(x => x.MonitorId == "DISPLAY2").OutputDeviceId);
        Assert.All(bothConnected, x => Assert.True(x.HardwareIdentity!.IsAmbiguous));
        Assert.All(oneMoved, x => Assert.True(x.HardwareIdentity!.IsAmbiguous));
        Assert.Null(Assert.Single(oneMoved.Where(x => x.IsPresent)).OutputDeviceId);
        Assert.Equal(2, oneMoved.Count(x => !x.IsPresent));
    }

    [Fact]
    public void Synchronize_OneSavedCollisionFlag_PreventsHardwareMatchingAfterOtherScreenIsRemoved()
    {
        var saved = Mapping("DISPLAY1", "serial:duplicate", "path:a", "endpoint:a", true);

        var actual = MonitorBindingResolver.Synchronize([saved], [Monitor("DISPLAY4", "serial:duplicate", "path:new")]);

        Assert.False(actual.Single(x => x.OutputDeviceId == "endpoint:a").IsPresent);
        var current = Assert.Single(actual.Where(x => x.IsPresent));
        Assert.Null(current.OutputDeviceId);
        Assert.True(current.HardwareIdentity!.IsAmbiguous);
    }

    [Fact]
    public void Synchronize_CurrentCollisionMarksOfflineSavedMappingAsAmbiguous()
    {
        var saved = Mapping("DISPLAY1", "serial:duplicate", "path:old", "endpoint:a");

        var actual = MonitorBindingResolver.Synchronize([saved],
        [
            Monitor("DISPLAY1", "serial:duplicate", "path:a"),
            Monitor("DISPLAY2", "serial:duplicate", "path:b")
        ]);

        var offline = actual.Single(x => x.OutputDeviceId == "endpoint:a");
        Assert.False(offline.IsPresent);
        Assert.True(offline.HardwareIdentity!.IsAmbiguous);
        Assert.All(actual.Where(x => x.IsPresent), x => Assert.Null(x.OutputDeviceId));
    }

    [Fact]
    public void Synchronize_ReliableHardwareIsMatchedBeforeAnotherMonitorCanClaimItsOldConnection()
    {
        var saved = Mapping("DISPLAY1", "serial:a", "path:old", "endpoint:a");

        var actual = MonitorBindingResolver.Synchronize([saved],
        [
            Monitor("DISPLAY1", null, "path:old"),
            Monitor("DISPLAY2", "serial:a", "path:new")
        ]);

        Assert.Equal("endpoint:a", actual.Single(x => x.IsPresent && x.MonitorId == "DISPLAY2").OutputDeviceId);
        Assert.Null(actual.Single(x => x.IsPresent && x.MonitorId == "DISPLAY1").OutputDeviceId);
        Assert.Equal(2, actual.Count);
    }

    [Fact]
    public void Synchronize_ConflictingDuplicateSavedRows_RequiresAnExplicitChoice()
    {
        var first = Mapping("DISPLAY1", "serial:a", "path:a", "endpoint:first");
        var duplicate = Mapping("DISPLAY2", "serial:a", "path:a", "endpoint:second");

        var actual = MonitorBindingResolver.Synchronize([first, duplicate], [Monitor("DISPLAY4", "serial:a", "path:a")]);

        Assert.Equal(3, actual.Count);
        var current = Assert.Single(actual.Where(x => x.IsPresent));
        Assert.Null(current.OutputDeviceId);
        Assert.True(current.RequiresConfirmation);
        Assert.Equal(2, actual.Count(x => !x.IsPresent));
        Assert.Equal(new[] { "endpoint:first", "endpoint:second" }, actual.Where(x => !x.IsPresent).Select(x => x.OutputDeviceId));
    }

    [Fact]
    public void Synchronize_ConflictPlaceholder_IsStableAndExplicitChoiceDoesNotRestoreOldEndpoints()
    {
        var first = Mapping("DISPLAY1", "serial:a", "path:a", "endpoint:first");
        var duplicate = Mapping("DISPLAY2", "serial:a", "path:a", "endpoint:second");
        MonitorInfo[] snapshot = [Monitor("DISPLAY4", "serial:a", "path:a")];
        var conflict = MonitorBindingResolver.Synchronize([first, duplicate], snapshot);

        var refreshed = MonitorBindingResolver.Synchronize(conflict, snapshot);

        Assert.Equal(3, refreshed.Count);
        var pending = Assert.Single(refreshed.Where(x => x.IsPresent));
        Assert.Null(pending.OutputDeviceId);
        Assert.True(pending.RequiresConfirmation);

        var userConfirmed = refreshed.Select(mapping => mapping.IsPresent
            ? mapping with { OutputDeviceId = "endpoint:chosen", RequiresConfirmation = false }
            : mapping).ToArray();
        var afterChoice = MonitorBindingResolver.Synchronize(userConfirmed, snapshot);

        Assert.Equal(3, afterChoice.Count);
        var current = Assert.Single(afterChoice.Where(x => x.IsPresent));
        Assert.Equal("endpoint:chosen", current.OutputDeviceId);
        Assert.False(current.RequiresConfirmation);
        Assert.Equal(new[] { "endpoint:first", "endpoint:second" },
            afterChoice.Where(x => !x.IsPresent).Select(x => x.OutputDeviceId));
    }

    [Fact]
    public void Synchronize_ConfirmedConflictChoice_SurvivesDisconnectAndJsonRestart()
    {
        var first = Mapping("DISPLAY1", "serial:a", "path:a", "endpoint:first");
        var duplicate = Mapping("DISPLAY2", "serial:a", "path:a", "endpoint:second");
        MonitorInfo[] snapshot = [Monitor("DISPLAY4", "serial:a", "path:a")];
        var conflict = MonitorBindingResolver.Synchronize([first, duplicate], snapshot);
        Assert.All(conflict.Where(x => !x.IsPresent), x => Assert.True(x.RequiresConfirmation));
        var userConfirmed = conflict.Select(mapping => mapping.IsPresent
            ? mapping with { OutputDeviceId = "endpoint:chosen", RequiresConfirmation = false }
            : mapping).ToArray();
        var disconnected = MonitorBindingResolver.Synchronize(userConfirmed, []);
        var reloaded = JsonSerializer.Deserialize<MonitorDeviceMapping[]>(JsonSerializer.Serialize(disconnected))!;

        var restored = MonitorBindingResolver.Synchronize(reloaded, snapshot);

        Assert.Equal(3, restored.Count);
        var current = Assert.Single(restored.Where(x => x.IsPresent));
        Assert.Equal("endpoint:chosen", current.OutputDeviceId);
        Assert.False(current.RequiresConfirmation);
        Assert.All(restored.Where(x => !x.IsPresent), x => Assert.True(x.RequiresConfirmation));
    }

    [Fact]
    public void Synchronize_MultipleConfirmedCandidates_RequiresChoiceEvenWithOnePreviouslyOnline()
    {
        var first = Mapping("DISPLAY1", "serial:a", "path:a", "endpoint:first");
        var duplicate = Mapping("DISPLAY2", "serial:a", "path:a", "endpoint:second") with { IsPresent = false };

        var actual = MonitorBindingResolver.Synchronize([first, duplicate], [Monitor("DISPLAY4", "serial:a", "path:a")]);

        var current = Assert.Single(actual.Where(x => x.IsPresent));
        Assert.Null(current.OutputDeviceId);
        Assert.True(current.RequiresConfirmation);
        Assert.All(actual.Where(x => !x.IsPresent), x => Assert.True(x.RequiresConfirmation));
    }

    [Fact]
    public void Synchronize_ConflictConfirmation_OnlyInvalidatesCandidatesInTheSameIdentityScope()
    {
        var first = Mapping("DISPLAY1", "serial:a", "path:a", "endpoint:first");
        var duplicate = Mapping("DISPLAY2", "serial:a", "path:a", "endpoint:second");
        var unrelated = Mapping("DISPLAY3", "serial:b", "path:b", "endpoint:unrelated");

        var actual = MonitorBindingResolver.Synchronize([first, duplicate, unrelated],
        [
            Monitor("DISPLAY4", "serial:a", "path:a"),
            Monitor("DISPLAY3", "serial:b", "path:b")
        ]);

        var unrelatedCurrent = actual.Single(x => x.MonitorId == "DISPLAY3");
        Assert.True(unrelatedCurrent.IsPresent);
        Assert.False(unrelatedCurrent.RequiresConfirmation);
        Assert.Equal("endpoint:unrelated", unrelatedCurrent.OutputDeviceId);
        Assert.All(actual.Where(x => x.OutputDeviceId is "endpoint:first" or "endpoint:second"),
            x => Assert.True(x.RequiresConfirmation));
    }

    [Fact]
    public void Synchronize_OneSavedMapping_CannotBeUsedForTwoOnlineMonitors()
    {
        var saved = Mapping("DISPLAY1", "serial:a", "path:a", "endpoint:a");

        var actual = MonitorBindingResolver.Synchronize([saved],
        [
            Monitor("DISPLAY1", "serial:a", "path:a"),
            Monitor("DISPLAY2", "serial:a", "path:b")
        ]);

        Assert.Equal(2, actual.Count(x => x.IsPresent));
        Assert.Single(actual.Where(x => x.IsPresent && x.OutputDeviceId == "endpoint:a"));
        Assert.Null(actual.Single(x => x.MonitorId == "DISPLAY2").OutputDeviceId);
    }

    [Fact]
    public void Synchronize_CloneDisplayWithoutUniqueConnection_DoesNotRestoreOrAllowPersistentBinding()
    {
        var saved = Mapping("DISPLAY1", "serial:a", "path:a", "endpoint:a");
        var clone = Monitor("DISPLAY1", "serial:a", null, true);

        var first = MonitorBindingResolver.Synchronize([saved], [clone]);
        var second = MonitorBindingResolver.Synchronize(first, [clone]);

        var current = Assert.Single(second.Where(x => x.IsPresent));
        Assert.Null(current.OutputDeviceId);
        Assert.True(current.RequiresConfirmation);
        Assert.False(MonitorBindingResolver.CanBind(current.HardwareIdentity));
        Assert.Equal(2, second.Count);
    }

    [Theory]
    [InlineData(2, "serial:a")]
    [InlineData(4, "serial:a")]
    [InlineData(4, "serial:b")]
    public void Synchronize_CollisionHiddenInsideClone_RemainsConnectionScopedAfterOfflineJsonRestart(int physicalCount, string remainingHardware)
    {
        var evidence = physicalCount == 2 ? new[] { "serial:a" } : new[] { "serial:a", "serial:b" };
        var saved = evidence.Select((hardware, index) =>
            Mapping($"DISPLAY{index + 1}", hardware, $"path:old:{index}", $"endpoint:{hardware}")).ToArray();
        var clone = Monitor("DISPLAY1", null, null, true) with
        {
            HardwareIdentity = new(null, null, true, evidence)
        };

        var cloned = MonitorBindingResolver.Synchronize(saved, [clone]);
        var disconnected = MonitorBindingResolver.Synchronize(cloned, []);
        var reloaded = JsonSerializer.Deserialize<MonitorDeviceMapping[]>(JsonSerializer.Serialize(disconnected))!;
        var remaining = MonitorBindingResolver.Synchronize(reloaded,
            [Monitor("DISPLAY1", remainingHardware, "path:new")]);

        Assert.All(cloned.Where(mapping => mapping.OutputDeviceId is not null),
            mapping => Assert.True(mapping.HardwareIdentity!.IsAmbiguous));
        var current = Assert.Single(remaining.Where(mapping => mapping.IsPresent));
        Assert.Null(current.OutputDeviceId);
        Assert.True(current.HardwareIdentity!.IsAmbiguous);
        Assert.All(remaining.Where(mapping => mapping.OutputDeviceId is not null), mapping => Assert.False(mapping.IsPresent));
    }

    [Theory]
    [InlineData("serial:a")]
    [InlineData("serial:b")]
    public void Synchronize_CloneEvidenceSurvivesUnknownReadAndJsonRestart(string remainingHardware)
    {
        var clone = Monitor("DISPLAY1", null, null, true) with
        {
            HardwareIdentity = new(null, null, true, ["serial:a", "serial:b"])
        };
        var unknown = Monitor("DISPLAY1", null, null);
        var cloned = MonitorBindingResolver.Synchronize([], [clone]);

        var unknownSnapshot = MonitorBindingResolver.Synchronize(cloned, [unknown]);
        var disconnected = MonitorBindingResolver.Synchronize(unknownSnapshot, []);
        var reloaded = JsonSerializer.Deserialize<MonitorDeviceMapping[]>(JsonSerializer.Serialize(disconnected))!;
        var remaining = MonitorBindingResolver.Synchronize(reloaded,
            [Monitor("DISPLAY1", remainingHardware, "path:new")]);

        Assert.Equal(new[] { "serial:a", "serial:b" }, Assert.Single(unknownSnapshot).HardwareIdentity!.CollidingHardwareIds);
        var current = Assert.Single(remaining.Where(mapping => mapping.IsPresent));
        Assert.True(current.HardwareIdentity!.IsAmbiguous);
        Assert.Null(current.OutputDeviceId);
    }

    [Fact]
    public void Synchronize_CollisionEvidenceAccumulatesAcrossUnidentifiedSnapshots()
    {
        var firstClone = Monitor("DISPLAY1", null, null, true) with
        {
            HardwareIdentity = new(null, null, true, ["serial:a"])
        };
        var secondClone = firstClone with { HardwareIdentity = new(null, null, true, ["serial:b"]) };
        var first = MonitorBindingResolver.Synchronize([], [firstClone]);

        var second = MonitorBindingResolver.Synchronize(first, [secondClone]);
        var unknown = MonitorBindingResolver.Synchronize(second, [Monitor("DISPLAY1", null, null)]);

        Assert.Equal(new[] { "serial:a", "serial:b" }, Assert.Single(unknown).HardwareIdentity!.CollidingHardwareIds);
    }

    [Fact]
    public void Synchronize_RepeatedEquivalentCloneEvidence_DoesNotChangeMappingEquality()
    {
        MonitorInfo Clone() => Monitor("DISPLAY1", null, null, true) with
        {
            HardwareIdentity = new(null, null, true, new[] { "serial:a", "serial:b" })
        };

        var first = MonitorBindingResolver.Synchronize([], [Clone()]);
        var second = MonitorBindingResolver.Synchronize(first, [Clone()]);

        Assert.True(first.SequenceEqual(second));
        Assert.Equal(first[0].GetHashCode(), second[0].GetHashCode());
    }

    [Fact]
    public void Synchronize_PathMatchesWithMissingHardwareRead_PreservesSavedBindingOffline()
    {
        var saved = Mapping("DISPLAY1", "serial:a", "path:a", "endpoint:a");

        var actual = MonitorBindingResolver.Synchronize([saved], [Monitor("DISPLAY2", null, "path:a")]);

        var retained = actual.Single(x => x.OutputDeviceId == "endpoint:a");
        Assert.False(retained.IsPresent);
        Assert.Equal("serial:a", retained.HardwareIdentity!.HardwareId);
        Assert.Null(Assert.Single(actual.Where(x => x.IsPresent)).OutputDeviceId);
    }

    [Fact]
    public void Synchronize_HardwareMatchesWithMissingConnectionRead_PreservesLastKnownConnection()
    {
        var saved = Mapping("DISPLAY1", "serial:a", "path:a", "endpoint:a");

        var actual = MonitorBindingResolver.Synchronize([saved], [Monitor("DISPLAY2", "serial:a", null)]);

        var current = Assert.Single(actual);
        Assert.True(current.IsPresent);
        Assert.Equal("DISPLAY2", current.MonitorId);
        Assert.Equal("endpoint:a", current.OutputDeviceId);
        Assert.Equal("path:a", current.HardwareIdentity!.ConnectionId);
    }

    [Fact]
    public void Synchronize_NewOrdinaryMonitor_HasNoLegacyConfirmationNotice()
    {
        var actual = MonitorBindingResolver.Synchronize([], [Monitor("DISPLAY1", "serial:a", "path:a")]);

        var current = Assert.Single(actual);
        Assert.True(current.IsPresent);
        Assert.Null(current.OutputDeviceId);
        Assert.False(current.RequiresConfirmation);
    }

    [Fact]
    public void Synchronize_PathOnlyMappingThenNewSerialRead_DoesNotAutomaticallyUpgradeSavedIdentity()
    {
        var saved = Mapping("DISPLAY1", null, "path:a", "endpoint:a");

        var actual = MonitorBindingResolver.Synchronize([saved], [Monitor("DISPLAY1", "serial:a", "path:a")]);

        var retained = actual.Single(x => x.OutputDeviceId == "endpoint:a");
        Assert.False(retained.IsPresent);
        Assert.Null(retained.HardwareIdentity!.HardwareId);
        var current = Assert.Single(actual.Where(x => x.IsPresent));
        Assert.Null(current.OutputDeviceId);
        Assert.True(current.RequiresConfirmation);
    }

    [Fact]
    public void Synchronize_DuplicateLogicalMonitorWithTwoPhysicalTargets_CreatesOneUnbindableOnlineRow()
    {
        var saved = Mapping("DISPLAY1", "serial:a", "path:a", "endpoint:a");

        var actual = MonitorBindingResolver.Synchronize([saved],
        [
            Monitor("DISPLAY1", "serial:a", "path:a"),
            Monitor("DISPLAY1", "serial:b", "path:b")
        ]);

        var current = Assert.Single(actual.Where(x => x.IsPresent));
        Assert.Null(current.OutputDeviceId);
        Assert.False(MonitorBindingResolver.CanBind(current.HardwareIdentity));
        Assert.False(actual.Single(x => x.OutputDeviceId == "endpoint:a").IsPresent);
    }

    [Theory]
    [InlineData(null, null, false, false)]
    [InlineData(" ", "\t", false, false)]
    [InlineData("serial:a", null, false, true)]
    [InlineData(null, "path:a", false, true)]
    [InlineData("serial:a", "path:a", true, true)]
    [InlineData("serial:a", null, true, false)]
    [InlineData(null, null, true, false)]
    public void CanBind_RequiresReliableHardwareOrAUniqueConnection(string? hardware, string? connection, bool ambiguous, bool expected)
    {
        Assert.Equal(expected, MonitorBindingResolver.CanBind(new MonitorHardwareIdentity(hardware, connection, ambiguous)));
    }

    [Fact]
    public void CanBind_NullIdentity_IsFalse()
    {
        Assert.False(MonitorBindingResolver.CanBind(null));
    }

    private static MonitorDeviceMapping Mapping(string id, string? hardware, string? connection, string endpoint, bool ambiguous = false)
        => new(id, $"Saved {id}", endpoint, true, "Original audio", new MonitorHardwareIdentity(hardware, connection, ambiguous));

    private static MonitorInfo Monitor(string id, string? hardware, string? connection, bool ambiguous = false)
        => new(id, $"Current {id}", 0, 0, 1920, 1080, false, new MonitorHardwareIdentity(hardware, connection, ambiguous));
}
