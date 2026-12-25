using System.Runtime.InteropServices;

namespace SoundView.Platform.Windows;

internal sealed record ActiveDisplayTarget(
    string SessionDisplayName,
    string MonitorDevicePath,
    string FriendlyName,
    uint OutputTechnology,
    bool IsPhysical,
    bool IsInternal);

internal static class DisplayConfigMonitorMap
{
    private const int SourceDeviceNameType = 1;
    private const int TargetDeviceNameType = 2;
    private const int ErrorInsufficientBuffer = 122;
    private const int MaximumBufferAttempts = 3;

    public static IReadOnlyDictionary<string, ActiveDisplayTarget> GetActiveTargets()
    {
        var targets = new Dictionary<string, ActiveDisplayTarget>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in ReadActiveTargetPaths(preserveUnknownTargets: false))
        {
            targets[target.SessionDisplayName] = target;
        }

        return targets;
    }

    // Audio identity needs every physical target of a cloned source; brightness keeps the legacy dictionary above.
    internal static IReadOnlyList<ActiveDisplayTarget> GetActiveTargetPaths() => ReadActiveTargetPaths(preserveUnknownTargets: true);

    private static IReadOnlyList<ActiveDisplayTarget> ReadActiveTargetPaths(bool preserveUnknownTargets)
    {
        for (var attempt = 0; attempt < MaximumBufferAttempts; attempt++)
        {
            if (NativeMethods.GetDisplayConfigBufferSizes(
                NativeMethods.QueryDisplayConfigOnlyActivePaths,
                out var pathCount,
                out var modeCount) != 0)
            {
                return [];
            }

            var paths = new NativeMethods.DisplayConfigPathInfo[pathCount];
            var modeInfoBuffer = modeCount == 0 ? nint.Zero : Marshal.AllocHGlobal(checked((int)modeCount * 64));
            try
            {
                var actualPathCount = pathCount;
                var actualModeCount = modeCount;
                var result = NativeMethods.QueryDisplayConfig(
                    NativeMethods.QueryDisplayConfigOnlyActivePaths,
                    ref actualPathCount,
                    paths,
                    ref actualModeCount,
                    modeInfoBuffer,
                    nint.Zero);
                if (result == ErrorInsufficientBuffer)
                {
                    continue;
                }

                if (result != 0)
                {
                    return [];
                }

                var targets = new List<ActiveDisplayTarget>();
                foreach (var path in paths.Take((int)actualPathCount))
                {
                    if (!TryGetSourceName(path.SourceInfo, out var sessionDisplayName))
                    {
                        continue;
                    }

                    if (!path.TargetInfo.TargetAvailable || !TryGetTargetName(path.TargetInfo, out var targetName))
                    {
                        if (preserveUnknownTargets)
                        {
                            // Retain the source's unresolved target so a partial clone query cannot bind its first readable panel.
                            targets.Add(new ActiveDisplayTarget(sessionDisplayName, string.Empty, string.Empty,
                                path.TargetInfo.OutputTechnology, false, false));
                        }

                        continue;
                    }

                    var isPhysical = path.TargetInfo.OutputTechnology is not NativeMethods.DisplayConfigOutputTechnologyMiracast
                        and not NativeMethods.DisplayConfigOutputTechnologyIndirectWired
                        and not NativeMethods.DisplayConfigOutputTechnologyIndirectVirtual
                        && MonitorDeviceIdentity.IsPhysicalDisplay(targetName.MonitorDevicePath);
                    targets.Add(new ActiveDisplayTarget(
                        sessionDisplayName,
                        targetName.MonitorDevicePath,
                        targetName.MonitorFriendlyDeviceName,
                        path.TargetInfo.OutputTechnology,
                        isPhysical,
                        path.TargetInfo.OutputTechnology is NativeMethods.DisplayConfigOutputTechnologyInternal
                            or NativeMethods.DisplayConfigOutputTechnologyLvds
                            or NativeMethods.DisplayConfigOutputTechnologyDisplayPortEmbedded
                            or NativeMethods.DisplayConfigOutputTechnologyUdiEmbedded));
                }

                return targets;
            }
            finally
            {
                if (modeInfoBuffer != nint.Zero)
                {
                    Marshal.FreeHGlobal(modeInfoBuffer);
                }
            }
        }

        return [];
    }

    private static bool TryGetSourceName(
        NativeMethods.DisplayConfigPathSourceInfo source,
        out string sessionDisplayName)
    {
        var request = new NativeMethods.DisplayConfigSourceDeviceName
        {
            Header = new NativeMethods.DisplayConfigDeviceInfoHeader
            {
                Type = SourceDeviceNameType,
                Size = (uint)Marshal.SizeOf<NativeMethods.DisplayConfigSourceDeviceName>(),
                AdapterId = source.AdapterId,
                Id = source.Id
            }
        };

        if (NativeMethods.DisplayConfigGetSourceDeviceInfo(ref request) == 0
            && !string.IsNullOrWhiteSpace(request.ViewGdiDeviceName))
        {
            sessionDisplayName = request.ViewGdiDeviceName;
            return true;
        }

        sessionDisplayName = string.Empty;
        return false;
    }

    private static bool TryGetTargetName(
        NativeMethods.DisplayConfigPathTargetInfo target,
        out NativeMethods.DisplayConfigTargetDeviceName targetName)
    {
        targetName = new NativeMethods.DisplayConfigTargetDeviceName
        {
            Header = new NativeMethods.DisplayConfigDeviceInfoHeader
            {
                Type = TargetDeviceNameType,
                Size = (uint)Marshal.SizeOf<NativeMethods.DisplayConfigTargetDeviceName>(),
                AdapterId = target.AdapterId,
                Id = target.Id
            }
        };

        return NativeMethods.DisplayConfigGetTargetDeviceInfo(ref targetName) == 0;
    }
}
