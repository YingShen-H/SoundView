using System.Collections.Concurrent;
using System.Globalization;
using SoundView.Contracts;
using SoundView.Core.Models;

namespace SoundView.Platform.Windows;

public sealed class WindowsBrightnessController : IBrightnessController
{
    private readonly MonitorEnumerator _monitorEnumerator;
    private readonly WmiMonitorBrightnessProvider _wmiProvider;
    private readonly DdcCiMonitorBrightnessProvider _ddcProvider;
    private readonly MonitorOperationGate _writeGate = new();
    private readonly ConcurrentDictionary<string, bool> _wmiTargets = new(StringComparer.Ordinal);
    private readonly Action<string, string?>? _diagnostics;
    private readonly object _readDiagnosticsLock = new();
    private readonly Dictionary<string, string> _lastReadDiagnostics = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _lastDdcReadDiagnostics = new(StringComparer.Ordinal);

    public WindowsBrightnessController()
        : this(diagnostics: null)
    {
    }

    public WindowsBrightnessController(Action<string, string?>? diagnostics)
        : this(new MonitorEnumerator(), new WmiMonitorBrightnessProvider(), new DdcCiMonitorBrightnessProvider(), diagnostics)
    {
    }

    internal WindowsBrightnessController(
        MonitorEnumerator monitorEnumerator,
        WmiMonitorBrightnessProvider wmiProvider,
        DdcCiMonitorBrightnessProvider ddcProvider,
        Action<string, string?>? diagnostics = null)
    {
        _monitorEnumerator = monitorEnumerator;
        _wmiProvider = wmiProvider;
        _ddcProvider = ddcProvider;
        _diagnostics = diagnostics;
    }

    public Task<IReadOnlyList<MonitorBrightnessState>> GetStatesAsync(CancellationToken cancellationToken) =>
        Task.Run(() => ReadStatesAsync(cancellationToken), cancellationToken);

    public Task SetBrightnessAsync(string monitorId, double percent, CancellationToken cancellationToken) =>
        _writeGate.RunAsync(
            monitorId,
            () => Task.Run(
                () => SetBrightness(monitorId, percent, cancellationToken),
                cancellationToken));

    private async Task<IReadOnlyList<MonitorBrightnessState>> ReadStatesAsync(CancellationToken cancellationToken)
    {
        var targets = _monitorEnumerator.GetPhysicalDisplayTargets();
        var embedded = new Dictionary<string, byte>(StringComparer.Ordinal);
        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (EmbeddedPanelBrightness.TryRead(target, out var value))
            {
                embedded[target.Id] = value;
            }
        }

        IReadOnlyDictionary<string, WmiBrightnessReading> wmiReadings;
        string? wmiReadError = null;
        try
        {
            wmiReadings = embedded.Count > 0 && targets.All(target => !target.IsInternal || embedded.ContainsKey(target.Id))
                ? new Dictionary<string, WmiBrightnessReading>(StringComparer.Ordinal)
                : await _wmiProvider.ReadCurrentBrightnessAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            wmiReadings = new Dictionary<string, WmiBrightnessReading>(StringComparer.Ordinal);
            wmiReadError = exception.Message;
            Log("brightness-wmi-read-error", exception, "Operation=ReadCurrentBrightness");
        }

        var states = new List<MonitorBrightnessState>();
        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (embedded.TryGetValue(target.Id, out var value))
            {
                states.Add(new MonitorBrightnessState(target.Id, "内置屏幕", value, true, true, null));
                LogReadState(target, "WMI direct", value, null);
                continue;
            }

            var identity = MonitorDeviceIdentity.NormalizeDeviceInstancePath(target.WmiInstancePath);
            var hasWmiReading = wmiReadings.TryGetValue(identity, out var wmiReading);
            if (wmiReadError is null)
            {
                _wmiTargets[target.Id] = hasWmiReading;
            }

            var isInternal = target.IsInternal || hasWmiReading;
            if (isInternal && hasWmiReading && wmiReading is not null)
            {
                states.Add(new MonitorBrightnessState(
                    target.Id,
                    "内置屏幕",
                    wmiReading.CurrentBrightness,
                    IsSupported: true,
                    HasFreshValue: true,
                    StatusMessage: null));
                LogReadState(target, "WMI", wmiReading.CurrentBrightness, null);
                continue;
            }

            string? hardwareError = null;
            try
            {
                if (!isInternal
                    && _ddcProvider.TryRead(
                        target.MonitorHandle,
                        out var externalDdcReading,
                        details => LogDdcReadDiagnostic(target, details))
                    && externalDdcReading is not null)
                {
                    states.Add(new MonitorBrightnessState(
                        target.Id,
                        target.DisplayName,
                        externalDdcReading.Percent,
                        IsSupported: true,
                        HasFreshValue: true,
                        StatusMessage: null));
                    LogReadState(target, "DDC/CI", externalDdcReading.Percent, null);
                    ClearDdcReadDiagnostics(target.Id);
                    continue;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                hardwareError = exception.Message;
                LogTarget(target, "brightness-ddc-read-error", exception.ToString());
            }

            if (!isInternal && hasWmiReading && wmiReading is not null)
            {
                states.Add(new MonitorBrightnessState(
                    target.Id,
                    target.DisplayName,
                    wmiReading.CurrentBrightness,
                    IsSupported: true,
                    HasFreshValue: true,
                    StatusMessage: null));
                LogReadState(target, "WMI fallback", wmiReading.CurrentBrightness, null);
                continue;
            }

            if (isInternal)
            {
                try
                {
                    if (_ddcProvider.TryRead(
                            target.MonitorHandle,
                            out var internalDdcReading,
                            details => LogDdcReadDiagnostic(target, details))
                        && internalDdcReading is not null)
                    {
                        states.Add(new MonitorBrightnessState(
                            target.Id,
                            target.DisplayName,
                            internalDdcReading.Percent,
                            IsSupported: true,
                            HasFreshValue: true,
                            StatusMessage: null));
                        LogReadState(target, "DDC/CI fallback", internalDdcReading.Percent, null);
                        ClearDdcReadDiagnostics(target.Id);
                        continue;
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    hardwareError = exception.Message;
                    LogTarget(target, "brightness-ddc-read-error", exception.ToString());
                }
            }

            var statusMessage = hardwareError is not null
                ? $"硬件亮度探测失败：{hardwareError}"
                : wmiReadError is not null
                    ? $"WMI 亮度读取失败：{wmiReadError}"
                    : "此显示器未提供 WMI 或 DDC/CI 硬件亮度控制";
            states.Add(new MonitorBrightnessState(
                target.Id,
                target.DisplayName,
                null,
                IsSupported: false,
                HasFreshValue: false,
                StatusMessage: statusMessage));
            LogReadState(target, "不可调", null, statusMessage);
        }

        ClearMissingReadDiagnostics(targets);
        return states;
    }

    private void SetBrightness(string monitorId, double percent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var target = _monitorEnumerator.GetPhysicalDisplayTargets()
            .FirstOrDefault(candidate => string.Equals(candidate.Id, monitorId, StringComparison.Ordinal));
        if (target is null)
        {
            Log("brightness-write-target-missing", details: $"MonitorId={monitorId};RequestedPercent={FormatPercent(percent)}");
            throw new InvalidOperationException("显示器已断开或不再可用。");
        }

        LogTarget(
            target,
            "brightness-write-requested",
            $"RequestedPercent={FormatPercent(percent)};IsInternal={target.IsInternal};MonitorHandle=0x{target.MonitorHandle.ToInt64():X}");
        var isInternal = target.IsInternal || _wmiTargets.GetValueOrDefault(target.Id);
        cancellationToken.ThrowIfCancellationRequested();
        if (target.IsInternal && EmbeddedPanelBrightness.TrySet(target, percent, cancellationToken))
        {
            LogTarget(target, "brightness-write-completed", $"Protocol=WMI direct;RequestedPercent={FormatPercent(percent)};Outcome=success");
            return;
        }

        if (isInternal && TrySetWmi(target, percent, cancellationToken))
        {
            LogTarget(target, "brightness-write-completed", $"Protocol=WMI;RequestedPercent={FormatPercent(percent)};Outcome=success");
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var ddcSucceeded = false;
        try
        {
            ddcSucceeded = _ddcProvider.TrySet(
                target.MonitorHandle,
                percent,
                details => LogTarget(target, "brightness-ddc-native", details));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogTarget(
                target,
                "brightness-ddc-write-error",
                $"RequestedPercent={FormatPercent(percent)};ExceptionType={exception.GetType().FullName};HResult=0x{exception.HResult:X8};Message={exception.Message}");
        }

        LogTarget(
            target,
            "brightness-protocol-write",
            $"Protocol=DDC/CI;RequestedPercent={FormatPercent(percent)};Outcome={(ddcSucceeded ? "success" : "failure")}");
        if (ddcSucceeded)
        {
            LogTarget(target, "brightness-write-completed", $"Protocol=DDC/CI;RequestedPercent={FormatPercent(percent)};Outcome=success");
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!isInternal && TrySetWmi(target, percent, cancellationToken))
        {
            LogTarget(target, "brightness-write-completed", $"Protocol=WMI fallback;RequestedPercent={FormatPercent(percent)};Outcome=success");
            return;
        }

        LogTarget(
            target,
            "brightness-write-completed",
            $"RequestedPercent={FormatPercent(percent)};Outcome=failure;ProtocolsTried={(isInternal ? "WMI, DDC/CI" : "DDC/CI, WMI")}");
        throw new InvalidOperationException("显示器不支持硬件亮度控制，或写入亮度失败。");
    }

    private bool TrySetWmi(PhysicalDisplayTarget target, double percent, CancellationToken cancellationToken)
    {
        try
        {
            var succeeded = _wmiProvider.TrySetBrightness(
                target.WmiInstancePath,
                percent,
                out var returnDescription,
                out var targetFound,
                cancellationToken);
            LogTarget(
                target,
                "brightness-protocol-write",
                $"Protocol=WMI;RequestedPercent={FormatPercent(percent)};TargetMatched={targetFound};ReturnValue={returnDescription ?? "not-returned"};Outcome={(succeeded ? "success" : "failure")}");
            return succeeded;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogTarget(
                target,
                "brightness-wmi-write-error",
                $"RequestedPercent={FormatPercent(percent)};ExceptionType={exception.GetType().FullName};HResult=0x{exception.HResult:X8};Message={exception.Message}");
            return false;
        }
    }

    private void LogReadState(PhysicalDisplayTarget target, string protocol, double? percent, string? failure)
    {
        var state = $"{protocol}|{FormatPercent(percent ?? -1)}|{failure}";
        lock (_readDiagnosticsLock)
        {
            if (_lastReadDiagnostics.TryGetValue(target.Id, out var lastState)
                && string.Equals(lastState, state, StringComparison.Ordinal))
            {
                return;
            }

            _lastReadDiagnostics[target.Id] = state;
        }

        var details = failure is null
            ? $"Protocol={protocol};CurrentPercent={FormatPercent(percent ?? 0)};Outcome=readable"
            : $"Protocol={protocol};Outcome=unavailable;Reason={failure}";
        LogTarget(target, "brightness-read-state", details);
    }

    private void ClearMissingReadDiagnostics(IReadOnlyList<PhysicalDisplayTarget> targets)
    {
        var visibleIds = targets.Select(target => target.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var monitorId in _wmiTargets.Keys)
        {
            if (!visibleIds.Contains(monitorId))
            {
                _wmiTargets.TryRemove(monitorId, out _);
            }
        }

        lock (_readDiagnosticsLock)
        {
            foreach (var monitorId in _lastReadDiagnostics.Keys.Where(id => !visibleIds.Contains(id)).ToArray())
            {
                _lastReadDiagnostics.Remove(monitorId);
            }

            foreach (var key in _lastDdcReadDiagnostics.Keys
                .Where(key => !visibleIds.Any(id => key.StartsWith($"{id}|", StringComparison.Ordinal)))
                .ToArray())
            {
                _lastDdcReadDiagnostics.Remove(key);
            }
        }
    }

    private void LogDdcReadDiagnostic(PhysicalDisplayTarget target, string details)
    {
        var operation = details.Split(';', 2)[0];
        var key = $"{target.Id}|{operation}";
        lock (_readDiagnosticsLock)
        {
            if (_lastDdcReadDiagnostics.TryGetValue(key, out var lastDetails)
                && string.Equals(lastDetails, details, StringComparison.Ordinal))
            {
                return;
            }

            _lastDdcReadDiagnostics[key] = details;
        }

        LogTarget(target, "brightness-ddc-native", details);
    }

    private void ClearDdcReadDiagnostics(string monitorId)
    {
        lock (_readDiagnosticsLock)
        {
            foreach (var key in _lastDdcReadDiagnostics.Keys
                .Where(key => key.StartsWith($"{monitorId}|", StringComparison.Ordinal))
                .ToArray())
            {
                _lastDdcReadDiagnostics.Remove(key);
            }
        }
    }

    private void LogTarget(PhysicalDisplayTarget target, string category, string details) =>
        Log(category, details: $"Display={target.DisplayName};MonitorId={target.Id};Session={target.SessionDisplayName};{details}");

    private void Log(string category, Exception? exception = null, string? details = null)
    {
        try
        {
            if (exception is not null)
            {
                details = $"{details};ExceptionType={exception.GetType().FullName};HResult=0x{exception.HResult:X8};Exception={exception}";
            }

            _diagnostics?.Invoke(category, details);
        }
        catch
        {
            // Logging failures must not change brightness control behavior.
        }
    }

    private static string FormatPercent(double percent) =>
        percent.ToString("0.##", CultureInfo.InvariantCulture);

}
