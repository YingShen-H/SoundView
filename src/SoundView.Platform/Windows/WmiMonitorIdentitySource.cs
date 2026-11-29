using System.Management;

namespace SoundView.Platform.Windows;

internal static class WmiMonitorIdentitySource
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(2);
    private static readonly object Gate = new();
    private static Task<IReadOnlyList<WmiMonitorIdentityReading>>? _pendingRead;

    internal static IReadOnlyList<WmiMonitorIdentityReading> Read()
    {
        Task<IReadOnlyList<WmiMonitorIdentityReading>> read;
        lock (Gate)
        {
            // A stuck WMI provider must not create another blocked worker on every retry.
            read = _pendingRead ??= Task.Run(ReadCore);
        }

        try
        {
            return read.WaitAsync(QueryTimeout).GetAwaiter().GetResult();
        }
        finally
        {
            lock (Gate)
            {
                if (read.IsCompleted && ReferenceEquals(_pendingRead, read))
                {
                    _pendingRead = null;
                }
            }
        }
    }

    private static IReadOnlyList<WmiMonitorIdentityReading> ReadCore()
    {
        var scope = new ManagementScope(@"\\.\root\WMI", new ConnectionOptions { Timeout = QueryTimeout });
        using var searcher = new ManagementObjectSearcher(scope,
            new ObjectQuery("SELECT InstanceName, ManufacturerName, ProductCodeID, SerialNumberID FROM WmiMonitorID WHERE Active = TRUE"),
            new System.Management.EnumerationOptions { Timeout = QueryTimeout, ReturnImmediately = false });
        using var rows = searcher.Get();
        var readings = new List<WmiMonitorIdentityReading>();
        foreach (ManagementObject row in rows)
        {
            using (row)
            {
                if (row["InstanceName"] is string instanceName && !string.IsNullOrWhiteSpace(instanceName))
                {
                    readings.Add(new WmiMonitorIdentityReading(instanceName,
                        DecodeField(row["ManufacturerName"] as ushort[]),
                        DecodeField(row["ProductCodeID"] as ushort[]),
                        DecodeField(row["SerialNumberID"] as ushort[])));
                }
            }
        }

        return readings;
    }

    internal static string DecodeField(ushort[]? value) => value is null
        ? string.Empty
        : new string(value.TakeWhile(character => character != 0).Select(character => (char)character).ToArray()).Trim();
}
