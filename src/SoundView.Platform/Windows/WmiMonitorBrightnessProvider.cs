using System.Management;

namespace SoundView.Platform.Windows;

internal sealed record WmiBrightnessReading(string InstanceName, byte CurrentBrightness);

internal sealed class WmiMonitorBrightnessProvider
{
    public IReadOnlyDictionary<string, WmiBrightnessReading> ReadCurrentBrightness()
    {
        var readings = new Dictionary<string, WmiBrightnessReading>(StringComparer.Ordinal);
        var scope = CreateWmiScope();
        using var searcher = new ManagementObjectSearcher(
            scope,
            new ObjectQuery("SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness"));
        using var results = searcher.Get();

        foreach (ManagementObject monitor in results)
        {
            using (monitor)
            {
                var instanceName = monitor["InstanceName"] as string;
                if (string.IsNullOrWhiteSpace(instanceName)
                    || monitor["CurrentBrightness"] is not byte brightness)
                {
                    continue;
                }

                var identity = MonitorDeviceIdentity.NormalizeDeviceInstancePath(instanceName);
                if (identity.Length > 0)
                {
                    readings.TryAdd(identity, new WmiBrightnessReading(instanceName, brightness));
                }
            }
        }

        return readings;
    }

    public bool TrySetBrightness(
        string monitorId,
        double percent,
        out string? returnDescription,
        out bool targetFound)
    {
        returnDescription = null;
        targetFound = false;
        var targetId = MonitorDeviceIdentity.NormalizeDeviceInstancePath(monitorId);
        var scope = CreateWmiScope();
        using var searcher = new ManagementObjectSearcher(
            scope,
            new ObjectQuery("SELECT InstanceName FROM WmiMonitorBrightnessMethods"));
        using var results = searcher.Get();

        foreach (ManagementObject monitor in results)
        {
            using (monitor)
            {
                var instanceName = monitor["InstanceName"] as string;
                if (!string.Equals(
                    MonitorDeviceIdentity.NormalizeDeviceInstancePath(instanceName),
                    targetId,
                    StringComparison.Ordinal))
                {
                    continue;
                }

                targetFound = true;
                var brightness = (byte)Math.Round(Math.Clamp(percent, 0, 100), MidpointRounding.AwayFromZero);
                using var input = monitor.GetMethodParameters("WmiSetBrightness");
                input["Timeout"] = 0u;
                input["Brightness"] = brightness;
                using var output = monitor.InvokeMethod("WmiSetBrightness", input, null);
                var returnValue = output?["ReturnValue"];
                returnDescription = DescribeSetBrightnessResult(returnValue);
                return IsSetBrightnessSuccessful(returnValue);
            }
        }

        return false;
    }

    internal static bool IsSetBrightnessSuccessful(object? returnValue) => returnValue switch
    {
        null => true,
        bool succeeded => succeeded,
        byte code => code == 0,
        ushort code => code == 0,
        uint code => code == 0,
        ulong code => code == 0,
        sbyte code => code == 0,
        short code => code == 0,
        int code => code == 0,
        long code => code == 0,
        _ => false
    };

    private static string DescribeSetBrightnessResult(object? returnValue) => returnValue switch
    {
        null => "implicit-success",
        bool succeeded => succeeded ? "true" : "false",
        _ => $"{Convert.ToString(returnValue, System.Globalization.CultureInfo.InvariantCulture)} ({returnValue.GetType().Name})"
    };

    private static ManagementScope CreateWmiScope()
    {
        var scope = new ManagementScope(@"\\.\root\WMI");
        scope.Connect();
        return scope;
    }
}
