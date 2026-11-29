using System.Runtime.InteropServices;
using AFMedia.Interop;

namespace AFMedia.Services;

internal static class EtwTraceSessionService
{
    private const string LegacyPresentMonSessionPrefix = "AFMediaFps_";
    private const uint EventTraceControlStop = 1;
    private const int InitialSessionCapacity = 64;
    private const int MaximumSessionCapacity = 1024;
    private const int NameCapacity = 1024;

    internal static int StopLegacyPresentMonSessions()
    {
        var stopped = 0;
        foreach (var sessionName in QuerySessionNames().Where(IsLegacyPresentMonSessionName))
        {
            if (StopSession(sessionName))
            {
                stopped++;
            }
        }

        if (stopped > 0)
        {
            DiagnosticsLogService.Write(
                "presentmon-session-cleanup",
                details: $"Stopped {stopped} legacy FPS trace session(s).");
        }

        return stopped;
    }

    internal static bool IsLegacyPresentMonSessionName(string? sessionName)
    {
        if (string.IsNullOrEmpty(sessionName) ||
            !sessionName.StartsWith(LegacyPresentMonSessionPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var processId = sessionName.AsSpan(LegacyPresentMonSessionPrefix.Length);
        return !processId.IsEmpty && processId.IndexOfAnyExceptInRange('0', '9') < 0;
    }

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

    private static IReadOnlyList<string> QuerySessionNames()
    {
        var capacity = InitialSessionCapacity;
        while (capacity <= MaximumSessionCapacity)
        {
            var buffers = AllocatePropertiesBuffers(capacity);
            try
            {
                var result = NativeMethods.QueryAllTraces(
                    buffers,
                    checked((uint)buffers.Length),
                    out var loggerCount);
                if (result == NativeMethods.ErrorMoreData && loggerCount > buffers.Length)
                {
                    if (loggerCount > MaximumSessionCapacity)
                    {
                        DiagnosticsLogService.Write(
                            "presentmon-session-query",
                            details: $"The ETW session count exceeded {MaximumSessionCapacity}.");
                        return [];
                    }

                    capacity = checked((int)Math.Min(loggerCount, MaximumSessionCapacity));
                    continue;
                }

                if (result != NativeMethods.ErrorSuccess)
                {
                    DiagnosticsLogService.Write(
                        "presentmon-session-query",
                        details: $"Error={result}");
                    return [];
                }

                var returnedCount = checked((int)Math.Min(loggerCount, buffers.Length));
                var names = new List<string>(returnedCount);
                for (var index = 0; index < returnedCount; index++)
                {
                    var properties = Marshal.PtrToStructure<NativeMethods.EventTraceProperties>(buffers[index]);
                    if (properties.LoggerNameOffset == 0)
                    {
                        continue;
                    }

                    var name = Marshal.PtrToStringUni(
                        nint.Add(buffers[index], checked((int)properties.LoggerNameOffset)));
                    if (!string.IsNullOrEmpty(name))
                    {
                        names.Add(name);
                    }
                }

                return names;
            }
            finally
            {
                foreach (var buffer in buffers)
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }

        DiagnosticsLogService.Write(
            "presentmon-session-query",
            details: $"The ETW session count exceeded {MaximumSessionCapacity}.");
        return [];
    }

    private static nint[] AllocatePropertiesBuffers(int count)
    {
        var buffers = new nint[count];
        try
        {
            for (var index = 0; index < count; index++)
            {
                buffers[index] = AllocatePropertiesBuffer();
            }

            return buffers;
        }
        catch
        {
            foreach (var buffer in buffers)
            {
                if (buffer != nint.Zero)
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            throw;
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
