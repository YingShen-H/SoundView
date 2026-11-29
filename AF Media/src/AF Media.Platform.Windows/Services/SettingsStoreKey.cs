using System.Text.Json;
using Microsoft.Win32;

namespace AFMedia.Services;

/// <summary>
/// Stores settings in this deployment's atomic JSON file. A writable handle
/// serializes the whole update so services cannot overwrite one another.
/// </summary>
internal sealed class SettingsStoreKey : IDisposable
{
    private static readonly object FileSync = new();
    private readonly string? _path;
    private readonly Dictionary<string, JsonElement>? _values;
    private readonly bool _writable;
    private readonly bool _recovered;
    private bool _changed;
    private bool _disposed;

    private SettingsStoreKey(string path, Dictionary<string, JsonElement> values, bool writable, bool recovered)
    {
        _path = path;
        _values = values;
        _writable = writable;
        _recovered = recovered;
    }

    public static SettingsStoreKey? Open(bool writable)
    {
        Monitor.Enter(FileSync);
        try
        {
            var path = ConfigurationDataPathService.SettingsFilePath;
            var exists = File.Exists(path) || File.Exists(path + ".bak");
            var values = ReadValues(path, out var recovered);
            if (!writable && !exists) return null;
            var key = new SettingsStoreKey(path, values, writable, recovered);
            if (writable) return key; // Dispose releases this write transaction's lock.
            return key;
        }
        catch
        {
            if (writable) Monitor.Exit(FileSync);
            throw;
        }
        finally
        {
            if (!writable) Monitor.Exit(FileSync);
        }
    }

    public object? GetValue(string name)
    {
        if (!_values!.TryGetValue(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number when value.TryGetInt32(out var integer) => integer,
            JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
            _ => null
        };
    }

    public string[] GetValueNames() => _values!.Keys.ToArray();

    public void SetValue(string name, object value, RegistryValueKind kind)
    {
        EnsureWritable();
        _values![name] = JsonSerializer.SerializeToElement(value);
        _changed = true;
    }

    public void DeleteValue(string name, bool throwOnMissingValue)
    {
        EnsureWritable();
        if (_values!.Remove(name)) _changed = true;
        else if (throwOnMissingValue) throw new ArgumentException($"Setting does not exist: {name}");
    }

    private void EnsureWritable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_writable) throw new InvalidOperationException("The settings store is read-only.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_writable) return;
        try
        {
            if (_changed) WriteValues(_path!, _values!, _recovered);
        }
        finally { Monitor.Exit(FileSync); }
    }

    private static Dictionary<string, JsonElement> ReadValues(string path, out bool recovered)
    {
        recovered = false;
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(candidate));
                var root = document.RootElement;
                if (!root.TryGetProperty("SchemaVersion", out var schema)
                    || schema.ValueKind != JsonValueKind.Number
                    || !schema.TryGetInt32(out var version) || version != 1)
                    throw new InvalidDataException("Unsupported AF MEDIA settings schema.");
                if (!root.TryGetProperty("Values", out var values) || values.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("AF MEDIA settings values must be an object.");
                var result = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in values.EnumerateObject())
                {
                    if (!result.TryAdd(property.Name, property.Value.Clone()))
                        throw new InvalidDataException("AF MEDIA settings contain duplicate value names.");
                }
                recovered = candidate != path;
                return result;
            }
            catch (Exception exception) when (exception is JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException)
            {
                DiagnosticsLogService.Write("settings-store-invalid", exception, candidate);
            }
        }
        return new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
    }

    private static void WriteValues(string path, Dictionary<string, JsonElement> values, bool recovered)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(new { SchemaVersion = 1, Values = values },
                new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(path) && !recovered)
                File.Replace(temporaryPath, path, path + ".bak");
            else
                File.Move(temporaryPath, path, overwrite: true);
            if (!File.Exists(path + ".bak")) File.Copy(path, path + ".bak");
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
}
