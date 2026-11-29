using System.Runtime.InteropServices;
using System.IO;
using Microsoft.Win32;
using Windows.UI.ViewManagement;

namespace SoundView.Shared;

/// <summary>System permission is separate from whether a backdrop API accepts a target.</summary>
internal sealed record SystemBackdropPolicy(
    bool AdvancedEffectsEnabled,
    bool TransparencyEnabled,
    bool HighContrast,
    int? EnergySaverStatus,
    bool RemoteSession)
{
    internal bool NativeEffectsAllowed => Reason == "allowed";
    internal bool SnapshotFallbackAllowed => !HighContrast;

    internal string Reason => HighContrast ? "high-contrast"
        : !TransparencyEnabled ? "transparency-disabled"
        : EnergySaverStatus > 0 ? "energy-saver"
        : RemoteSession ? "remote-session"
        : !AdvancedEffectsEnabled ? "advanced-effects-disabled"
        : "allowed";

    internal static SystemBackdropPolicy Capture() => BackdropPolicyMonitor.ReadPolicy(null, null);

    // The Windows 11 energy-saver state is authoritative when available. Older
    // Windows versions publish only battery-saver notifications.
    internal static int? ResolveEnergySaverStatus(int modernStatus, int legacyStatus) =>
        modernStatus >= 0 ? modernStatus : legacyStatus >= 0 ? legacyStatus : null;

    public override string ToString() =>
        $"Reason={Reason};AdvancedEffects={AdvancedEffectsEnabled};Transparency={TransparencyEnabled};" +
        $"HighContrast={HighContrast};EnergySaver={EnergySaverStatus?.ToString() ?? "unknown"};" +
        $"RemoteSession={RemoteSession};OS={Environment.OSVersion.Version}";
}

/// <summary>
/// Retains WinRT subscriptions and the native energy notification delegate for their entire
/// lifetime. Events may arrive on a worker thread; callers coalesce them on their UI dispatcher.
/// This monitor reads system preferences and never changes them.
/// </summary>
internal sealed class BackdropPolicyMonitor : IDisposable
{
    private static readonly Guid EnergySaverGuid = new("550e8400-e29b-41d4-a716-446655440000");
    private static readonly Guid BatterySaverGuid = new("e00958c0-c213-4ace-ac77-fecced2eeea5");
    private readonly object _refreshSync = new();
    private readonly UISettings? _uiSettings;
    private readonly PowerNotificationCallback _powerCallback;
    private nint _powerRegistration;
    private nint _batteryRegistration;
    private int _energySaverStatus = -1;
    private int _batterySaverStatus = -1;
    private int _disposed;
    private SystemBackdropPolicy _current;

    internal SystemBackdropPolicy Current => Volatile.Read(ref _current);
    internal event EventHandler? Changed;

    internal BackdropPolicyMonitor()
    {
        try
        {
            _uiSettings = new UISettings();
            _uiSettings.AdvancedEffectsEnabledChanged += OnAdvancedEffectsChanged;
        }
        catch (COMException) { }

        _current = ReadPolicy(_uiSettings, null);
        _powerCallback = OnPowerNotification;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        var subscription = new PowerSubscription { Callback = _powerCallback };
        var setting = EnergySaverGuid;
        if (PowerSettingRegisterNotification(ref setting, 2, ref subscription, out var registration) == 0)
        {
            _powerRegistration = registration;
        }
        setting = BatterySaverGuid;
        if (PowerSettingRegisterNotification(ref setting, 2, ref subscription, out registration) == 0)
        {
            _batteryRegistration = registration;
        }
    }

    internal void Refresh()
    {
        bool changed;
        lock (_refreshSync)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            var energy = SystemBackdropPolicy.ResolveEnergySaverStatus(_energySaverStatus, _batterySaverStatus);
            var next = ReadPolicy(_uiSettings, energy);
            changed = next != _current;
            Volatile.Write(ref _current, next);
        }
        if (changed && Volatile.Read(ref _disposed) == 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnAdvancedEffectsChanged(UISettings sender, object args) => Refresh();
    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs args) => Refresh();
    private void OnSessionSwitch(object sender, SessionSwitchEventArgs args) => Refresh();

    private uint OnPowerNotification(nint context, uint type, nint setting)
    {
        if (Volatile.Read(ref _disposed) != 0 || type != 0x8013 || setting == nint.Zero) return 0;
        var id = Marshal.PtrToStructure<Guid>(setting);
        if ((id == EnergySaverGuid || id == BatterySaverGuid) && Marshal.ReadInt32(setting, 16) >= sizeof(int))
        {
            lock (_refreshSync)
            {
                if (id == EnergySaverGuid) _energySaverStatus = Marshal.ReadInt32(setting, 20);
                else _batterySaverStatus = Marshal.ReadInt32(setting, 20);
            }
            Refresh();
        }
        return 0;
    }

    internal static SystemBackdropPolicy ReadPolicy(UISettings? settings, int? energySaverStatus)
    {
        var transparency = true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            transparency = key?.GetValue("EnableTransparency") is not int value || value != 0;
        }
        catch (System.Security.SecurityException) { }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }

        var advancedEffects = false;
        try { advancedEffects = (settings ?? new UISettings()).AdvancedEffectsEnabled; }
        catch (COMException) { }

        var highContrast = new HighContrast { Size = (uint)Marshal.SizeOf<HighContrast>() };
        var isHighContrast = SystemParametersInfo(0x0042, highContrast.Size, ref highContrast, 0)
            && (highContrast.Flags & 1) != 0;
        if (energySaverStatus is null && GetSystemPowerStatus(out var power) && power.SystemStatusFlag != 0)
        {
            energySaverStatus = 1;
        }

        return new(advancedEffects, transparency, isHighContrast, energySaverStatus,
            GetSystemMetrics(0x1000) != 0);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        if (_uiSettings is not null) _uiSettings.AdvancedEffectsEnabledChanged -= OnAdvancedEffectsChanged;
        var registration = Interlocked.Exchange(ref _powerRegistration, nint.Zero);
        if (registration != nint.Zero) _ = PowerSettingUnregisterNotification(registration);
        registration = Interlocked.Exchange(ref _batteryRegistration, nint.Zero);
        if (registration != nint.Zero) _ = PowerSettingUnregisterNotification(registration);
        Changed = null;
        GC.KeepAlive(_powerCallback);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint PowerNotificationCallback(nint context, uint type, nint setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerSubscription
    {
        internal PowerNotificationCallback Callback;
        internal nint Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast
    {
        internal uint Size;
        internal uint Flags;
        internal nint DefaultScheme;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        internal byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        internal uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingRegisterNotification(ref Guid setting, uint flags,
        ref PowerSubscription recipient, out nint registration);
    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingUnregisterNotification(nint registration);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, ref HighContrast value, uint flags);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}
