using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace SoundView.Platform.Windows;

internal static class EmbeddedPanelBrightness
{
    private static readonly Guid Brightness = new("d43412ac-67f9-4fbb-a081-1752a2c33e84");
    private static readonly Guid Methods = new("479b20b4-5559-46fe-be97-7d222154421f");
    private const uint Query = 1;
    private const uint Execute = 0x0010;
    private const uint SetBrightness = 1;

    internal static bool TryRead(PhysicalDisplayTarget target, out byte percent)
    {
        percent = 0;
        var identity = MonitorDeviceIdentity.NormalizeDeviceInstancePath(target.WmiInstancePath);
        if (!target.IsInternal || !MonitorDeviceIdentity.IsPhysicalDisplay(identity))
        {
            return false;
        }

        try
        {
            if (WmiOpenBlock(in Brightness, Query, out var handle) != 0)
            {
                return false;
            }

            try
            {
                var instance = identity + "_0";
                var buffer = new byte[4096];
                var length = (uint)buffer.Length;
                return WmiQuerySingleInstanceW(handle, instance, ref length, buffer) == 0
                    && length <= buffer.Length && TryParse(buffer.AsSpan(0, (int)length), instance, out percent);
            }
            finally
            {
                WmiCloseBlock(handle);
            }
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    internal static bool TryParse(ReadOnlySpan<byte> block, string instance, out byte percent)
    {
        percent = 0;
        const int headerSize = 64;
        if (block.Length < headerSize || new Guid(block.Slice(24, 16)) != Brightness)
        {
            return false;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(block);
        var nameOffset = BinaryPrimitives.ReadInt32LittleEndian(block[48..]);
        var offset = BinaryPrimitives.ReadInt32LittleEndian(block[56..]);
        var size = BinaryPrimitives.ReadInt32LittleEndian(block[60..]);
        if (length < headerSize || length > block.Length || nameOffset < headerSize || nameOffset > length - 2
            || offset < headerSize || offset > length - 8 || size < 8 || size > length - offset)
        {
            return false;
        }

        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(block[nameOffset..]);
        if (nameLength != instance.Length * 2 || nameLength > offset - nameOffset - 2
            || !string.Equals(Encoding.Unicode.GetString(block.Slice(nameOffset + 2, nameLength)), instance, StringComparison.OrdinalIgnoreCase)
            || block[offset] > 100)
        {
            return false;
        }

        percent = block[offset];
        return true;
    }

    internal static bool TrySet(PhysicalDisplayTarget target, double percent, CancellationToken cancellationToken)
    {
        if (!TryRead(target, out _))
        {
            return false;
        }

        var instance = MonitorDeviceIdentity.NormalizeDeviceInstancePath(target.WmiInstancePath) + "_0";
        try
        {
            if (WmiOpenBlock(in Methods, Execute, out var handle) != 0)
            {
                return false;
            }

            try
            {
                var input = new byte[5];
                input[4] = (byte)Math.Round(Math.Clamp(percent, 0, 100), MidpointRounding.AwayFromZero);
                var output = new byte[64];
                var outputSize = (uint)output.Length;
                cancellationToken.ThrowIfCancellationRequested();
                return WmiExecuteMethodW(handle, instance, SetBrightness, (uint)input.Length, input, ref outputSize, output) == 0;
            }
            finally
            {
                WmiCloseBlock(handle);
            }
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint WmiOpenBlock(in Guid guid, uint access, out IntPtr handle);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint WmiCloseBlock(IntPtr handle);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint WmiQuerySingleInstanceW(IntPtr handle, string instance, ref uint size, [Out] byte[] data);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint WmiExecuteMethodW(IntPtr handle, string instance, uint methodId, uint inputSize, byte[] input, ref uint outputSize, [Out] byte[] output);
}
