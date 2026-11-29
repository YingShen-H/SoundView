using System.Security.Cryptography;
using System.Text;

namespace SoundView.Platform.Windows;

public static class MonitorDeviceIdentity
{
    internal static string? CreateHardwareId(string? manufacturer, string? productCode, string? serialNumber)
    {
        static string Normalize(string? value) => (value ?? string.Empty)
            .Trim(' ', '\0', '\r', '\n', '\t').ToUpperInvariant();
        var maker = Normalize(manufacturer);
        var product = Normalize(productCode);
        var serial = Normalize(serialNumber);
        var compactSerial = new string(serial.Where(char.IsLetterOrDigit).ToArray());
        var numericSerial = compactSerial.StartsWith("0X", StringComparison.Ordinal) ? compactSerial[2..] : compactSerial;
        if (maker.Length == 0 || product.Length == 0 || compactSerial.Length == 0
            || numericSerial.All(character => character == '0')
            || numericSerial.All(character => character == 'F')
            || compactSerial is "UNKNOWN" or "NA" or "NONE" or "NULL" or "DEFAULT" or "SERIAL"
                or "SERIALNUMBER" or "SERIALNO" or "NOSERIALNUMBER" or "NOTSPECIFIED" or "NOTAVAILABLE" or "UNSPECIFIED"
                or "TOBEFILLEDBYOEM" or "12345" or "123456" or "1234567" or "12345678" or "123456789" or "1234567890"
                or "0123456789")
        {
            return null;
        }

        static string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        return $"EDID1.{Encode(maker)}.{Encode(product)}.{Encode(serial)}";
    }

    public static string NormalizeDeviceInstancePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var normalized = path.Trim().Replace('/', '\\').ToUpperInvariant();
        normalized = normalized.Replace("\\\\?\\", string.Empty, StringComparison.Ordinal);
        var classGuidIndex = normalized.IndexOf("#{", StringComparison.Ordinal);
        if (classGuidIndex >= 0)
        {
            normalized = normalized[..classGuidIndex];
        }

        if (normalized.Contains('#'))
        {
            normalized = normalized.Replace('#', '\\');
        }

        while (normalized.EndsWith("_0", StringComparison.Ordinal))
        {
            normalized = normalized[..^2];
        }

        return normalized.Trim('\\');
    }

    public static bool IsPhysicalDisplay(string? devicePath)
    {
        var normalized = NormalizeDeviceInstancePath(devicePath);
        if (!normalized.StartsWith("DISPLAY\\", StringComparison.Ordinal)
            && !normalized.StartsWith("MONITOR\\", StringComparison.Ordinal))
        {
            return false;
        }

        return !normalized.Contains("RDP", StringComparison.Ordinal)
            && !normalized.Contains("VIRTUAL", StringComparison.Ordinal)
            && !normalized.Contains("INDIRECT", StringComparison.Ordinal)
            && !normalized.Contains("WIRELESS", StringComparison.Ordinal)
            && !normalized.Contains("WFD", StringComparison.Ordinal);
    }

    public static string ResolveStableId(
        string? edidDevicePath,
        string? wmiInstancePath,
        string? displayConfigTargetPath,
        string? displayName)
    {
        foreach (var candidate in new[]
        {
            edidDevicePath,
            wmiInstancePath,
            displayConfigTargetPath,
            displayName
        })
        {
            var normalized = NormalizeDeviceInstancePath(candidate);
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                return normalized;
            }
        }

        return "DISPLAY-UNKNOWN";
    }

    public static IReadOnlyList<string> DisambiguateStableIds(
        IReadOnlyList<(string StableId, string FullDevicePath)> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);

        var duplicateIds = devices
            .GroupBy(device => device.StableId, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);

        return devices
            .Select(device => duplicateIds.Contains(device.StableId)
                ? $"{device.StableId}-{ComputeShortHash(device.FullDevicePath)}"
                : device.StableId)
            .ToArray();
    }

    private static string ComputeShortHash(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes[..4]);
    }
}
