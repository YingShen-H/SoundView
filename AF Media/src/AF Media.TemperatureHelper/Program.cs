using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Text.Json;
using System.Text.Json.Serialization;
using LibreHardwareMonitor.Hardware;

namespace AFMedia.TemperatureHelper;

internal static class Program
{
    private const string ParentPidArgument = "--parent-pid";
    private const string DiagnoseArgument = "--diagnose";
    private const int SampleIntervalMilliseconds = 1_000;

    public static int Main(string[] args)
    {
        if (!TryGetParentPid(args, out var parentPid))
        {
            Console.Error.WriteLine("AF Media temperature helper requires a parent process.");
            return 2;
        }

        var computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMotherboardEnabled = true,
            IsMemoryEnabled = false,
            IsStorageEnabled = false,
            IsNetworkEnabled = false,
            IsBatteryEnabled = false,
            IsControllerEnabled = false,
            IsPowerMonitorEnabled = false,
            IsPsuEnabled = false
        };

        try
        {
            computer.Open();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Unable to open hardware sensors: {exception.Message}");
        }

        try
        {
            if (args.Any(arg => string.Equals(
                arg,
                DiagnoseArgument,
                StringComparison.OrdinalIgnoreCase)))
            {
                WriteDiagnostics(computer);
                return 0;
            }

            while (IsParentRunning(parentPid))
            {
                WriteSnapshot(computer);
                Thread.Sleep(SampleIntervalMilliseconds);
            }
        }
        finally
        {
            try
            {
                computer.Close();
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Unable to close hardware sensors: {exception.Message}");
            }
        }

        return 0;
    }

    private static void WriteDiagnostics(IComputer computer)
    {
        Console.Error.WriteLine(computer.GetReport());

        foreach (var hardware in EnumerateHardware(computer.Hardware))
        {
            try
            {
                hardware.Update();
                Console.Error.WriteLine(
                    $"HARDWARE\t{hardware.HardwareType}\t{hardware.Name}");
                foreach (var sensor in hardware.Sensors)
                {
                    Console.Error.WriteLine(
                        $"SENSOR\t{sensor.SensorType}\t{sensor.Name}\t{sensor.Value?.ToString(CultureInfo.InvariantCulture) ?? "null"}");
                }
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(
                    $"ERROR\t{hardware.HardwareType}\t{hardware.Name}\t{exception.Message}");
            }
        }

        Console.Error.WriteLine(
            $"ACPI\t{ReadAcpiThermalZoneTemperature()?.ToString(CultureInfo.InvariantCulture) ?? "null"}");
    }

    private static void WriteSnapshot(IComputer computer)
    {
        try
        {
            var sensors = EnumerateHardware(computer.Hardware)
                .SelectMany(hardware => ReadHardwareSensors(hardware))
                .ToArray();
            var cpuTemperature = SelectTemperature(sensors, IsCpuHardware, ScoreCpuSensor) ??
                ReadAcpiThermalZoneTemperature();
            var snapshot = new TemperatureSnapshot(
                cpuTemperature,
                SelectTemperature(sensors, IsGpuHardware, ScoreGpuSensor));
            Console.WriteLine(JsonSerializer.Serialize(snapshot));
            Console.Out.Flush();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Unable to read hardware sensors: {exception.Message}");
            Console.WriteLine(JsonSerializer.Serialize(new TemperatureSnapshot(null, null)));
            Console.Out.Flush();
        }
    }

    private static IEnumerable<IHardware> EnumerateHardware(IEnumerable<IHardware> hardware)
    {
        foreach (var item in hardware)
        {
            yield return item;
            foreach (var child in EnumerateHardware(item.SubHardware))
            {
                yield return child;
            }
        }
    }

    private static IEnumerable<TemperatureSensor> ReadHardwareSensors(IHardware hardware)
    {
        try
        {
            hardware.Update();
            return hardware.Sensors
                .Where(sensor => string.Equals(
                    sensor.SensorType.ToString(),
                    "Temperature",
                    StringComparison.OrdinalIgnoreCase))
                .Select(sensor => new TemperatureSensor(
                    hardware.HardwareType.ToString(),
                    hardware.Name,
                    sensor.Name,
                    sensor.Value))
                .Where(sensor => sensor.Value is float value && IsValidTemperature(value))
                .ToArray();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(
                $"Unable to update {hardware.Name}: {exception.Message}");
            return [];
        }
    }

    private static int? SelectTemperature(
        IReadOnlyList<TemperatureSensor> sensors,
        Func<TemperatureSensor, bool> hardwareFilter,
        Func<string, int> score)
    {
        var candidates = sensors
            .Where(sensor => hardwareFilter(sensor))
            .Select(sensor => new
            {
                Sensor = sensor,
                Score = score(sensor.SensorName)
            })
            .Where(item => item.Score < int.MaxValue)
            .OrderBy(item => item.Score)
            .ThenByDescending(item => item.Sensor.Value)
            .ToArray();

        if (candidates.Length == 0)
        {
            return null;
        }

        return (int)Math.Round(candidates[0].Sensor.Value!.Value,
            MidpointRounding.AwayFromZero);
    }

    private static bool IsCpuHardware(TemperatureSensor sensor) =>
        sensor.HardwareType.Contains("Cpu", StringComparison.OrdinalIgnoreCase) ||
        (IsBoardSensorHardware(sensor.HardwareType) &&
            IsLikelyCpuTemperatureSensor(sensor.SensorName));

    private static bool IsBoardSensorHardware(string hardwareType) =>
        ContainsAny(hardwareType, "motherboard", "superio", "embeddedcontroller");

    private static bool IsGpuHardware(TemperatureSensor sensor) =>
        sensor.HardwareType.Contains("Gpu", StringComparison.OrdinalIgnoreCase);

    private static int ScoreCpuSensor(string name)
    {
        if (ContainsAny(name, "package", "tctl/tdie", "cpu die")) return 0;
        if (ContainsAny(name, "tdie", "core average", "cpu average")) return 1;
        if (ContainsAny(name, "tctl", "cpu")) return 2;
        if (name.Contains("core", StringComparison.OrdinalIgnoreCase)) return 3;
        return int.MaxValue;
    }

    private static bool IsLikelyCpuTemperatureSensor(string name) =>
        ContainsAny(
            name,
            "cpu",
            "package",
            "tctl",
            "tdie",
            "ccd",
            "peci",
            "core");

    private static int ScoreGpuSensor(string name)
    {
        if (ContainsAny(name, "hot spot", "hotspot", "junction", "memory")) return int.MaxValue;
        if (ContainsAny(name, "gpu core", "gpu temperature", "core", "temperature")) return 0;
        return int.MaxValue;
    }

    private static bool ContainsAny(string value, params string[] candidates) =>
        candidates.Any(candidate => value.Contains(candidate, StringComparison.OrdinalIgnoreCase));

    private static bool IsValidTemperature(float value) =>
        !float.IsNaN(value) && !float.IsInfinity(value) && value is >= -20 and <= 150;

    private static int? ReadAcpiThermalZoneTemperature()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\cimv2",
                "SELECT HighPrecisionTemperature, Temperature " +
                "FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            using var results = searcher.Get();
            var temperatures = new List<double>();
            foreach (ManagementBaseObject thermalZone in results)
            {
                using (thermalZone)
                {
                    if (TryConvertAcpiTemperature(
                        thermalZone["HighPrecisionTemperature"],
                        scale: 10,
                        out var highPrecisionTemperature))
                    {
                        temperatures.Add(highPrecisionTemperature);
                        continue;
                    }

                    if (TryConvertAcpiTemperature(
                        thermalZone["Temperature"],
                        scale: 1,
                        out var temperature))
                    {
                        temperatures.Add(temperature);
                    }
                }
            }

            return temperatures.Count == 0
                ? null
                : (int)Math.Round(temperatures.Max(), MidpointRounding.AwayFromZero);
        }
        catch (Exception exception) when (
            exception is ManagementException or
            UnauthorizedAccessException or
            InvalidOperationException or
            PlatformNotSupportedException or
            System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static bool TryConvertAcpiTemperature(
        object? rawValue,
        double scale,
        out double celsius)
    {
        celsius = 0;
        if (rawValue is null ||
            !double.TryParse(
                Convert.ToString(rawValue, CultureInfo.InvariantCulture),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var kelvinScaled))
        {
            return false;
        }

        celsius = (kelvinScaled / scale) - 273.15;
        return !double.IsNaN(celsius) &&
            !double.IsInfinity(celsius) &&
            celsius is >= -20 and <= 150;
    }

    private static bool TryGetParentPid(
        IReadOnlyList<string> args,
        out int parentPid)
    {
        parentPid = 0;
        var index = Array.FindIndex(args.ToArray(), arg =>
            string.Equals(arg, ParentPidArgument, StringComparison.OrdinalIgnoreCase));
        return index >= 0 &&
            index + 1 < args.Count &&
            int.TryParse(args[index + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out parentPid) &&
            parentPid > 0;
    }

    private static bool IsParentRunning(int parentPid)
    {
        try
        {
            using var parent = Process.GetProcessById(parentPid);
            return !parent.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private sealed record TemperatureSensor(
        string HardwareType,
        string HardwareName,
        string SensorName,
        float? Value);

    private sealed record TemperatureSnapshot(
        [property: JsonPropertyName("cpu")] int? Cpu,
        [property: JsonPropertyName("gpu")] int? Gpu);
}
