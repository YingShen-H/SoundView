using System.Runtime.InteropServices;

namespace SoundView.Platform.Audio;

internal interface IAudioPolicyConfig
{
    void SetPersistedDefaultAudioEndpoint(uint processId, string? endpointId);

    void SetDefaultEndpoint(string endpointId, AudioPolicyRole role);
}

internal sealed class WindowsAudioPolicyConfig : IAudioPolicyConfig
{
    private const string ActivationClass = "Windows.Media.Internal.AudioPolicyConfig";
    private const int SetPersistedDefaultAudioEndpointSlot = 25;
    private static readonly Guid Windows11InterfaceId = new("ab3d4648-e242-459f-b02f-541c70306324");
    private static readonly Guid DownlevelInterfaceId = new("2a59116d-6c4f-45e0-a74f-707e3fef9258");

    public void SetPersistedDefaultAudioEndpoint(uint processId, string? endpointId)
    {
        var shouldUninitialize = InitializeWindowsRuntime();
        try
        {
            var interfaceId = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
                ? Windows11InterfaceId
                : DownlevelInterfaceId;
            using var activationClass = HString.Create(ActivationClass);
            var result = NativeMethods.RoGetActivationFactory(
                activationClass.Value,
                ref interfaceId,
                out var factoryPointer);
            Marshal.ThrowExceptionForHR(result);

            try
            {
                using var deviceId = HString.Create(AudioPolicyConfigDeviceId.Create(endpointId));
                SetForRoles(factoryPointer, processId, deviceId.Value);
            }
            finally
            {
                Marshal.Release(factoryPointer);
            }
        }
        finally
        {
            if (shouldUninitialize)
            {
                NativeMethods.RoUninitialize();
            }
        }
    }

    public void SetDefaultEndpoint(string endpointId, AudioPolicyRole role)
    {
        using var policyConfig = new PolicyConfigClientHandle();
        policyConfig.SetDefaultEndpoint(endpointId, role);
    }

    private static bool InitializeWindowsRuntime()
    {
        var result = NativeMethods.RoInitialize(RoInitializationType.Multithreaded);
        const int RpcChangedMode = unchecked((int)0x80010106);
        if (result < 0 && result != RpcChangedMode)
        {
            Marshal.ThrowExceptionForHR(result);
        }

        return result >= 0;
    }

    private static void SetForRoles(IntPtr factory, uint processId, IntPtr deviceId)
    {
        // IInspectable contributes six slots; the policy interface has nineteen methods before this one.
        var vtable = Marshal.ReadIntPtr(factory);
        var method = Marshal.ReadIntPtr(
            vtable,
            SetPersistedDefaultAudioEndpointSlot * IntPtr.Size);
        var setEndpoint = Marshal.GetDelegateForFunctionPointer<SetEndpointDelegate>(method);

        Marshal.ThrowExceptionForHR(setEndpoint(
            factory,
            processId,
            AudioPolicyDataFlow.Render,
            AudioPolicyRole.Multimedia,
            deviceId));
        Marshal.ThrowExceptionForHR(setEndpoint(
            factory,
            processId,
            AudioPolicyDataFlow.Render,
            AudioPolicyRole.Console,
            deviceId));
    }

    private delegate int SetEndpointDelegate(
        IntPtr factory,
        uint processId,
        AudioPolicyDataFlow flow,
        AudioPolicyRole role,
        IntPtr deviceId);

    private sealed class HString : IDisposable
    {
        private HString(IntPtr value)
        {
            Value = value;
        }

        public IntPtr Value { get; }

        public static HString Create(string? value)
        {
            if (value is null)
            {
                return new HString(IntPtr.Zero);
            }

            var result = NativeMethods.WindowsCreateString(value, (uint)value.Length, out var handle);
            Marshal.ThrowExceptionForHR(result);
            return new HString(handle);
        }

        public void Dispose()
        {
            if (Value != IntPtr.Zero)
            {
                NativeMethods.WindowsDeleteString(Value);
            }
        }
    }
}

internal sealed class PolicyConfigClientHandle : IDisposable
{
    private readonly IPolicyConfig _policyConfig;

    public PolicyConfigClientHandle()
    {
        _policyConfig = (IPolicyConfig)(object)new PolicyConfigClient();
    }

    public void SetDefaultEndpoint(string endpointId, AudioPolicyRole role)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
        {
            throw new ArgumentException("An output endpoint is required.", nameof(endpointId));
        }

        // IPolicyConfig.SetDefaultEndpoint expects the raw MMDevice endpoint ID.
        var result = _policyConfig.SetDefaultEndpoint(endpointId, role);
        Marshal.ThrowExceptionForHR(result);
    }

    public void Dispose()
    {
        if (Marshal.IsComObject(_policyConfig))
        {
            Marshal.ReleaseComObject(_policyConfig);
        }
    }
}

[ComImport]
[Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
internal sealed class PolicyConfigClient
{
}

[ComImport]
[Guid("f8679f50-850a-41cf-9c72-430f290290c8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    int GetMixFormat(IntPtr deviceId, out IntPtr format);

    int GetDeviceFormat(IntPtr deviceId, int defaultFormat, out IntPtr format);

    int ResetDeviceFormat(IntPtr deviceId);

    int SetDeviceFormat(IntPtr deviceId, IntPtr format, IntPtr mixFormat);

    int GetProcessingPeriod(IntPtr deviceId, int reserved, out long defaultPeriod, out long minimumPeriod);

    int SetProcessingPeriod(IntPtr deviceId, IntPtr period);

    int GetShareMode(IntPtr deviceId, out IntPtr mode);

    int SetShareMode(IntPtr deviceId, IntPtr mode);

    int GetPropertyValue(IntPtr deviceId, IntPtr propertyKey, out IntPtr value);

    int SetPropertyValue(IntPtr deviceId, IntPtr propertyKey, IntPtr value);

    int SetDefaultEndpoint(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
        AudioPolicyRole role);

    int SetEndpointVisibility(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceId,
        [MarshalAs(UnmanagedType.Bool)] bool visible);
}

internal static class AudioPolicyConfigDeviceId
{
    private const string RenderEndpointClassId = "{e6327cad-dcec-4949-ae8a-991e976a79d2}";

    public static string? Create(string? endpointId)
    {
        return string.IsNullOrWhiteSpace(endpointId)
            ? null
            : $@"\\?\SWD#MMDEVAPI#{endpointId}#{RenderEndpointClassId}";
    }
}

internal enum AudioPolicyDataFlow
{
    Render = 0,
}

internal enum AudioPolicyRole
{
    Console = 0,
    Multimedia = 1,
    Communications = 2,
}

internal enum RoInitializationType : uint
{
    Multithreaded = 1,
}

internal static class NativeMethods
{
    [DllImport("combase.dll")]
    internal static extern int RoInitialize(RoInitializationType initializationType);

    [DllImport("combase.dll")]
    internal static extern void RoUninitialize();

    [DllImport("combase.dll")]
    internal static extern int RoGetActivationFactory(
        IntPtr activatableClassId,
        ref Guid interfaceId,
        out IntPtr factory);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    internal static extern int WindowsCreateString(
        string sourceString,
        uint length,
        out IntPtr value);

    [DllImport("combase.dll")]
    internal static extern int WindowsDeleteString(IntPtr value);
}
