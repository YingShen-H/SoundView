using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace SoundView.Platform.Audio;

/// <summary>
/// Owns only the COM references acquired by this reader. NAudio 2.2.1 caches its
/// SessionCollection and most wrapper Dispose methods do not release the native
/// reference, so this high-frequency reader uses the small native read surface
/// directly. Interface casts share the owning RCW and are never released twice.
/// </summary>
internal sealed class CoreAudioLevelSource : IAudioLevelSource
{
    private ILevelDeviceEnumerator? _enumerator = CreateEnumerator();

    public IReadOnlyList<string> GetDeviceIds()
    {
        Check(_enumerator!.EnumAudioEndpoints(DataFlow.Render, DeviceState.Active, out var collection));
        try
        {
            Check(collection.GetCount(out var count));
            var ids = new List<string>((int)count);
            for (uint index = 0; index < count; index++)
            {
                ILevelDevice? device = null;
                try
                {
                    Check(collection.Item(index, out device));
                    Check(device.GetId(out var id));
                    ids.Add(id);
                }
                catch (Exception exception) when (WindowsAudioLevelMeter.IsUnavailable(exception))
                {
                    // An endpoint can disappear halfway through enumeration.
                }
                finally
                {
                    Release(device);
                }
            }

            return ids;
        }
        finally
        {
            Release(collection);
        }
    }

    public IAudioLevelDevice OpenDevice(string deviceId)
    {
        Check(_enumerator!.GetDevice(deviceId, out var device));
        return new Device(device);
    }

    public void Dispose()
    {
        Release(_enumerator);
        _enumerator = null;
    }

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    private static ILevelDeviceEnumerator CreateEnumerator()
    {
        var classId = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        var interfaceId = typeof(ILevelDeviceEnumerator).GUID;
        Check(CoCreateInstance(ref classId, IntPtr.Zero, 1 /* CLSCTX_INPROC_SERVER */, ref interfaceId, out var pointer));
        try
        {
            // The MMDeviceEnumerator COM class can share an identity with NAudio's
            // typed coclass. An ordinary generic RCW created here would then make
            // NAudio's later coclass activation fail an InvalidCastException. Keep
            // this reader's wrapper outside that global RCW identity cache.
            return (ILevelDeviceEnumerator)Marshal.GetUniqueObjectForIUnknown(pointer);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(ref Guid classId, IntPtr outer, uint context, ref Guid interfaceId, out IntPtr instance);

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            // Only release our acquisition, never FinalReleaseComObject: another
            // client in this process may legitimately own the same COM identity.
            Marshal.ReleaseComObject(value);
        }
    }

    private sealed class Device : IAudioLevelDevice
    {
        private ILevelDevice? _device;
        private ILevelMeter? _meter;
        private ILevelEndpointVolume? _volume;
        private ILevelSessionManager? _manager;

        public Device(ILevelDevice device)
        {
            _device = device;
            try
            {
                _meter = Activate<ILevelMeter>(device);
                _volume = Activate<ILevelEndpointVolume>(device);
                _manager = Activate<ILevelSessionManager>(device);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public AudioDeviceLevel Read()
        {
            Check(_device!.GetState(out var state));
            if (state != DeviceState.Active)
            {
                throw new InvalidOperationException("The audio endpoint is no longer active.");
            }

            Check(_volume!.GetMute(out var muted));
            Check(_volume.GetMasterVolumeLevelScalar(out var volume));
            if (muted || volume <= 0f)
            {
                return new AudioDeviceLevel(0f, true);
            }

            // Endpoint peaks are measured before endpoint attenuation. Explicit
            // mute/zero checks prevent a silent device from displaying activity.
            Check(_meter!.GetPeakValue(out var peak));
            return new AudioDeviceLevel(peak, false);
        }

        public IReadOnlyList<IAudioLevelSession> OpenSessions()
        {
            // Acquire a fresh enumerator each catalog pass. Reusing the cached
            // NAudio SessionCollection would permanently miss later sessions.
            Check(_manager!.GetSessionEnumerator(out var enumerator));
            var sessions = new List<IAudioLevelSession>();
            try
            {
                Check(enumerator.GetCount(out var count));
                for (var index = 0; index < count; index++)
                {
                    IAudioSessionControl? control = null;
                    try
                    {
                        Check(enumerator.GetSession(index, out control));
                        var control2 = (IAudioSessionControl2)control;
                        Check(control2.GetState(out var state));
                        if (state == AudioSessionState.AudioSessionStateExpired || control2.IsSystemSoundsSession() == 0)
                        {
                            continue;
                        }

                        Check(control2.GetProcessId(out var processId));
                        if (processId == 0)
                        {
                            continue;
                        }

                        using var process = Process.GetProcessById(checked((int)processId));
                        var appId = WindowsAudioLevelMeter.GetAppId(process.ProcessName);
                        if (appId is null)
                        {
                            continue;
                        }

                        Check(control2.GetSessionInstanceIdentifier(out var instanceId));
                        sessions.Add(new Session(control2, instanceId, appId));
                        control = null; // Ownership transferred to Session.
                    }
                    catch (Exception exception) when (WindowsAudioLevelMeter.IsUnavailable(exception))
                    {
                        // Stale/protected sessions must not hide the other apps.
                    }
                    finally
                    {
                        Release(control);
                    }
                }

                return sessions;
            }
            catch
            {
                foreach (var session in sessions)
                {
                    session.Dispose();
                }

                throw;
            }
            finally
            {
                Release(enumerator);
            }
        }

        public void Dispose()
        {
            Release(_manager);
            _manager = null;
            Release(_volume);
            _volume = null;
            Release(_meter);
            _meter = null;
            Release(_device);
            _device = null;
        }

        private static T Activate<T>(ILevelDevice device)
        {
            var id = typeof(T).GUID;
            Check(device.Activate(ref id, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var activated));
            try
            {
                return (T)activated;
            }
            catch
            {
                Release(activated);
                throw;
            }
        }
    }

    private sealed class Session : IAudioLevelSession
    {
        private IAudioSessionControl2? _control;
        private ILevelMeter? _meter;
        private ILevelSessionVolume? _volume;

        public Session(IAudioSessionControl2 control, string instanceId, string appId)
        {
            // These are interface aliases of one acquisition from GetSession.
            // The caller still owns that acquisition if either cast fails.
            _meter = (ILevelMeter)control;
            _volume = (ILevelSessionVolume)control;
            _control = control;
            InstanceId = instanceId;
            AppId = appId;
        }

        public string InstanceId { get; }

        public string AppId { get; }

        public float ReadPeak()
        {
            Check(_control!.GetState(out var state));
            if (state == AudioSessionState.AudioSessionStateExpired)
            {
                throw new InvalidOperationException("The audio session has expired.");
            }

            if (state != AudioSessionState.AudioSessionStateActive)
            {
                return 0f;
            }

            Check(_volume!.GetMute(out var muted));
            Check(_volume.GetMasterVolume(out var volume));
            if (muted || volume <= 0f)
            {
                return 0f;
            }

            Check(_meter!.GetPeakValue(out var peak));
            return peak;
        }

        public void Dispose()
        {
            _meter = null;
            _volume = null;
            Release(_control);
            _control = null;
        }
    }

    // The unused members preserve native vtable slots. Only getter methods are
    // called; no callbacks, captures, routing changes or volume writes occur.
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILevelDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(DataFlow flow, DeviceState state, out ILevelDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(DataFlow flow, Role role, out ILevelDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out ILevelDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILevelDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out ILevelDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILevelDevice
    {
        [PreserveSig] int Activate(ref Guid id, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(uint access, out IntPtr store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out DeviceState state);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILevelMeter
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILevelSessionManager
    {
        [PreserveSig] int GetAudioSessionControl(ref Guid id, uint flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(ref Guid id, uint flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out ILevelSessionEnumerator enumerator);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILevelSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl control);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILevelSessionVolume
    {
        [PreserveSig] int SetMasterVolume(float volume, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float volume);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILevelEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr callback);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr callback);
        [PreserveSig] int GetChannelCount(out uint channels);
        [PreserveSig] int SetMasterVolumeLevel(float level, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float level, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float level);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
