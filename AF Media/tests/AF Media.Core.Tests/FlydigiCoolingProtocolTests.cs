using System.IO;
using System.Buffers.Binary;
using AFMedia.Services;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class FlydigiCoolingProtocolTests
{
    private const string Uid = "synthetic-bs2pro-test-uid";

    [TestMethod]
    public void ConnectedDeviceResolutionRequiresOneLiveBs2ProAndUsesOfficialUid()
    {
        var device = new ProtoWriter();
        device.Varint(2, 2);
        device.String(4, "bs2pro");
        device.String(7, Uid);
        device.Varint(8, 1);
        var devices = new ProtoWriter();
        devices.Message(1, device.ToArray());
        var result = new ProtoWriter();
        result.Varint(1, 4097);
        result.Varint(2, 1);
        result.Message(5, devices.ToArray());

        Assert.AreEqual(Uid, FlydigiCoolingProtocol.ResolveConnectedBs2ProUid(result.ToArray()));
        Assert.Throws<InvalidDataException>(() => FlydigiCoolingProtocol.ResolveConnectedBs2ProUid(new ProtoWriter().ToArray()));
    }

    [TestMethod]
    public void ModeReadAndCustomSelectionPreserveTheSavedCurveAndHysteresis()
    {
        var originalConfig = CreateConfigResponse(mode: 0);
        var reading = FlydigiCoolingProtocol.ReadMode(originalConfig);
        Assert.IsTrue(reading.Success);
        Assert.AreEqual(0, reading.Mode);
        Assert.IsTrue(reading.CustomAvailable);

        var command = FlydigiCoolingProtocol.CreateSetModeCommand(Uid, 2, originalConfig);
        var commandFields = ReadFields(command);
        Assert.AreEqual(28693UL, Integer(commandFields, 1));
        Assert.AreEqual(2UL, Integer(commandFields, 2));
        var parameters = ReadFields(Bytes(commandFields, 83));
        Assert.AreEqual(Uid, System.Text.Encoding.UTF8.GetString(Bytes(parameters, 1)));
        Assert.AreEqual(1UL, Integer(parameters, 2));
        Assert.AreEqual(2UL, Integer(parameters, 3));

        var forwardedIntelligentConfig = Bytes(parameters, 4);
        Assert.AreEqual(2UL, Integer(ReadFields(forwardedIntelligentConfig), 1));
        var expectedCustom = FlydigiCoolingProtocol.ReadSavedCustomConfig(originalConfig)!;
        var expected = ReadFields(expectedCustom).Where(field => field.Number != 1).ToArray();
        var forwarded = ReadFields(forwardedIntelligentConfig).Where(field => field.Number != 1).ToArray();
        Assert.HasCount(expected.Length, forwarded);
        CollectionAssert.AreEqual(expected.Select(f => f.Number).ToArray(), forwarded.Select(f => f.Number).ToArray());
        CollectionAssert.AreEqual(expected.Select(f => f.Wire).ToArray(), forwarded.Select(f => f.Wire).ToArray());
        CollectionAssert.AreEqual(expected.Select(f => Convert.ToHexString(f.Bytes)).ToArray(),
            forwarded.Select(f => Convert.ToHexString(f.Bytes)).ToArray());
    }

    [TestMethod]
    public void OmittedDefaultPresetValueReadsAsOfficialQuietMode()
    {
        var response = CreateConfigResponse(mode: 0);
        var read = FlydigiCoolingProtocol.ReadMode(response);

        Assert.IsTrue(read.Success);
        Assert.AreEqual(0, read.Mode);
        Assert.IsTrue(read.CustomAvailable);
    }

    [TestMethod]
    public void EmptyConfigAndFixedModeAreNotMistakenForQuietPreset()
    {
        var fixedResponse = new ProtoWriter();
        fixedResponse.Varint(2, 1);
        fixedResponse.Message(9, new ProtoWriter().ToArray());

        var read = FlydigiCoolingProtocol.ReadMode(fixedResponse.ToArray());

        Assert.IsTrue(read.Success);
        Assert.IsNull(read.Mode);
        Assert.IsFalse(read.CustomAvailable);
    }

    [TestMethod]
    public void PipeResponseMatchingSkipsOnlyAsynchronousCoolerTelemetry()
    {
        var telemetry = new ProtoWriter();
        telemetry.Varint(1, 28692);
        Assert.IsTrue(FlydigiCoolingProtocol.IsUnsolicitedReport(telemetry.ToArray()));
        Assert.IsFalse(FlydigiCoolingProtocol.IsResponseForCommand(telemetry.ToArray(), 4112));

        var config = new ProtoWriter();
        config.Varint(1, 4112);
        Assert.IsTrue(FlydigiCoolingProtocol.IsResponseForCommand(config.ToArray(), 4112));
        Assert.IsFalse(FlydigiCoolingProtocol.IsUnsolicitedReport(config.ToArray()));
    }

    [TestMethod]
    public void CustomPresetCannotBeSentWhenNoSavedCurveExists()
    {
        var response = new ProtoWriter();
        response.Varint(2, 1);
        response.Message(9, new ProtoWriter().ToArray());
        Assert.Throws<InvalidDataException>(() => FlydigiCoolingProtocol.CreateSetModeCommand(Uid, 2, response.ToArray()));
    }

    private static byte[] CreateConfigResponse(int mode)
    {
        var point1 = new ProtoWriter();
        point1.Fixed32(1, 50f);
        point1.Fixed32(2, 1700f);
        var point2 = new ProtoWriter();
        point2.Fixed32(1, 85f);
        point2.Fixed32(2, 4000f);
        var curve = new ProtoWriter();
        curve.Message(1, point1.ToArray());
        curve.Message(1, point2.ToArray());
        curve.String(2, "saved-by-flydigi");
        var smart = new ProtoWriter();
        if (mode != 0) smart.Varint(1, (ulong)mode);
        smart.Message(2, curve.ToArray());
        smart.Varint(3, 1);
        smart.Fixed32(4, 2f);
        var system = new ProtoWriter();
        system.Message(5, smart.ToArray());
        var cooler = new ProtoWriter();
        cooler.Message(5, system.ToArray());
        var getConfig = new ProtoWriter();
        getConfig.Message(15, cooler.ToArray());
        var result = new ProtoWriter();
        result.Varint(1, 4112);
        result.Varint(2, 1);
        result.Varint(4, 2);
        result.Message(9, getConfig.ToArray());
        return result.ToArray();
    }

    private static ulong Integer(IReadOnlyList<ProtoField> fields, int number) =>
        fields.First(field => field.Number == number).Integer;

    private static byte[] Bytes(IReadOnlyList<ProtoField> fields, int number) =>
        fields.First(field => field.Number == number).Bytes;

    private static List<ProtoField> ReadFields(byte[] bytes)
    {
        var fields = new List<ProtoField>();
        var offset = 0;
        while (offset < bytes.Length)
        {
            var tag = ReadVarint(bytes, ref offset);
            var number = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            switch (wire)
            {
                case 0:
                    fields.Add(new(number, wire, ReadVarint(bytes, ref offset), []));
                    break;
                case 1:
                    fields.Add(new(number, wire, 0, bytes.AsSpan(offset, 8).ToArray()));
                    offset += 8;
                    break;
                case 2:
                    var length = (int)ReadVarint(bytes, ref offset);
                    fields.Add(new(number, wire, 0, bytes.AsSpan(offset, length).ToArray()));
                    offset += length;
                    break;
                case 5:
                    fields.Add(new(number, wire, 0, bytes.AsSpan(offset, 4).ToArray()));
                    offset += 4;
                    break;
                default: throw new InvalidDataException($"Unexpected wire type {wire}");
            }
        }
        return fields;
    }

    private static ulong ReadVarint(byte[] bytes, ref int offset)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            var current = bytes[offset++];
            value |= (ulong)(current & 0x7f) << shift;
            if ((current & 0x80) == 0) return value;
        }
        throw new InvalidDataException("Malformed varint");
    }

    private sealed record ProtoField(int Number, int Wire, ulong Integer, byte[] Bytes);

    private sealed class ProtoWriter
    {
        private readonly List<byte> _bytes = [];
        internal void Varint(int number, ulong value) { WriteVarint((ulong)number << 3); WriteVarint(value); }
        internal void Fixed32(int number, float value)
        {
            WriteVarint(((ulong)number << 3) | 5);
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, BitConverter.SingleToInt32Bits(value));
            _bytes.AddRange(bytes.ToArray());
        }
        internal void String(int number, string value) => Message(number, System.Text.Encoding.UTF8.GetBytes(value));
        internal void Message(int number, byte[] value)
        {
            WriteVarint(((ulong)number << 3) | 2);
            WriteVarint((ulong)value.Length);
            _bytes.AddRange(value);
        }
        internal byte[] ToArray() => _bytes.ToArray();
        private void WriteVarint(ulong value)
        {
            while (value >= 0x80) { _bytes.Add((byte)(value | 0x80)); value >>= 7; }
            _bytes.Add((byte)value);
        }
    }
}
