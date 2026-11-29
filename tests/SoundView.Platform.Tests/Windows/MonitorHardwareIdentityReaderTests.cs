using SoundView.Platform.Windows;

namespace SoundView.Platform.Tests.Windows;

public sealed class MonitorHardwareIdentityReaderTests
{
    [Fact]
    public void Build_NormalizesWmiFieldsAndMatchesCcdInterfacePath()
    {
        var result = MonitorHardwareIdentityReader.Build(
            [Target("DISPLAY1", @"\\?\DISPLAY#DELA001#UID1#{guid}")],
            [Reading(@"display\dela001\uid1_0", " del\0 ", " aa01 ", " sn-42\0")]);

        var metadata = result["DISPLAY1"];
        Assert.Equal("EDID1.REVM.QUEwMQ==.U04tNDI=", metadata.HardwareIdentity.HardwareId);
        Assert.Equal(@"DISPLAY\DELA001\UID1", metadata.HardwareIdentity.ConnectionId);
        Assert.Equal("Dell Screen", metadata.DisplayName);
        Assert.False(metadata.HardwareIdentity.IsAmbiguous);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("00000000")]
    [InlineData("0x00000000")]
    [InlineData("FFFFFFFF")]
    [InlineData("0xFFFFFFFF")]
    [InlineData("Unknown")]
    [InlineData("N/A")]
    [InlineData("Serial Number")]
    [InlineData("Serial No.")]
    [InlineData("1234567")]
    [InlineData("1234567890")]
    [InlineData("To Be Filled By O.E.M.")]
    public void Build_InvalidSerialUsesOnlyConnectionIdentity(string? serial)
    {
        var result = MonitorHardwareIdentityReader.Build(
            [Target("DISPLAY1", @"DISPLAY\DELA001\UID1")],
            [Reading(@"DISPLAY\DELA001\UID1_0", "DEL", "AA01", serial)]);

        Assert.Null(result["DISPLAY1"].HardwareIdentity.HardwareId);
        Assert.Equal(@"DISPLAY\DELA001\UID1", result["DISPLAY1"].HardwareIdentity.ConnectionId);
    }

    [Fact]
    public void Build_EqualSerialsAreAmbiguousButKeepSeparateConnections()
    {
        var result = MonitorHardwareIdentityReader.Build(
            [Target("DISPLAY1", @"DISPLAY\DELA001\UID1"), Target("DISPLAY2", @"DISPLAY\DELA001\UID2")],
            [Reading(@"DISPLAY\DELA001\UID1_0", "DEL", "AA01", "REAL-42"),
             Reading(@"DISPLAY\DELA001\UID2_0", "DEL", "AA01", "REAL-42")]);

        Assert.All(result.Values, metadata => Assert.True(metadata.HardwareIdentity.IsAmbiguous));
        Assert.NotNull(result["DISPLAY1"].HardwareIdentity.HardwareId);
        Assert.Equal(result["DISPLAY1"].HardwareIdentity.HardwareId, result["DISPLAY2"].HardwareIdentity.HardwareId);
        Assert.NotEqual(result["DISPLAY1"].HardwareIdentity.ConnectionId, result["DISPLAY2"].HardwareIdentity.ConnectionId);
    }

    [Fact]
    public void Build_DifferentSerialsOnSameModelRemainDistinct()
    {
        var result = MonitorHardwareIdentityReader.Build(
            [Target("DISPLAY1", @"DISPLAY\DELA001\UID1"), Target("DISPLAY2", @"DISPLAY\DELA001\UID2")],
            [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42"),
             Reading(@"DISPLAY\DELA001\UID2", "DEL", "AA01", "REAL-43")]);

        Assert.NotEqual(result["DISPLAY1"].HardwareIdentity.HardwareId, result["DISPLAY2"].HardwareIdentity.HardwareId);
        Assert.All(result.Values, metadata => Assert.False(metadata.HardwareIdentity.IsAmbiguous));
    }

    [Fact]
    public void Build_CloneSourceWithMultiplePhysicalTargetsCannotBind()
    {
        var result = MonitorHardwareIdentityReader.Build(
            [Target("DISPLAY1", @"DISPLAY\DELA001\UID1"), Target("DISPLAY1", @"DISPLAY\DELA001\UID2")],
            [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42")]);

        Assert.Null(result["DISPLAY1"].HardwareIdentity.HardwareId);
        Assert.Null(result["DISPLAY1"].HardwareIdentity.ConnectionId);
        Assert.True(result["DISPLAY1"].HardwareIdentity.IsAmbiguous);
    }

    [Fact]
    public void Build_SessionNameCannotBecomePhysicalIdentity()
    {
        var result = MonitorHardwareIdentityReader.Build([Target("DISPLAY1", @"\\.\DISPLAY1")], []);

        Assert.Null(result["DISPLAY1"].HardwareIdentity.HardwareId);
        Assert.Null(result["DISPLAY1"].HardwareIdentity.ConnectionId);
    }

    [Fact]
    public void Build_MissingFriendlyNameUsesPhysicalModelCode()
    {
        var target = Target("DISPLAY1", @"DISPLAY\BOE0B87\UID1") with { FriendlyName = string.Empty };
        var result = MonitorHardwareIdentityReader.Build([target], []);

        Assert.Equal("BOE0B87", result["DISPLAY1"].DisplayName);
    }

    [Fact]
    public void Build_FieldSeparatorsCannotCauseHardwareKeyCollisions()
    {
        var result = MonitorHardwareIdentityReader.Build(
            [Target("DISPLAY1", @"DISPLAY\DELA001\UID1"), Target("DISPLAY2", @"DISPLAY\DELA001\UID2")],
            [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA:01", "SERIAL-42"),
             Reading(@"DISPLAY\DELA001\UID2", "DEL", "AA", "01:SERIAL-42")]);

        Assert.NotNull(result["DISPLAY1"].HardwareIdentity.HardwareId);
        Assert.NotEqual(result["DISPLAY1"].HardwareIdentity.HardwareId, result["DISPLAY2"].HardwareIdentity.HardwareId);
    }

    [Fact]
    public void Read_CachesSuccessfulMetadataForUnchangedTopology()
    {
        var calls = 0;
        var reader = new MonitorHardwareIdentityReader(() =>
        {
            calls++;
            return [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42")];
        });
        var targets = new[] { Target("DISPLAY1", @"DISPLAY\DELA001\UID1") };

        for (var i = 0; i < 20; i++)
        {
            Assert.NotNull(reader.Read(targets)["DISPLAY1"].HardwareIdentity.HardwareId);
        }

        Assert.Equal(1, calls);
    }

    [Fact]
    public void Read_FailedQueryIsThrottledAndRetriesAfterInterval()
    {
        var clock = new ManualTimeProvider();
        var calls = 0;
        var reader = new MonitorHardwareIdentityReader(() =>
        {
            calls++;
            if (calls == 1) throw new InvalidOperationException("WMI unavailable");
            return [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42")];
        }, clock);
        var targets = new[] { Target("DISPLAY1", @"DISPLAY\DELA001\UID1") };

        Assert.Null(reader.Read(targets)["DISPLAY1"].HardwareIdentity.HardwareId);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        Assert.Null(reader.Read(targets)["DISPLAY1"].HardwareIdentity.HardwareId);
        Assert.Equal(1, calls);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.NotNull(reader.Read(targets)["DISPLAY1"].HardwareIdentity.HardwareId);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Read_ChangedTopologyRefreshesWmiAndNeverCopiesSerialToAnotherPath()
    {
        var clock = new ManualTimeProvider();
        var calls = 0;
        var reader = new MonitorHardwareIdentityReader(() =>
        {
            calls++;
            return [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42")];
        }, clock);

        reader.Read([Target("DISPLAY1", @"DISPLAY\DELA001\UID1")]);
        clock.Advance(TimeSpan.FromSeconds(3));
        var result = reader.Read([Target("DISPLAY1", @"DISPLAY\DELA001\UID2")]);

        Assert.Equal(2, calls);
        Assert.Null(result["DISPLAY1"].HardwareIdentity.HardwareId);
        Assert.Equal(@"DISPLAY\DELA001\UID2", result["DISPLAY1"].HardwareIdentity.ConnectionId);
    }

    [Fact]
    public void Read_CachedSerialCollisionRemainsAmbiguousAfterOneMonitorIsRemoved()
    {
        var clock = new ManualTimeProvider();
        var reader = new MonitorHardwareIdentityReader(() =>
            [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42"),
             Reading(@"DISPLAY\DELA001\UID2", "DEL", "AA01", "REAL-42")], clock);

        reader.Read([Target("DISPLAY1", @"DISPLAY\DELA001\UID1"), Target("DISPLAY2", @"DISPLAY\DELA001\UID2")]);
        clock.Advance(TimeSpan.FromSeconds(3));
        var remaining = reader.Read([Target("DISPLAY1", @"DISPLAY\DELA001\UID1")]);

        Assert.True(remaining["DISPLAY1"].HardwareIdentity.IsAmbiguous);
        Assert.Equal(@"DISPLAY\DELA001\UID1", remaining["DISPLAY1"].HardwareIdentity.ConnectionId);
    }

    [Fact]
    public void Build_OneConnectionAssignedToTwoSourcesCannotBindEitherSource()
    {
        var result = MonitorHardwareIdentityReader.Build(
            [Target("DISPLAY1", @"DISPLAY\DELA001\UID1"), Target("DISPLAY2", @"DISPLAY\DELA001\UID1")],
            [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42")]);

        Assert.All(result.Values, metadata =>
        {
            Assert.True(metadata.HardwareIdentity.IsAmbiguous);
            Assert.Null(metadata.HardwareIdentity.HardwareId);
            Assert.Null(metadata.HardwareIdentity.ConnectionId);
        });
    }

    [Fact]
    public void Read_RefreshFailureKeepsKnownIdentityAndThrottlesFurtherQueries()
    {
        var clock = new ManualTimeProvider();
        var calls = 0;
        var reader = new MonitorHardwareIdentityReader(() =>
        {
            calls++;
            if (calls > 1) throw new TimeoutException("WMI provider timed out");
            return [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42")];
        }, clock);
        var targets = new[] { Target("DISPLAY1", @"DISPLAY\DELA001\UID1") };
        var original = reader.Read(targets)["DISPLAY1"].HardwareIdentity;

        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(original, reader.Read(targets)["DISPLAY1"].HardwareIdentity);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        Assert.Equal(original, reader.Read(targets)["DISPLAY1"].HardwareIdentity);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Read_RapidTopologyChangesDeferQueriesWithoutReusingPreviousSerial()
    {
        var clock = new ManualTimeProvider();
        var calls = 0;
        var reader = new MonitorHardwareIdentityReader(() =>
        {
            calls++;
            return [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42")];
        }, clock);
        reader.Read([Target("DISPLAY1", @"DISPLAY\DELA001\UID1")]);

        clock.Advance(TimeSpan.FromMilliseconds(500));
        var changed = reader.Read([Target("DISPLAY2", @"DISPLAY\DELA001\UID1")]);
        Assert.Null(changed["DISPLAY2"].HardwareIdentity.HardwareId);
        Assert.Equal(1, calls);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.NotNull(reader.Read([Target("DISPLAY2", @"DISPLAY\DELA001\UID1")])["DISPLAY2"].HardwareIdentity.HardwareId);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Build_CloneWithUnreadableTargetCannotBindKnownTarget()
    {
        var unknown = Target("DISPLAY1", string.Empty) with { IsPhysical = false };
        var result = MonitorHardwareIdentityReader.Build(
            [Target("DISPLAY1", @"DISPLAY\DELA001\UID1"), unknown],
            [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42")]);

        Assert.True(result["DISPLAY1"].HardwareIdentity.IsAmbiguous);
        Assert.Null(result["DISPLAY1"].HardwareIdentity.HardwareId);
        Assert.Null(result["DISPLAY1"].HardwareIdentity.ConnectionId);
    }

    [Fact]
    public void Read_CloneCollisionRemainsAmbiguousWhenOnlySecondPanelRemains()
    {
        const string collision = "EDID1.REVM.QUEwMQ==.UkVBTC00Mg==";
        var clock = new ManualTimeProvider();
        var reader = new MonitorHardwareIdentityReader(() =>
            [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42"),
             Reading(@"DISPLAY\DELA001\UID2", "DEL", "AA01", "REAL-42")], clock);

        var clone = reader.Read([Target("DISPLAY1", @"DISPLAY\DELA001\UID1"), Target("DISPLAY1", @"DISPLAY\DELA001\UID2")]);
        Assert.Null(clone["DISPLAY1"].HardwareIdentity.HardwareId);
        Assert.Null(clone["DISPLAY1"].HardwareIdentity.ConnectionId);
        Assert.Equal([collision], clone["DISPLAY1"].HardwareIdentity.CollidingHardwareIds);
        clock.Advance(TimeSpan.FromSeconds(3));

        var secondPanel = reader.Read([Target("DISPLAY1", @"DISPLAY\DELA001\UID2")])["DISPLAY1"].HardwareIdentity;
        Assert.True(secondPanel.IsAmbiguous);
        Assert.Equal(collision, secondPanel.HardwareId);
        Assert.Equal(@"DISPLAY\DELA001\UID2", secondPanel.ConnectionId);
        Assert.Equal([collision], secondPanel.CollidingHardwareIds);
    }

    [Fact]
    public void Build_FourClonedPanelsKeepBothDuplicateHardwareKeysSortedAndDistinct()
    {
        var result = MonitorHardwareIdentityReader.Build(
            [Target("DISPLAY1", @"DISPLAY\DELA001\UID4"), Target("DISPLAY1", @"DISPLAY\DELA001\UID3"),
             Target("DISPLAY1", @"DISPLAY\DELA001\UID2"), Target("DISPLAY1", @"DISPLAY\DELA001\UID1")],
            [Reading(@"DISPLAY\DELA001\UID4", "DEL", "AA01", "REAL-43"),
             Reading(@"DISPLAY\DELA001\UID3", "DEL", "AA01", "REAL-43"),
             Reading(@"DISPLAY\DELA001\UID2", "DEL", "AA01", "REAL-42"),
             Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42")]);

        var clone = result["DISPLAY1"].HardwareIdentity;
        Assert.True(clone.IsAmbiguous);
        Assert.Null(clone.HardwareId);
        Assert.Null(clone.ConnectionId);
        Assert.Equal(["EDID1.REVM.QUEwMQ==.UkVBTC00Mg==", "EDID1.REVM.QUEwMQ==.UkVBTC00Mw=="], clone.CollidingHardwareIds);
    }

    [Fact]
    public void Read_KeepsEveryCloneCollisionInLaterUnrelatedTopology()
    {
        var clock = new ManualTimeProvider();
        var reader = new MonitorHardwareIdentityReader(() =>
            [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42"),
             Reading(@"DISPLAY\DELA001\UID2", "DEL", "AA01", "REAL-42"),
             Reading(@"DISPLAY\DELA001\UID3", "DEL", "AA01", "REAL-43"),
             Reading(@"DISPLAY\DELA001\UID4", "DEL", "AA01", "REAL-43"),
             Reading(@"DISPLAY\DELA001\UID5", "DEL", "AA01", "REAL-44")], clock);
        reader.Read([Target("DISPLAY1", @"DISPLAY\DELA001\UID1"), Target("DISPLAY1", @"DISPLAY\DELA001\UID2"),
            Target("DISPLAY1", @"DISPLAY\DELA001\UID3"), Target("DISPLAY1", @"DISPLAY\DELA001\UID4")]);
        clock.Advance(TimeSpan.FromSeconds(3));

        var unrelated = reader.Read([Target("DISPLAY2", @"DISPLAY\DELA001\UID5")])["DISPLAY2"].HardwareIdentity;

        Assert.False(unrelated.IsAmbiguous);
        Assert.Equal(["EDID1.REVM.QUEwMQ==.UkVBTC00Mg==", "EDID1.REVM.QUEwMQ==.UkVBTC00Mw=="], unrelated.CollidingHardwareIds);
    }

    [Fact]
    public void Invalidate_ImmediatelyRefreshesDifferentSerialOnSameSessionAndPath()
    {
        var calls = 0;
        var reader = new MonitorHardwareIdentityReader(() =>
            [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", ++calls == 1 ? "REAL-42" : "REAL-43")]);
        var targets = new[] { Target("DISPLAY1", @"DISPLAY\DELA001\UID1") };
        Assert.Equal("EDID1.REVM.QUEwMQ==.UkVBTC00Mg==", reader.Read(targets)["DISPLAY1"].HardwareIdentity.HardwareId);

        reader.Invalidate();

        Assert.Equal("EDID1.REVM.QUEwMQ==.UkVBTC00Mw==", reader.Read(targets)["DISPLAY1"].HardwareIdentity.HardwareId);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Invalidate_DuringQueryDiscardsOldResultBeforePublishingIt()
    {
        var calls = 0;
        MonitorHardwareIdentityReader? reader = null;
        reader = new MonitorHardwareIdentityReader(() =>
        {
            if (++calls == 1)
            {
                reader!.Invalidate();
                return [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-42")];
            }

            return [Reading(@"DISPLAY\DELA001\UID1", "DEL", "AA01", "REAL-43")];
        });
        var targets = new[] { Target("DISPLAY1", @"DISPLAY\DELA001\UID1") };

        var invalidated = reader.Read(targets)["DISPLAY1"].HardwareIdentity;
        Assert.Null(invalidated.HardwareId);
        Assert.Null(invalidated.ConnectionId);
        Assert.False(SoundView.Core.Routing.MonitorBindingResolver.CanBind(invalidated));
        Assert.Equal("EDID1.REVM.QUEwMQ==.UkVBTC00Mw==", reader.Read(targets)["DISPLAY1"].HardwareIdentity.HardwareId);
    }

    internal static ActiveDisplayTarget Target(string session, string path) =>
        new(session, path, "Dell Screen", 0, true, false);

    internal static WmiMonitorIdentityReading Reading(string path, string manufacturer, string product, string? serial) =>
        new(path, manufacturer, product, serial);

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }
}
