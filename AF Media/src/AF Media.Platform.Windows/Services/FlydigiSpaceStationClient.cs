using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;

namespace AFMedia.Services;

internal enum FlydigiCoolingPreset
{
    Quiet = 0,
    Performance = 1,
    Custom = 2
}

public readonly record struct FlydigiModeRead(bool Success, int? Mode, bool CustomAvailable, byte[]? SavedCustomConfig = null);

internal static class FlydigiCoolingProtocol
{
    private const int CategoryCooler = 2;
    private const int CoolerDataReportCommand = 28692;
    private const int GetConnectedDevicesCommand = 4097;
    private const int GetConfigCommand = 4112;
    private const int SetFanCoolingModeCommand = 28693;

    internal static byte[] CreateInitCommand()
    {
        var init = new ProtoWriter();
        init.String(1, "4.2.3.1");
        init.String(2, "zh-CN");
        var command = new ProtoWriter();
        command.Varint(1, 1);
        command.Message(55, init.ToArray());
        return command.ToArray();
    }

    internal static byte[] CreateConnectedDevicesCommand()
    {
        var command = new ProtoWriter();
        command.Varint(1, GetConnectedDevicesCommand);
        command.Message(3, []);
        return command.ToArray();
    }

    internal static byte[] CreateGetConfigCommand(string uid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uid);
        var parameters = new ProtoWriter();
        parameters.String(1, "bs2pro");
        parameters.String(2, uid);
        var command = new ProtoWriter();
        command.Varint(1, GetConfigCommand);
        command.Varint(2, CategoryCooler);
        command.Message(5, parameters.ToArray());
        return command.ToArray();
    }

    internal static byte[] CreateSetModeCommand(string uid, int mode, byte[] configResponse, byte[]? cachedCustomConfig = null)
    {
        if (mode is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(mode));
        var customConfig = ReadSavedCustomConfig(configResponse) ?? cachedCustomConfig;
        if (mode == (int)FlydigiCoolingPreset.Custom)
        {
            if (customConfig is null || !HasUsableCustomCurve(customConfig))
                throw new InvalidDataException("飞智空间站没有已保存的有效自定义曲线。");
        }

        var parameters = new ProtoWriter();
        parameters.String(1, uid);
        parameters.Varint(2, 1); // Official intelligent cooling mode.
        parameters.Varint(3, (ulong)mode);
        if (mode == (int)FlydigiCoolingPreset.Custom)
        {
            var customMessage = new ProtoWriter();
            customMessage.Varint(1, (ulong)mode);
            foreach (var field in ReadFields(customConfig!).Where(field => field.Number != 1))
                customMessage.RawField(field);
            parameters.Message(4, customMessage.ToArray());
        }

        var command = new ProtoWriter();
        command.Varint(1, SetFanCoolingModeCommand);
        command.Varint(2, CategoryCooler);
        command.Message(83, parameters.ToArray());
        return command.ToArray();
    }

    internal static byte[] CreateSetFixedModeCommand(string uid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uid);
        var parameters = new ProtoWriter();
        parameters.String(1, uid);
        parameters.Varint(2, 0); // Official fixed speed mode.
        var command = new ProtoWriter();
        command.Varint(1, SetFanCoolingModeCommand);
        command.Varint(2, CategoryCooler);
        command.Message(83, parameters.ToArray());
        return command.ToArray();
    }

    internal static bool IsSuccessfulResult(byte[] response) =>
        ReadFields(response).FirstOrDefault(field => field.Number == 2)?.Integer == 1;

    internal static ulong? ReadCommandId(byte[] response) =>
        ReadFields(response).FirstOrDefault(field => field.Number == 1)?.Integer;

    internal static bool IsResponseForCommand(byte[] response, int commandId) =>
        ReadCommandId(response) == (ulong)commandId;

    internal static bool IsUnsolicitedReport(byte[] response) =>
        ReadCommandId(response) == CoolerDataReportCommand;

    internal static string ResolveConnectedBs2ProUid(byte[] response)
    {
        if (!IsSuccessfulResult(response))
            throw new InvalidDataException("飞智服务未能返回已连接设备列表。");
        var devices = ReadFields(response).FirstOrDefault(field => field.Number == 5)?.Bytes;
        if (devices is null)
            throw new InvalidDataException("飞智服务的设备列表为空。");

        var matches = new List<string>();
        foreach (var device in ReadFields(devices).Where(field => field.Number == 1))
        {
            var fields = ReadFields(device.Bytes);
            var category = fields.FirstOrDefault(field => field.Number == 2)?.Integer;
            var deviceCode = ReadString(fields, 4);
            var uid = ReadString(fields, 7);
            var connected = fields.FirstOrDefault(field => field.Number == 8)?.Integer == 1;
            if (category == CategoryCooler && connected &&
                string.Equals(deviceCode, "bs2pro", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(uid))
                matches.Add(uid);
        }

        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new InvalidDataException("飞智服务中没有唯一的已连接 BS2 Pro。"),
            _ => throw new InvalidDataException("检测到多台 BS2 Pro，无法安全匹配当前卡片。")
        };
    }

    internal static FlydigiModeRead ReadMode(byte[] response)
    {
        if (!IsSuccessfulResult(response)) return new(false, null, false);
        var config = ReadCoolerConfig(response);
        if (config is null) return new(true, null, false);
        var fields = ReadFields(config);
        var system = fields.FirstOrDefault(field => field.Number == 5)?.Bytes;
        if (system is null) return new(true, null, false);
        var cooling = ReadFields(system).FirstOrDefault(field => field.Number == 5)?.Bytes;
        if (cooling is null) return new(true, null, false);
        // Protobuf omits enum value zero (Quiet), so a present intelligent-cooling
        // config with no field 1 represents the official Quiet preset.
        var mode = ReadFields(cooling).FirstOrDefault(field => field.Number == 1)?.Integer ?? 0;
        var customAvailable = HasUsableCustomCurve(cooling);
        return mode <= 2
            ? new(true, (int)mode, customAvailable, customAvailable ? ReadSavedCustomConfig(response) : null)
            : new(false, null, false);
    }

    internal static byte[]? ReadSavedCustomConfig(byte[] response)
    {
        if (!IsSuccessfulResult(response)) return null;
        var config = ReadCoolerConfig(response);
        if (config is null) return null;
        var system = ReadFields(config).FirstOrDefault(field => field.Number == 5)?.Bytes;
        if (system is null) return null;
        var cooling = ReadFields(system).FirstOrDefault(field => field.Number == 5)?.Bytes;
        return cooling is not null && HasUsableCustomCurve(cooling) ? cooling : null;
    }

    private static byte[]? ReadCoolerConfig(byte[] response)
    {
        var result = ReadFields(response).FirstOrDefault(field => field.Number == 9)?.Bytes;
        if (result is null) return null;
        return ReadFields(result).FirstOrDefault(field => field.Number == 15)?.Bytes;
    }

    private static bool HasUsableCustomCurve(byte[] config)
    {
        var fields = ReadFields(config);
        var curve = fields.FirstOrDefault(field => field.Number == 2)?.Bytes;
        return curve is not null && ReadFields(curve).Count(field => field.Number == 1) >= 2;
    }

    private static byte[] SetPreset(byte[] config, int mode)
    {
        var writer = new ProtoWriter();
        writer.Varint(1, (ulong)mode);
        foreach (var field in ReadFields(config).Where(field => field.Number != 1))
            writer.RawField(field);
        return writer.ToArray();
    }

    private static string ReadString(IReadOnlyList<ProtoField> fields, int number)
    {
        var bytes = fields.FirstOrDefault(field => field.Number == number)?.Bytes;
        return bytes is null ? string.Empty : Encoding.UTF8.GetString(bytes);
    }

    private static List<ProtoField> ReadFields(byte[] bytes)
    {
        var fields = new List<ProtoField>();
        var offset = 0;
        while (offset < bytes.Length)
        {
            var tag = ReadVarint(bytes, ref offset);
            var number = checked((int)(tag >> 3));
            var wire = (int)(tag & 7);
            if (number == 0) throw new InvalidDataException("无效的 Protobuf 字段编号。");
            switch (wire)
            {
                case 0:
                    var integer = ReadVarint(bytes, ref offset);
                    fields.Add(new(number, wire, integer, []));
                    break;
                case 1:
                    EnsureAvailable(bytes, offset, 8);
                    fields.Add(new(number, wire, 0, bytes.AsSpan(offset, 8).ToArray()));
                    offset += 8;
                    break;
                case 2:
                    var length = checked((int)ReadVarint(bytes, ref offset));
                    EnsureAvailable(bytes, offset, length);
                    fields.Add(new(number, wire, 0, bytes.AsSpan(offset, length).ToArray()));
                    offset += length;
                    break;
                case 5:
                    EnsureAvailable(bytes, offset, 4);
                    fields.Add(new(number, wire, 0, bytes.AsSpan(offset, 4).ToArray()));
                    offset += 4;
                    break;
                default:
                    throw new InvalidDataException($"不支持的 Protobuf wire type：{wire}。");
            }
        }
        return fields;
    }

    private static ulong ReadVarint(byte[] bytes, ref int offset)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            EnsureAvailable(bytes, offset, 1);
            var current = bytes[offset++];
            value |= (ulong)(current & 0x7f) << shift;
            if ((current & 0x80) == 0) return value;
        }
        throw new InvalidDataException("Protobuf varint 超出长度限制。");
    }

    private static void EnsureAvailable(byte[] bytes, int offset, int count)
    {
        if (count < 0 || offset < 0 || offset > bytes.Length - count)
            throw new InvalidDataException("飞智服务返回了不完整的 Protobuf 消息。");
    }

    private sealed record ProtoField(int Number, int Wire, ulong Integer, byte[] Bytes);

    private sealed class ProtoWriter
    {
        private readonly List<byte> _bytes = [];

        internal void Varint(int number, ulong value)
        {
            WriteVarint((ulong)number << 3);
            WriteVarint(value);
        }

        internal void String(int number, string value) => Message(number, Encoding.UTF8.GetBytes(value));

        internal void Message(int number, byte[] value)
        {
            WriteVarint(((ulong)number << 3) | 2);
            WriteVarint((ulong)value.Length);
            _bytes.AddRange(value);
        }

        internal void RawField(ProtoField field)
        {
            switch (field.Wire)
            {
                case 0: Varint(field.Number, field.Integer); break;
                case 1:
                    WriteVarint(((ulong)field.Number << 3) | 1);
                    _bytes.AddRange(field.Bytes);
                    break;
                case 2: Message(field.Number, field.Bytes); break;
                case 5:
                    WriteVarint(((ulong)field.Number << 3) | 5);
                    _bytes.AddRange(field.Bytes);
                    break;
                default: throw new InvalidDataException("无法重新编码 Protobuf 字段。");
            }
        }

        internal byte[] ToArray() => _bytes.ToArray();

        private void WriteVarint(ulong value)
        {
            while (value >= 0x80)
            {
                _bytes.Add((byte)(value | 0x80));
                value >>= 7;
            }
            _bytes.Add((byte)value);
        }
    }
}

internal sealed class FlydigiSpaceStationClient
{
    private const string PipeName = "fcs.sock";
    private const int GetConnectedDevicesCommand = 4097;
    private const int GetConfigCommand = 4112;
    private const int SetFanCoolingModeCommand = 28693;
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(6);

    internal async Task<FlydigiModeRead> ReadSmartModeAsync()
    {
        await using var pipe = await ConnectAsync().ConfigureAwait(false);
        await InitializeAsync(pipe).ConfigureAwait(false);
        var devices = await SendAsync(pipe, FlydigiCoolingProtocol.CreateConnectedDevicesCommand(), GetConnectedDevicesCommand).ConfigureAwait(false);
        var uid = FlydigiCoolingProtocol.ResolveConnectedBs2ProUid(devices);
        var config = await SendAsync(pipe, FlydigiCoolingProtocol.CreateGetConfigCommand(uid), GetConfigCommand).ConfigureAwait(false);
        return FlydigiCoolingProtocol.ReadMode(config);
    }

    internal async Task<FlydigiModeRead> SetFixedModeAsync(byte[]? cachedCustomConfig)
    {
        await using var pipe = await ConnectAsync().ConfigureAwait(false);
        await InitializeAsync(pipe).ConfigureAwait(false);
        var devices = await SendAsync(pipe, FlydigiCoolingProtocol.CreateConnectedDevicesCommand(), GetConnectedDevicesCommand).ConfigureAwait(false);
        var uid = FlydigiCoolingProtocol.ResolveConnectedBs2ProUid(devices);
        var currentConfig = await SendAsync(pipe, FlydigiCoolingProtocol.CreateGetConfigCommand(uid), GetConfigCommand).ConfigureAwait(false);
        var currentMode = FlydigiCoolingProtocol.ReadMode(currentConfig);
        if (!currentMode.Success) return currentMode;
        var savedCustomConfig = currentMode.CustomAvailable ? currentMode.SavedCustomConfig : cachedCustomConfig;
        var setResult = await SendAsync(pipe, FlydigiCoolingProtocol.CreateSetFixedModeCommand(uid), SetFanCoolingModeCommand).ConfigureAwait(false);
        if (!FlydigiCoolingProtocol.IsSuccessfulResult(setResult)) return new(false, null, false);
        var confirmed = await SendAsync(pipe, FlydigiCoolingProtocol.CreateGetConfigCommand(uid), GetConfigCommand).ConfigureAwait(false);
        var reading = FlydigiCoolingProtocol.ReadMode(confirmed);
        if (!reading.Success || reading.Mode is not null) return new(false, null, false);
        var retainedCustom = FlydigiCoolingProtocol.ReadSavedCustomConfig(confirmed) ?? savedCustomConfig;
        return reading with { SavedCustomConfig = retainedCustom, CustomAvailable = retainedCustom is not null };
    }

    internal async Task<FlydigiModeRead> SelectSmartModeAsync(int mode, byte[]? cachedCustomConfig)
    {
        await using var pipe = await ConnectAsync().ConfigureAwait(false);
        await InitializeAsync(pipe).ConfigureAwait(false);
        var devices = await SendAsync(pipe, FlydigiCoolingProtocol.CreateConnectedDevicesCommand(), GetConnectedDevicesCommand).ConfigureAwait(false);
        var uid = FlydigiCoolingProtocol.ResolveConnectedBs2ProUid(devices);
        var currentConfig = await SendAsync(pipe, FlydigiCoolingProtocol.CreateGetConfigCommand(uid), GetConfigCommand).ConfigureAwait(false);
        var before = FlydigiCoolingProtocol.ReadMode(currentConfig);
        if (!before.Success) return before;
        var savedCustomConfig = before.CustomAvailable ? before.SavedCustomConfig : cachedCustomConfig;
        var modeCommand = FlydigiCoolingProtocol.CreateSetModeCommand(uid, mode, currentConfig, cachedCustomConfig);
        var setResult = await SendAsync(pipe, modeCommand, SetFanCoolingModeCommand).ConfigureAwait(false);
        if (!FlydigiCoolingProtocol.IsSuccessfulResult(setResult)) return new(false, null, false);
        var confirmed = await SendAsync(pipe, FlydigiCoolingProtocol.CreateGetConfigCommand(uid), GetConfigCommand).ConfigureAwait(false);
        var reading = FlydigiCoolingProtocol.ReadMode(confirmed);
        if (!reading.Success || reading.Mode != mode) return new(false, null, false);
        var retainedCustom = FlydigiCoolingProtocol.ReadSavedCustomConfig(confirmed) ?? savedCustomConfig;
        return reading with { SavedCustomConfig = retainedCustom, CustomAvailable = retainedCustom is not null };
    }

    private static async Task<NamedPipeClientStream> ConnectAsync()
    {
        var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            using var timeout = new CancellationTokenSource(OperationTimeout);
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    private static async Task InitializeAsync(Stream pipe)
    {
        var result = await SendAsync(pipe, FlydigiCoolingProtocol.CreateInitCommand(), 1).ConfigureAwait(false);
        if (!FlydigiCoolingProtocol.IsSuccessfulResult(result))
            throw new IOException("飞智服务初始化失败。");
    }

    private static async Task<byte[]> SendAsync(Stream pipe, byte[] message, int expectedCommandId)
    {
        using var timeout = new CancellationTokenSource(OperationTimeout);
        var header = "FDG_PROTOCOL\n"u8;
        var frame = new byte[header.Length + sizeof(int) + message.Length];
        header.CopyTo(frame);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(header.Length, sizeof(int)), message.Length);
        message.CopyTo(frame, header.Length + sizeof(int));
        await pipe.WriteAsync(frame, timeout.Token).ConfigureAwait(false);

        for (var skipped = 0; skipped < 64; skipped++)
        {
            var responseHeader = new List<byte>(32);
            while (true)
            {
                var next = await ReadExactlyAsync(pipe, 1, timeout.Token).ConfigureAwait(false);
                if (next[0] == (byte)'\n') break;
                if (responseHeader.Count >= 255) throw new InvalidDataException("飞智服务协议头过长。");
                responseHeader.Add(next[0]);
            }
            if (!responseHeader.SequenceEqual("FDG_PROTOCOL"u8.ToArray()))
                throw new InvalidDataException("飞智服务返回了非标准消息帧。");

            var lengthBytes = await ReadExactlyAsync(pipe, sizeof(int), timeout.Token).ConfigureAwait(false);
            var length = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
            if (length is <= 0 or > 1_048_576) throw new InvalidDataException($"飞智服务返回了无效消息长度：{length}。");
            var response = await ReadExactlyAsync(pipe, length, timeout.Token).ConfigureAwait(false);
            if (FlydigiCoolingProtocol.IsResponseForCommand(response, expectedCommandId)) return response;
            if (!FlydigiCoolingProtocol.IsUnsolicitedReport(response))
                throw new InvalidDataException($"飞智服务回包命令不匹配：期望 {expectedCommandId}，收到 {FlydigiCoolingProtocol.ReadCommandId(response)?.ToString() ?? "无命令号"}。");
        }
        throw new InvalidDataException("飞智服务持续推送非请求消息，未收到对应命令回包。");
    }

    private static async Task<byte[]> ReadExactlyAsync(Stream stream, int length, CancellationToken cancellationToken)
    {
        var bytes = new byte[length];
        var read = 0;
        while (read < length)
        {
            var count = await stream.ReadAsync(bytes.AsMemory(read, length - read), cancellationToken).ConfigureAwait(false);
            if (count == 0) throw new EndOfStreamException("飞智服务提前关闭了管道连接。");
            read += count;
        }
        return bytes;
    }
}
