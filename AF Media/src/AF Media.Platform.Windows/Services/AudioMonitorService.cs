using System.Buffers.Binary;
using System.Runtime.InteropServices;
using AFMedia.Models;
using AFMedia.Components.BuiltIn.Audio;

namespace AFMedia.Services;

/// <summary>
/// 通过 Windows 进程级 WASAPI 回环采集指定媒体来源，并以复用缓冲区计算 FFT 频谱。
/// Captures the selected media source with Windows process loopback and computes FFT bands with reused buffers.
/// </summary>
public sealed class AudioMonitorService : IDisposable
{
    public const int BandCount = SpectrumSettings.MaximumBandCount;

    private const int FftSize = 512;
    private const int SampleRingSize = 4096;
    private const int InitialPacketBufferSize = 64 * 1024;
    private const int InitialCaptureRetryMilliseconds = 100;
    private const int SecondCaptureRetryMilliseconds = 500;
    private const int ThirdCaptureRetryMilliseconds = 1_000;
    private const int MaximumCaptureRetryMilliseconds = 3_000;
    private const int NoPacketTimeoutMilliseconds = 180;
    private const int PropVariantBlobType = 0x0041;
    private const string ProcessLoopbackDevicePath = "VAD\\Process_Loopback";
    private const int ProcessLoopbackActivationType = 1;
    private const int IncludeTargetProcessTree = 0;
    // audioclient.h / mmreg.h：WASAPI 回环、静音包和 WAVE 格式常量。
    // audioclient.h / mmreg.h: WASAPI loopback, silent-buffer, and WAVE constants.
    private const uint AudioClientStreamFlagsLoopback = 0x00020000;
    private const uint AudioClientStreamFlagsAutoConvertPcm = 0x80000000;
    private const uint AudioCaptureBufferFlagsSilent = 0x00000002;
    private const ushort WaveFormatPcm = 0x0001;
    private const ushort WaveFormatIeeeFloat = 0x0003;
    private const ushort WaveFormatExtensibleTag = 0xFFFE;
    private const ushort ProcessLoopbackChannels = 2;
    private const uint ProcessLoopbackSampleRate = 44_100;
    private const ushort ProcessLoopbackBitsPerSample = 16;
    private readonly MtaCaptureWorker _captureWorker = new("AF Media Audio Capture");

    private static readonly Guid AudioClientId =
        new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    private static readonly Guid AudioCaptureClientId =
        new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
    private static readonly Guid PcmSubFormat =
        new("00000001-0000-0010-8000-00AA00389B71");
    private static readonly Guid FloatSubFormat =
        new("00000003-0000-0010-8000-00AA00389B71");
    private readonly float[] _sampleRing = new float[SampleRingSize];
    private readonly double[] _fftReal = new double[FftSize];
    private readonly double[] _fftImaginary = new double[FftSize];
    private readonly double[] _fftWindow = CreateFftWindow();
    private readonly int[] _bandBinEdges = new int[BandCount + 1];
    private byte[] _packetBuffer = new byte[InitialPacketBufferSize];
    // 这些 COM 对象跨采样复用；切换媒体进程或 Dispose 时必须按依赖逆序释放。
    // These COM objects span samples and must be released in reverse dependency order.
    private IAudioClient? _audioClient;
    private IAudioCaptureClient? _captureClient;
    private Task<IAudioClient>? _processLoopbackActivationTask;
    private uint? _targetProcessId;
    private uint? _activationProcessId;
    private uint? _captureProcessId;
    private int _sampleWriteIndex;
    private int _sampleCount;
    private int _sampleRate;
    private int _channelCount;
    private int _blockAlign;
    private int _bitsPerSample;
    private ushort _formatTag;
    private long _lastPacketTick;
    private long _nextCaptureAttemptTick;
    private int _captureFailureCount;
    private string? _lastCaptureFailure;
    private bool _disposed;
    private int _disposeStarted;

    public void SetTargetProcessId(uint? processId)
    {
        if (processId == 0)
        {
            processId = null;
        }

        if (Volatile.Read(ref _disposeStarted) != 0)
        {
            return;
        }

        _captureWorker.Invoke(() =>
        {
            if (_disposed || _targetProcessId == processId)
            {
                return;
            }

            _targetProcessId = processId;
            ReleaseCapture();
            ReleasePendingActivation();
            _captureFailureCount = 0;
            _nextCaptureAttemptTick = 0;
            _lastCaptureFailure = null;
            DiagnosticsLogService.Write(
                "audio-spectrum-source",
                details: processId is null ? "ProcessId=none" : $"ProcessId={processId}");
        });
    }

    public bool GetSpectrum(float[] bands)
    {
        if (bands.Length < BandCount)
        {
            throw new ArgumentException($"At least {BandCount} bands are required.", nameof(bands));
        }

        if (Volatile.Read(ref _disposeStarted) != 0)
        {
            Array.Clear(bands, 0, BandCount);
            return false;
        }

        return _captureWorker.Invoke(() => GetSpectrumOnWorker(bands));
    }

    private bool GetSpectrumOnWorker(float[] bands)
    {
        if (_disposed || _targetProcessId is null || !EnsureCapture())
        {
            Array.Clear(bands, 0, BandCount);
            return false;
        }

        try
        {
            DrainCapturePackets();
            if (Environment.TickCount64 - _lastPacketTick > NoPacketTimeoutMilliseconds)
            {
                // Process loopback may stop sending packets while the selected player
                // is paused or silent. Drop stale samples without restarting capture.
                ClearSampleBuffer();
            }

            if (_sampleCount < FftSize)
            {
                Array.Clear(bands, 0, BandCount);
                return true;
            }

            CalculateSpectrum(bands);
            return true;
        }
        catch (Exception exception)
        {
            ReportCaptureFailure("capture-packets", exception.HResult, exception);
            ReleaseCaptureAndScheduleRetry();
            Array.Clear(bands, 0, BandCount);
            return false;
        }
    }

    public void ResetAfterEnvironmentChange()
    {
        if (Volatile.Read(ref _disposeStarted) != 0)
        {
            return;
        }

        _captureWorker.Invoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            ReleaseCapture();
            _captureFailureCount = 0;
            _nextCaptureAttemptTick = 0;
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }

        try
        {
            _captureWorker.Invoke(() =>
            {
                // Stop must precede COM release while the audio engine may still be active.
                _disposed = true;
                ReleaseCapture();
                ReleasePendingActivation();
            });
        }
        finally
        {
            _captureWorker.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    private bool EnsureCapture()
    {
        var targetProcessId = _targetProcessId;
        if (targetProcessId is null)
        {
            ReleaseCapture();
            return false;
        }

        if (_captureClient is not null && _captureProcessId == targetProcessId)
        {
            return true;
        }

        if (_captureClient is not null)
        {
            ReleaseCapture();
        }

        if (_processLoopbackActivationTask is null)
        {
            if (Environment.TickCount64 < _nextCaptureAttemptTick)
            {
                return false;
            }

            _activationProcessId = targetProcessId;
            _processLoopbackActivationTask = ActivateProcessLoopbackAsync(targetProcessId.Value);
            return false;
        }

        if (!_processLoopbackActivationTask.IsCompleted)
        {
            return false;
        }

        var activationTask = _processLoopbackActivationTask;
        _processLoopbackActivationTask = null;
        IAudioClient? activatedClient = null;
        try
        {
            activatedClient = activationTask.GetAwaiter().GetResult();
            if (_disposed || _activationProcessId != _targetProcessId)
            {
                ReleaseComObject(ref activatedClient);
                return false;
            }

            _audioClient = activatedClient;
            activatedClient = null;
            if (!InitializeProcessLoopbackCapture())
            {
                return FailCaptureInitialization();
            }

            _captureProcessId = targetProcessId;
            _captureFailureCount = 0;
            _nextCaptureAttemptTick = 0;
            _lastCaptureFailure = null;
            return true;
        }
        catch (Exception exception)
        {
            ReportCaptureFailure("activate-process-loopback", exception: exception);
            return FailCaptureInitialization();
        }
        finally
        {
            ReleaseComObject(ref activatedClient);
        }
    }

    private bool InitializeProcessLoopbackCapture()
    {
        nint formatPointer = nint.Zero;
        try
        {
            formatPointer = Marshal.AllocCoTaskMem(Marshal.SizeOf<WaveFormatEx>());
            Marshal.StructureToPtr(CreateProcessLoopbackWaveFormat(), formatPointer, false);
            if (!ReadMixFormat(formatPointer))
            {
                ReportCaptureFailure("process-loopback-format");
                return false;
            }

            var sessionId = Guid.Empty;
            var result = _audioClient!.Initialize(
                AudioClientShareMode.Shared,
                AudioClientStreamFlagsLoopback | AudioClientStreamFlagsAutoConvertPcm,
                1_000_000,
                0,
                formatPointer,
                ref sessionId);
            if (result < 0)
            {
                ReportCaptureFailure("initialize-process-loopback", result);
                return false;
            }

            var captureClientId = AudioCaptureClientId;
            result = _audioClient.GetService(ref captureClientId, out var captureObject);
            if (result < 0 || captureObject is not IAudioCaptureClient captureClient)
            {
                ReportCaptureFailure("process-loopback-capture-client", result);
                return false;
            }

            _captureClient = captureClient;
            result = _audioClient.Start();
            if (result < 0)
            {
                ReportCaptureFailure("start-process-loopback", result);
                return false;
            }

            ClearSampleBuffer();
            _lastPacketTick = Environment.TickCount64;
            return true;
        }
        finally
        {
            if (formatPointer != nint.Zero)
            {
                Marshal.FreeCoTaskMem(formatPointer);
            }
        }
    }

    private static WaveFormatEx CreateProcessLoopbackWaveFormat()
    {
        var blockAlign = checked((ushort)(ProcessLoopbackChannels * ProcessLoopbackBitsPerSample / 8));
        return new WaveFormatEx
        {
            FormatTag = WaveFormatPcm,
            Channels = ProcessLoopbackChannels,
            SamplesPerSecond = ProcessLoopbackSampleRate,
            AverageBytesPerSecond = checked(ProcessLoopbackSampleRate * blockAlign),
            BlockAlign = blockAlign,
            BitsPerSample = ProcessLoopbackBitsPerSample,
            ExtraSize = 0
        };
    }

    private void ReleasePendingActivation()
    {
        var pendingActivation = _processLoopbackActivationTask;
        _processLoopbackActivationTask = null;
        _activationProcessId = null;
        if (pendingActivation is null)
        {
            return;
        }

        _ = pendingActivation.ContinueWith(
            task =>
            {
                if (task.Status == TaskStatus.RanToCompletion)
                {
                    var audioClient = task.Result;
                    try
                    {
                        ReleaseComObject(ref audioClient);
                    }
                    catch (Exception exception)
                    {
                        DiagnosticsLogService.Write("audio-spectrum-activation-release", exception);
                    }
                }
                else if (task.IsFaulted)
                {
                    _ = task.Exception;
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static async Task<IAudioClient> ActivateProcessLoopbackAsync(uint processId)
    {
        var parameters = new AudioClientActivationParameters
        {
            ActivationType = ProcessLoopbackActivationType,
            ProcessLoopback = new AudioClientProcessLoopbackParameters
            {
                TargetProcessId = processId,
                ProcessLoopbackMode = IncludeTargetProcessTree
            }
        };
        var parameterSize = Marshal.SizeOf<AudioClientActivationParameters>();
        var parameterPointer = Marshal.AllocCoTaskMem(parameterSize);
        var activationPointer = Marshal.AllocCoTaskMem(Marshal.SizeOf<PropVariantBlobHeader>());
        var handler = new ProcessLoopbackActivationHandler();
        nint handlerUnknown = nint.Zero;
        nint handlerInterface = nint.Zero;
        nint operation = nint.Zero;
        try
        {
            Marshal.StructureToPtr(parameters, parameterPointer, false);
            Marshal.StructureToPtr(
                new PropVariantBlobHeader
                {
                    VariantType = PropVariantBlobType,
                    BlobSize = checked((uint)parameterSize),
                    BlobData = parameterPointer
                },
                activationPointer,
                false);

            // Hand native code the exact callback IID pointer. This avoids relying on
            // implicit CCW interface selection for a callback that exposes multiple IIDs.
            handlerUnknown = Marshal.GetIUnknownForObject(handler);
            var handlerInterfaceId = typeof(IActivateAudioInterfaceCompletionHandler).GUID;
            var queryResult = Marshal.QueryInterface(
                handlerUnknown,
                in handlerInterfaceId,
                out handlerInterface);
            if (queryResult < 0)
            {
                Marshal.ThrowExceptionForHR(queryResult);
            }

            var audioClientId = AudioClientId;
            var result = ActivateAudioInterfaceAsyncNative(
                ProcessLoopbackDevicePath,
                ref audioClientId,
                activationPointer,
                handlerInterface,
                out operation);
            if (result < 0)
            {
                Marshal.ThrowExceptionForHR(result);
            }

            return (IAudioClient)await handler.ActivatedClientTask.ConfigureAwait(false);
        }
        finally
        {
            if (operation != nint.Zero)
            {
                Marshal.Release(operation);
            }

            if (handlerInterface != nint.Zero)
            {
                Marshal.Release(handlerInterface);
            }

            if (handlerUnknown != nint.Zero)
            {
                Marshal.Release(handlerUnknown);
            }

            Marshal.FreeCoTaskMem(activationPointer);
            Marshal.FreeCoTaskMem(parameterPointer);
            GC.KeepAlive(handler);
        }
    }

    private bool FailCaptureInitialization()
    {
        ReleaseCaptureAndScheduleRetry();
        return false;
    }

    private void ReportCaptureFailure(string stage, int result = 0, Exception? exception = null)
    {
        var failure = $"{stage}:0x{result:X8}:{exception?.GetType().Name}";
        if (_lastCaptureFailure == failure)
        {
            return;
        }

        _lastCaptureFailure = failure;
        DiagnosticsLogService.Write("audio-spectrum-capture", exception, failure);
    }

    private void ReleaseCaptureAndScheduleRetry()
    {
        ReleaseCapture();
        _captureFailureCount = Math.Min(_captureFailureCount + 1, 4);
        var retryMilliseconds = _captureFailureCount switch
        {
            1 => InitialCaptureRetryMilliseconds,
            2 => SecondCaptureRetryMilliseconds,
            3 => ThirdCaptureRetryMilliseconds,
            _ => MaximumCaptureRetryMilliseconds
        };
        _nextCaptureAttemptTick = Environment.TickCount64 + retryMilliseconds;
    }

    private bool ReadMixFormat(nint formatPointer)
    {
        var format = Marshal.PtrToStructure<WaveFormatEx>(formatPointer);
        _sampleRate = checked((int)format.SamplesPerSecond);
        _channelCount = format.Channels;
        _blockAlign = format.BlockAlign;
        _bitsPerSample = format.BitsPerSample;
        _formatTag = format.FormatTag;

        if (_formatTag == WaveFormatExtensibleTag && format.ExtraSize >= 22)
        {
            var extensible = Marshal.PtrToStructure<WaveFormatExtensible>(formatPointer);
            _formatTag = extensible.SubFormat == FloatSubFormat
                ? WaveFormatIeeeFloat
                : extensible.SubFormat == PcmSubFormat
                    ? WaveFormatPcm
                    : (ushort)0;
        }

        var supportedBits = _formatTag == WaveFormatIeeeFloat
            ? _bitsPerSample == 32
            : _formatTag == WaveFormatPcm && _bitsPerSample is 16 or 24 or 32;
        var supportedFormat = _sampleRate > 0 &&
            _channelCount is > 0 and <= 32 &&
            _blockAlign >= _channelCount &&
            supportedBits;
        if (supportedFormat)
        {
            ConfigureSpectrumBands();
        }

        return supportedFormat;
    }

    private void ConfigureSpectrumBands()
    {
        var binWidth = _sampleRate / (double)FftSize;
        var firstBin = Math.Clamp((int)Math.Ceiling(45 / binWidth), 1, FftSize / 2 - 1);
        var endBin = Math.Clamp((int)(20_000 / binWidth) + 1, firstBin, FftSize / 2);
        var ratio = endBin / (double)firstBin;
        // Reserve a distinct FFT bin per band when the frequency range has enough bins.
        var minimumBinCount = endBin - firstBin >= BandCount ? 1 : 0;

        _bandBinEdges[0] = firstBin;
        _bandBinEdges[^1] = endBin;
        for (var band = 1; band < BandCount; band++)
        {
            var targetBin = (int)Math.Round(firstBin * Math.Pow(ratio, band / (double)BandCount));
            var minimum = _bandBinEdges[band - 1] + minimumBinCount;
            var maximum = endBin - (BandCount - band) * minimumBinCount;
            _bandBinEdges[band] = Math.Clamp(targetBin, minimum, maximum);
        }
    }

    private void DrainCapturePackets()
    {
        while (true)
        {
            var result = _captureClient!.GetNextPacketSize(out var frameCount);
            if (result < 0)
            {
                Marshal.ThrowExceptionForHR(result);
            }

            if (frameCount == 0)
            {
                return;
            }

            var bufferResult = _captureClient.GetBuffer(
                out var data,
                out frameCount,
                out var flags,
                out _,
                out _);
            if (bufferResult < 0)
            {
                Marshal.ThrowExceptionForHR(bufferResult);
            }

            try
            {
                var frameCountInt = checked((int)frameCount);
                if ((flags & AudioCaptureBufferFlagsSilent) != 0 || data == nint.Zero)
                {
                    for (var frame = 0; frame < frameCountInt; frame++)
                    {
                        PushSample(0);
                    }
                }
                else
                {
                    var byteCount = checked(frameCountInt * _blockAlign);
                    if (_packetBuffer.Length < byteCount)
                    {
                        Array.Resize(ref _packetBuffer, Math.Max(byteCount, _packetBuffer.Length * 2));
                    }

                    Marshal.Copy(data, _packetBuffer, 0, byteCount);
                    DecodeFrames(frameCountInt);
                }

                _lastPacketTick = Environment.TickCount64;
            }
            finally
            {
                _captureClient.ReleaseBuffer(frameCount);
            }
        }
    }

    private void ClearSampleBuffer()
    {
        Array.Clear(_sampleRing);
        _sampleWriteIndex = 0;
        _sampleCount = 0;
    }

    private void DecodeFrames(int frameCount)
    {
        var bytesPerSample = _bitsPerSample / 8;
        for (var frame = 0; frame < frameCount; frame++)
        {
            var frameOffset = frame * _blockAlign;
            var sum = 0f;
            for (var channel = 0; channel < _channelCount; channel++)
            {
                var offset = frameOffset + channel * bytesPerSample;
                sum += ReadSample(offset);
            }

            PushSample(Math.Clamp(sum / _channelCount, -1f, 1f));
        }
    }

    private float ReadSample(int offset)
    {
        var sample = _packetBuffer.AsSpan(offset);
        if (_formatTag == WaveFormatIeeeFloat)
        {
            return BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(sample));
        }

        return _bitsPerSample switch
        {
            16 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
            24 => ReadPcm24(sample) / 8388608f,
            32 => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648f,
            _ => 0
        };
    }

    private static int ReadPcm24(ReadOnlySpan<byte> sample)
    {
        var value = sample[0] | sample[1] << 8 | sample[2] << 16;
        return (value & 0x00800000) != 0 ? value | unchecked((int)0xFF000000) : value;
    }

    private void PushSample(float sample)
    {
        _sampleRing[_sampleWriteIndex] = sample;
        _sampleWriteIndex = (_sampleWriteIndex + 1) % SampleRingSize;
        _sampleCount = Math.Min(_sampleCount + 1, SampleRingSize);
    }

    private void CalculateSpectrum(float[] bands)
    {
        var start = (_sampleWriteIndex - FftSize + SampleRingSize) % SampleRingSize;
        for (var index = 0; index < FftSize; index++)
        {
            _fftReal[index] = _sampleRing[(start + index) % SampleRingSize] * _fftWindow[index];
            _fftImaginary[index] = 0;
        }

        TransformFft();
        for (var band = 0; band < BandCount; band++)
        {
            var peakPower = 0d;
            for (var bin = _bandBinEdges[band]; bin < _bandBinEdges[band + 1]; bin++)
            {
                var power = _fftReal[bin] * _fftReal[bin] + _fftImaginary[bin] * _fftImaginary[bin];
                peakPower = Math.Max(peakPower, power);
            }

            var magnitude = Math.Sqrt(peakPower) * 2 / FftSize;
            bands[band] = (float)Math.Clamp(
                Math.Log10(1 + magnitude * 120) / Math.Log10(121),
                0,
                1);
        }
    }

    private void TransformFft()
    {
        var target = 0;
        for (var source = 1; source < FftSize; source++)
        {
            var bit = FftSize >> 1;
            while ((target & bit) != 0)
            {
                target ^= bit;
                bit >>= 1;
            }

            target ^= bit;
            if (source < target)
            {
                (_fftReal[source], _fftReal[target]) = (_fftReal[target], _fftReal[source]);
                (_fftImaginary[source], _fftImaginary[target]) =
                    (_fftImaginary[target], _fftImaginary[source]);
            }
        }

        for (var length = 2; length <= FftSize; length <<= 1)
        {
            var angle = -2 * Math.PI / length;
            var stepReal = Math.Cos(angle);
            var stepImaginary = Math.Sin(angle);
            for (var offset = 0; offset < FftSize; offset += length)
            {
                var rotationReal = 1d;
                var rotationImaginary = 0d;
                var halfLength = length >> 1;
                for (var index = 0; index < halfLength; index++)
                {
                    var evenIndex = offset + index;
                    var oddIndex = evenIndex + halfLength;
                    var oddReal = _fftReal[oddIndex] * rotationReal -
                        _fftImaginary[oddIndex] * rotationImaginary;
                    var oddImaginary = _fftReal[oddIndex] * rotationImaginary +
                        _fftImaginary[oddIndex] * rotationReal;
                    var evenReal = _fftReal[evenIndex];
                    var evenImaginary = _fftImaginary[evenIndex];
                    _fftReal[evenIndex] = evenReal + oddReal;
                    _fftImaginary[evenIndex] = evenImaginary + oddImaginary;
                    _fftReal[oddIndex] = evenReal - oddReal;
                    _fftImaginary[oddIndex] = evenImaginary - oddImaginary;

                    var nextRotationReal = rotationReal * stepReal -
                        rotationImaginary * stepImaginary;
                    rotationImaginary = rotationReal * stepImaginary +
                        rotationImaginary * stepReal;
                    rotationReal = nextRotationReal;
                }
            }
        }
    }

    private void ReleaseCapture()
    {
        if (_audioClient is not null)
        {
            try
            {
                _audioClient.Stop();
            }
            catch
            {
                // 切换设备时端点可能已消失。 / The endpoint may vanish during device changes.
            }
        }

        ReleaseComObject(ref _captureClient);
        ReleaseComObject(ref _audioClient);
        _captureProcessId = null;
        ClearSampleBuffer();
    }

    private static double[] CreateFftWindow()
    {
        var window = new double[FftSize];
        for (var index = 0; index < FftSize; index++)
        {
            window[index] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * index / (FftSize - 1));
        }

        return window;
    }

    private static void ReleaseComObject<T>(ref T? value)
        where T : class
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            Marshal.ReleaseComObject(value);
        }

        value = null;
    }

    private enum AudioClientShareMode
    {
        Shared,
        Exclusive
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatEx
    {
        internal ushort FormatTag;
        internal ushort Channels;
        internal uint SamplesPerSecond;
        internal uint AverageBytesPerSecond;
        internal ushort BlockAlign;
        internal ushort BitsPerSample;
        internal ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatExtensible
    {
        internal WaveFormatEx Format;
        internal ushort ValidBitsPerSample;
        internal uint ChannelMask;
        internal Guid SubFormat;
    }

    // COM declarations mirror the Windows Core Audio SDK; ABI order and marshaling are significant.
    [ComImport]
    [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig]
        int Initialize(
            AudioClientShareMode shareMode,
            uint streamFlags,
            long bufferDuration,
            long periodicity,
            nint format,
            ref Guid audioSessionGuid);
        [PreserveSig]
        int GetBufferSize(out uint bufferFrameCount);
        [PreserveSig]
        int GetStreamLatency(out long latency);
        [PreserveSig]
        int GetCurrentPadding(out uint paddingFrameCount);
        [PreserveSig]
        int IsFormatSupported(AudioClientShareMode shareMode, nint format, out nint closestMatch);
        [PreserveSig]
        int GetMixFormat(out nint deviceFormat);
        [PreserveSig]
        int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig]
        int Start();
        [PreserveSig]
        int Stop();
        [PreserveSig]
        int Reset();
        [PreserveSig]
        int SetEventHandle(nint eventHandle);
        [PreserveSig]
        int GetService(
            ref Guid interfaceId,
            [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig]
        int GetBuffer(
            out nint data,
            out uint frameCount,
            out uint flags,
            out ulong devicePosition,
            out ulong performanceCounterPosition);
        [PreserveSig]
        int ReleaseBuffer(uint frameCount);
        [PreserveSig]
        int GetNextPacketSize(out uint frameCount);
    }

    [DllImport("Mmdevapi.dll", EntryPoint = "ActivateAudioInterfaceAsync", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [PreserveSig]
    private static extern int ActivateAudioInterfaceAsyncNative(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid interfaceId,
        nint activationParameters,
        nint completionHandler,
        out nint activationOperation);

    [ComVisible(true)]
    [Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig]
        int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    [ComImport]
    [Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivateAudioInterfaceAsyncOperation
    {
        [PreserveSig]
        int GetActivateResult(
            out int activationResult,
            [MarshalAs(UnmanagedType.IUnknown)] out object? activatedInterface);
    }

    [ComVisible(true)]
    [Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAgileObject
    {
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class ProcessLoopbackActivationHandler :
        IActivateAudioInterfaceCompletionHandler,
        IAgileObject
    {
        private readonly TaskCompletionSource<object> _activatedClient = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task<object> ActivatedClientTask => _activatedClient.Task;

        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
        {
            object? activatedObject = null;
            try
            {
                var result = activateOperation.GetActivateResult(
                    out var activationResult,
                    out activatedObject);
                Marshal.ThrowExceptionForHR(result);
                Marshal.ThrowExceptionForHR(activationResult);
                if (activatedObject is not IAudioClient audioClient)
                {
                    throw new InvalidCastException("Process loopback did not return an audio client.");
                }

                activatedObject = null;
                _activatedClient.TrySetResult(audioClient);
            }
            catch (Exception exception)
            {
                _activatedClient.TrySetException(exception);
            }
            finally
            {
                if (activatedObject is not null && Marshal.IsComObject(activatedObject))
                {
                    Marshal.ReleaseComObject(activatedObject);
                }
            }

            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientActivationParameters
    {
        internal int ActivationType;
        internal AudioClientProcessLoopbackParameters ProcessLoopback;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientProcessLoopbackParameters
    {
        internal uint TargetProcessId;
        internal int ProcessLoopbackMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariantBlobHeader
    {
        internal ushort VariantType;
        internal ushort Reserved1;
        internal ushort Reserved2;
        internal ushort Reserved3;
        internal uint BlobSize;
        internal nint BlobData;
    }
}
