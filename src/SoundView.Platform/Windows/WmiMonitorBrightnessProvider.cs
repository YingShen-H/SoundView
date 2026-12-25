using System.Management;

namespace SoundView.Platform.Windows;

internal sealed record WmiBrightnessReading(string InstanceName, byte CurrentBrightness);

internal sealed class WmiMonitorBrightnessProvider
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromMilliseconds(600);
    private readonly object _readLock = new();
    private readonly Func<Task<IReadOnlyDictionary<string, WmiBrightnessReading>>> _read;
    private Task<IReadOnlyDictionary<string, WmiBrightnessReading>>? _pendingRead;

    public WmiMonitorBrightnessProvider() : this(() => Task.Run(ReadCore)) { }

    internal WmiMonitorBrightnessProvider(Func<Task<IReadOnlyDictionary<string, WmiBrightnessReading>>> read) => _read = read;

    public async Task<IReadOnlyDictionary<string, WmiBrightnessReading>> ReadCurrentBrightnessAsync(CancellationToken cancellationToken)
    {
        Task<IReadOnlyDictionary<string, WmiBrightnessReading>> read;
        lock (_readLock)
        {
            if (_pendingRead is null || _pendingRead.IsCompleted)
            {
                _ = _pendingRead?.Exception;
                _pendingRead = _read();
            }

            read = _pendingRead;
        }

        try
        {
            return await read.WaitAsync(QueryTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException("系统亮度查询超时", exception);
        }
    }

    private static IReadOnlyDictionary<string, WmiBrightnessReading> ReadCore()
    {
        var readings = new Dictionary<string, WmiBrightnessReading>(StringComparer.Ordinal);
        var scope = CreateWmiScope();
        using var searcher = new ManagementObjectSearcher(
            scope,
            new ObjectQuery("SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness"),
            new System.Management.EnumerationOptions { Timeout = QueryTimeout, ReturnImmediately = true });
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
        out bool targetFound,
        CancellationToken cancellationToken = default)
    {
        returnDescription = null;
        targetFound = false;
        var targetId = MonitorDeviceIdentity.NormalizeDeviceInstancePath(monitorId);
        var scope = CreateWmiScope();
        using var searcher = new ManagementObjectSearcher(
            scope,
            new ObjectQuery("SELECT InstanceName FROM WmiMonitorBrightnessMethods"),
            new System.Management.EnumerationOptions { Timeout = QueryTimeout, ReturnImmediately = true });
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
                cancellationToken.ThrowIfCancellationRequested();
                var brightness = (byte)Math.Round(Math.Clamp(percent, 0, 100), MidpointRounding.AwayFromZero);
                using var input = monitor.GetMethodParameters("WmiSetBrightness");
                input["Timeout"] = 0u;
                input["Brightness"] = brightness;
                cancellationToken.ThrowIfCancellationRequested();
                using var output = monitor.InvokeMethod("WmiSetBrightness", input, new InvokeMethodOptions { Timeout = QueryTimeout });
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
        var scope = new ManagementScope(@"\\.\root\WMI", new ConnectionOptions { Timeout = QueryTimeout });
        scope.Connect();
        return scope;
    }
}
