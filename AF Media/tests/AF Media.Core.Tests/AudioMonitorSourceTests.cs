using AFMedia.Services;
using System.Runtime.InteropServices;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class AudioMonitorSourceTests
{
    [TestMethod]
    public void SpectrumIsClearedWhenNoMediaSourceIsSelected()
    {
        using var monitor = new AudioMonitorService();
        monitor.SetTargetProcessId(null);
        var bands = Enumerable.Repeat(1f, AudioMonitorService.BandCount).ToArray();

        var captureReady = monitor.GetSpectrum(bands);

        Assert.IsFalse(captureReady);
        Assert.IsTrue(bands.All(value => value == 0));
    }

    [TestMethod]
    public void MissingSourceProcessCanBeRetriedAfterBackoff()
    {
        Assert.IsTrue(ShouldRetrySourceResolution(
            processId: null,
            processIsAlive: false,
            nowTick: 2_000,
            retryAfterTick: 1_000));
    }

    [TestMethod]
    public void LiveSourceProcessIsNotRepeatedlyResolved()
    {
        Assert.IsFalse(ShouldRetrySourceResolution(
            processId: 123,
            processIsAlive: true,
            nowTick: 2_000,
            retryAfterTick: 1_000));
    }

    [TestMethod]
    public void ExitedSourceProcessCanBeResolvedAgainAfterBackoff()
    {
        Assert.IsTrue(ShouldRetrySourceResolution(
            processId: 123,
            processIsAlive: false,
            nowTick: 2_000,
            retryAfterTick: 1_000));
    }

    [TestMethod]
    public void RecreatedMonitorServiceRebindsUnchangedMediaSource()
    {
        Assert.IsTrue(SpectrumSourceResolutionPolicy.ShouldResolveSource(
            sourceChanged: false,
            monitorServiceRecreated: true));
        Assert.IsFalse(SpectrumSourceResolutionPolicy.ShouldResolveSource(
            sourceChanged: false,
            monitorServiceRecreated: false));
    }

    [TestMethod]
    public void SourceResolutionDoesNotStartAgainWhileAnEarlierRequestIsRunning()
    {
        Assert.IsFalse(SpectrumSourceResolutionPolicy.ShouldStartResolution(
            resolutionInProgress: true,
            nowTick: 2_000,
            retryAfterTick: 1_000));
        Assert.IsTrue(SpectrumSourceResolutionPolicy.ShouldStartResolution(
            resolutionInProgress: false,
            nowTick: 2_000,
            retryAfterTick: 1_000));
    }

    [TestMethod]
    public void ProcessLoopbackActivationCallbackExposesItsRequestedComInterface()
    {
        var handlerType = typeof(AudioMonitorService).GetNestedType(
            "ProcessLoopbackActivationHandler",
            System.Reflection.BindingFlags.Public);
        Assert.IsNotNull(handlerType);
        var callbackInterface = handlerType!.GetInterfaces().Single(type =>
            type.Name == "IActivateAudioInterfaceCompletionHandler");
        var handler = Activator.CreateInstance(handlerType, nonPublic: true);
        Assert.IsNotNull(handler);

        nint unknown = nint.Zero;
        nint callback = nint.Zero;
        try
        {
            unknown = Marshal.GetIUnknownForObject(handler!);
            var interfaceId = callbackInterface.GUID;
            var result = Marshal.QueryInterface(unknown, in interfaceId, out callback);

            Assert.AreEqual(0, result);
            Assert.AreNotEqual(nint.Zero, callback);
        }
        finally
        {
            if (callback != nint.Zero)
            {
                Marshal.Release(callback);
            }

            if (unknown != nint.Zero)
            {
                Marshal.Release(unknown);
            }
        }
    }

    [TestMethod]
    public void ProcessLoopbackActivationHandlerAndAgileMarkerArePublicComVisibleTypes()
    {
        var serviceType = typeof(AudioMonitorService);
        var handlerType = serviceType.GetNestedType(
            "ProcessLoopbackActivationHandler",
            System.Reflection.BindingFlags.Public);
        var agileInterface = serviceType.GetNestedType(
            "IAgileObject",
            System.Reflection.BindingFlags.Public);

        Assert.IsNotNull(handlerType, "The activation handler must be a public nested COM type.");
        Assert.IsNotNull(agileInterface, "The agility marker must be a public nested COM interface.");
        Assert.IsTrue(handlerType!.IsDefined(typeof(ComVisibleAttribute), inherit: false));
        Assert.IsTrue(agileInterface!.IsDefined(typeof(ComVisibleAttribute), inherit: false));
        Assert.IsTrue(handlerType.GetInterfaces().Contains(agileInterface));

        var handler = Activator.CreateInstance(handlerType, nonPublic: true);
        Assert.IsNotNull(handler);
        nint unknown = nint.Zero;
        nint agile = nint.Zero;
        try
        {
            unknown = Marshal.GetIUnknownForObject(handler!);
            var interfaceId = agileInterface.GUID;
            var result = Marshal.QueryInterface(unknown, in interfaceId, out agile);

            Assert.AreEqual(0, result);
            Assert.AreNotEqual(nint.Zero, agile);
        }
        finally
        {
            if (agile != nint.Zero)
            {
                Marshal.Release(agile);
            }

            if (unknown != nint.Zero)
            {
                Marshal.Release(unknown);
            }
        }
    }

    [TestMethod]
    public void AudioCaptureWorkRunsOnAnMtaThread()
    {
        var workerType = typeof(AudioMonitorService).Assembly.GetType(
            "AFMedia.Services.MtaCaptureWorker");
        Assert.IsNotNull(workerType, "Audio capture needs a persistent MTA worker.");

        var worker = Activator.CreateInstance(
            workerType!,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            binder: null,
            args: ["AF Media test capture worker"],
            culture: null);
        Assert.IsNotNull(worker);

        try
        {
            var invokeMethod = workerType.GetMethods(
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)
                .Single(method => method.Name == "Invoke" && method.IsGenericMethodDefinition)
                .MakeGenericMethod(typeof(ApartmentState));
            var getApartmentState = new Func<ApartmentState>(
                () => Thread.CurrentThread.GetApartmentState());
            var workerApartment = (ApartmentState)invokeMethod.Invoke(
                worker,
                [getApartmentState])!;

            Assert.AreEqual(ApartmentState.MTA, workerApartment);
        }
        finally
        {
            ((IDisposable)worker!).Dispose();
        }
    }

    [TestMethod]
    public void AudioCaptureActionsRunOnAnMtaThread()
    {
        var workerType = typeof(AudioMonitorService).Assembly.GetType(
            "AFMedia.Services.MtaCaptureWorker");
        Assert.IsNotNull(workerType, "Audio capture needs a persistent MTA worker.");

        var worker = Activator.CreateInstance(
            workerType!,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
            binder: null,
            args: ["AF Media test capture action worker"],
            culture: null);
        Assert.IsNotNull(worker);

        try
        {
            var invokeMethod = workerType.GetMethod(
                "Invoke",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public,
                binder: null,
                types: [typeof(Action)],
                modifiers: null);
            Assert.IsNotNull(invokeMethod, "The worker must support synchronous actions.");

            var apartment = ApartmentState.Unknown;
            invokeMethod!.Invoke(worker, [new Action(() => apartment = Thread.CurrentThread.GetApartmentState())]);

            Assert.AreEqual(ApartmentState.MTA, apartment);
        }
        finally
        {
            ((IDisposable)worker!).Dispose();
        }
    }

    [TestMethod]
    public void ProcessLoopbackUsesSupportedPcmFormatInsteadOfQueryingMixFormat()
    {
        var formatMethod = typeof(AudioMonitorService).GetMethod(
            "CreateProcessLoopbackWaveFormat",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.IsNotNull(formatMethod, "Process loopback must provide an explicit supported format.");

        var format = formatMethod!.Invoke(null, null);
        Assert.IsNotNull(format);
        var formatType = format.GetType();
        ushort ReadUInt16(string name) => (ushort)formatType.GetField(
            name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(format)!;
        uint ReadUInt32(string name) => (uint)formatType.GetField(
            name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(format)!;

        Assert.AreEqual((ushort)1, ReadUInt16("FormatTag"));
        Assert.AreEqual((ushort)2, ReadUInt16("Channels"));
        Assert.AreEqual(44_100u, ReadUInt32("SamplesPerSecond"));
        Assert.AreEqual(176_400u, ReadUInt32("AverageBytesPerSecond"));
        Assert.AreEqual((ushort)4, ReadUInt16("BlockAlign"));
        Assert.AreEqual((ushort)16, ReadUInt16("BitsPerSample"));
        Assert.AreEqual((ushort)0, ReadUInt16("ExtraSize"));
    }

    [TestMethod]
    public void ProcessLoopbackPropVariantBlobHeaderMatchesNativeLayout()
    {
        var headerType = typeof(AudioMonitorService).GetNestedType(
            "PropVariantBlobHeader",
            System.Reflection.BindingFlags.NonPublic);
        Assert.IsNotNull(headerType);

        Assert.AreEqual(IntPtr.Size == 8 ? 24 : 16, Marshal.SizeOf(headerType!));
        Assert.AreEqual(8, Marshal.OffsetOf(headerType!, "BlobSize").ToInt32());
        Assert.AreEqual(IntPtr.Size == 8 ? 16 : 12, Marshal.OffsetOf(headerType!, "BlobData").ToInt32());
    }

    private static bool ShouldRetrySourceResolution(
        uint? processId,
        bool processIsAlive,
        long nowTick,
        long retryAfterTick)
    {
        return SpectrumSourceResolutionPolicy.ShouldRetry(
            processId,
            processIsAlive,
            nowTick,
            retryAfterTick);
    }
}
