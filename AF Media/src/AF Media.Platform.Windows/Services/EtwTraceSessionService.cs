using System.Runtime.InteropServices;
using AFMedia.Interop;

namespace AFMedia.Services;

internal static class EtwTraceSessionService
{
    private const uint EventTraceControlStop = 1;
    private const int NameCapacity = 1024;

    internal static bool StopSession(string sessionName)
    {
        var buffer = AllocatePropertiesBuffer();
        try
        {
            var result = NativeMethods.ControlTrace(0, sessionName, buffer, EventTraceControlStop);
            if (result is NativeMethods.ErrorSuccess or NativeMethods.ErrorWmiInstanceNotFound)
            {
                return true;
            }

            DiagnosticsLogService.Write(
                "presentmon-session-stop",
                details: $"Session={sessionName};Error={result}");
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static nint AllocatePropertiesBuffer()
    {
        var propertiesSize = Marshal.SizeOf<NativeMethods.EventTraceProperties>();
        var nameBufferSize = checked(NameCapacity * sizeof(char));
        var totalSize = checked(propertiesSize + (nameBufferSize * 2));
        var buffer = Marshal.AllocHGlobal(totalSize);
        Marshal.Copy(new byte[totalSize], 0, buffer, totalSize);

        var properties = new NativeMethods.EventTraceProperties
        {
            Wnode = new NativeMethods.WnodeHeader
            {
                BufferSize = checked((uint)totalSize)
            },
            LoggerNameOffset = checked((uint)propertiesSize),
            LogFileNameOffset = checked((uint)(propertiesSize + nameBufferSize))
        };
        Marshal.StructureToPtr(properties, buffer, fDeleteOld: false);
        return buffer;
    }
}
