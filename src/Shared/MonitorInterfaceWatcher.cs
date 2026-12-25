using System.Runtime.InteropServices;

namespace SoundView.Shared;

/// <summary>只监听显示器接口的接入和移除，避免把普通外设通知当成屏幕拓扑变化。</summary>
internal sealed class MonitorInterfaceWatcher : IDisposable
{
    private const uint DeviceInterfaceArrival = 0;
    private const uint DeviceInterfaceRemoval = 1;
    private readonly NotificationCallback _callback;
    private nint _registration;

    internal MonitorInterfaceWatcher(Action changed, Action<string, Exception?, string?> log)
    {
        // GUID_DEVINTERFACE_MONITOR 在同型号显示器复用原连接路径时也能通知重新识别。
        var filter = new NotificationFilter
        {
            Size = (uint)Marshal.SizeOf<NotificationFilter>(),
            InterfaceClass = new Guid("e6f07b5f-ee97-4a90-b076-33f57bf4eaa7")
        };
        _callback = (_, _, action, _, _) =>
        {
            if (action is not (DeviceInterfaceArrival or DeviceInterfaceRemoval))
            {
                return 0;
            }

            try
            {
                // 配置管理器回调在系统线程执行；changed 只应投递通知，不能在此等待硬件查询。
                changed();
            }
            catch (Exception exception)
            {
                log("monitor-interface-change", exception, null);
            }

            return 0;
        };
        var result = CM_Register_Notification(ref filter, 0, _callback, out var registration);
        if (result == 0)
        {
            _registration = registration;
        }
        else
        {
            // 注册失败时仍有 WM_DISPLAYCHANGE 和系统显示设置通知作为后备路径。
            log("monitor-interface-registration", null, $"ConfigRet={result}");
        }
    }

    public void Dispose()
    {
        var registration = Interlocked.Exchange(ref _registration, 0);
        if (registration == 0)
        {
            return;
        }

        CM_Unregister_Notification(registration);
        GC.KeepAlive(_callback);
    }

    // CM_NOTIFY_FILTER 的前四个 DWORD 后是联合体，最大成员为 WCHAR InstanceId[200]。
    // Flags、FilterType（设备接口）和 Reserved 均为零。
    [StructLayout(LayoutKind.Explicit, Size = 16 + 200 * 2)]
    private struct NotificationFilter
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(16)] public Guid InterfaceClass;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint NotificationCallback(
        nint registration, nint context, uint action, nint data, uint size);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Register_Notification(
        ref NotificationFilter filter, nint context, NotificationCallback callback, out nint registration);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Unregister_Notification(nint registration);
}
