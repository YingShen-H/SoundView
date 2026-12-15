using System.Text.Json;
using AFMedia.Models;

namespace AFMedia.Services;

public sealed partial class WirelessBatteryPluginService
{
    private sealed record GearRequest(long Id, int Gear, int Rpm, TaskCompletionSource<bool> Completion);
    private readonly Dictionary<string, GearRequest> _pendingGears = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _lastFanReports = new(StringComparer.OrdinalIgnoreCase);
    private long _nextGearRequest;
    private Timer? _fanExpiry;

    // The host can still be paired with a previous, independently installed worker.
    internal static WirelessDeviceBatteryInfo MergeDevice(WirelessDeviceBatteryInfo row, WirelessDeviceBatteryInfo? previous)
    {
        if (!row.IsCooler && !(row.Key.StartsWith("bt:", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(row.Name?.Replace(" ", ""), "FlyDigiBS2PRO", StringComparison.OrdinalIgnoreCase))) return row;

        var same = previous is { IsCooler: true } && string.Equals(row.Key, previous.Key, StringComparison.OrdinalIgnoreCase);
        var fan = row.Connected && !row.Asleep && same ? previous!.Cooler : null;
        return row with
        {
            Kind = "cooler", Cooler = fan, Percent = null, Level = null, Detail = null, MeasuredAt = null,
            Connected = fan is not null, Asleep = false, Full = false, Charging = false, SupportsVibration = false,
            Stats = null, History12h = null, Dpi = null, Buds = null
        };
    }

    public async Task<bool> SelectCoolerGearAsync(string key, int gear, int expectedRpm)
    {
        GearRequest request;
        lock (_gate)
        {
            var fan = FindFanLocked(key);
            if (_disposed || !_snapshot.IsRunning || fan is null || !fan.CanSelect(gear) || fan.Presets[gear - 1] != expectedRpm ||
                _pendingGears.ContainsKey(key) || !_lastFanReports.TryGetValue(key, out var last) ||
                Environment.TickCount64 - last > 3000) return false;
            request = new(++_nextGearRequest, gear, fan.Presets[gear - 1],
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
            _pendingGears.Add(key, request);
        }
        try
        {
            var payload = JsonSerializer.Serialize(new { cmd = "set_cooler_gear", key, gear, expectedRpm = request.Rpm, requestId = request.Id,
                expiresMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 3000 });
            if (!await SendStdinCommandAsync(payload, false).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false)) return false;
            return await request.Completion.Task.WaitAsync(TimeSpan.FromSeconds(6)).ConfigureAwait(false);
        }
        catch (TimeoutException) { return false; }
        finally
        {
            lock (_gate)
            {
                if (_pendingGears.GetValueOrDefault(key) == request) _pendingGears.Remove(key);
            }
        }
    }

    private WirelessCoolerInfo? FindFanLocked(string key) => _snapshot.Devices.FirstOrDefault(d =>
        d.IsCooler && d.Connected && string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase))?.Cooler;

    private void HandleCoolerMessage(object sender, PluginSnapshotPayload message)
    {
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(sender, _process) || !_snapshot.IsRunning) return;
            var key = message.CoolerKey!;
            if (message.RequestId is { } id)
            {
                if (_pendingGears.TryGetValue(key, out var pending) && pending.Id == id)
                    pending.Completion.TrySetResult(message.Confirmed && FindFanLocked(key)?.Matches(pending.Gear, pending.Rpm) == true);
                return;
            }
            var next = _snapshot.WithCooler(key, message.Cooler);
            if (ReferenceEquals(next, _snapshot)) return;
            if (message.Cooler is { Valid: true })
            {
                _lastFanReports[key] = Environment.TickCount64;
                _fanExpiry ??= new Timer(ExpireFanReports, null, 1000, 1000);
            }
            else DropFanLocked(key);
            UpdateSnapshotLocked(next with { CoolerUpdate = true });
        }
    }

    private void ExpireFanReports(object? state)
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var key in _lastFanReports.Where(e => Environment.TickCount64 - e.Value > 4000).Select(e => e.Key).ToArray())
            {
                DropFanLocked(key);
                UpdateSnapshotLocked(_snapshot.WithCooler(key, null) with { CoolerUpdate = true });
            }
        }
    }

    private void DropFanLocked(string key)
    {
        _lastFanReports.Remove(key);
        if (_pendingGears.Remove(key, out var req)) req.Completion.TrySetResult(false);
        if (_lastFanReports.Count == 0)
        {
            _fanExpiry?.Dispose();
            _fanExpiry = null;
        }
    }

    private void PruneCoolersLocked(WirelessDeviceBatteryInfo[] devices)
    {
        foreach (var key in _lastFanReports.Keys.ToArray())
            if (!devices.Any(d => d.Cooler is not null && string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase)))
                DropFanLocked(key);
    }

    private void ResetCoolersLocked()
    {
        foreach (var key in _lastFanReports.Keys.ToArray())
        {
            DropFanLocked(key);
            _snapshot = _snapshot.WithCooler(key, null);
        }
        _snapshot = _snapshot with { CoolerUpdate = false };
    }
}
