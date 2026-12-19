using System.Drawing;
using System.Runtime.InteropServices;
using SoundView.App.Services;
using Windows.Graphics;

namespace SoundView.App.Tests.Services;

[CollectionDefinition("Desktop snapshot", DisableParallelization = true)]
public sealed class DesktopSnapshotCollection { }

[Collection("Desktop snapshot")]
public sealed class DesktopSnapshotServiceTests : IDisposable
{
    private readonly List<string> _paths = [];

    [Fact]
    public async Task CaptureFromWorkerThreadProducesDecodablePngWithoutXamlDispatcher()
    {
        var path = await Task.Run(() => CaptureAsync(new RectInt32(0, 0, 48, 36)));
        Assert.NotNull(path);
        _paths.Add(path);
        using var bitmap = new Bitmap(path);
        Assert.Equal(48, bitmap.Width);
        Assert.Equal(36, bitmap.Height);
    }

    [Fact]
    public async Task InvalidRegionDoesNotCreateSnapshotFile()
    {
        Assert.Null(await CaptureAsync(new RectInt32(0, 0, 0, 36)));
    }

    [Fact]
    public async Task CanceledCaptureDoesNotReplaceTheLastUsableSnapshot()
    {
        var first = await CaptureAsync(new RectInt32(0, 0, 48, 36));
        Assert.NotNull(first);
        _paths.Add(first);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CaptureAsync(new RectInt32(0, 0, 20, 20), cancellation.Token));

        var latest = await DesktopSnapshotService.UpdateBlurFileAsync(15, CancellationToken.None);
        Assert.NotNull(latest);
        _paths.Add(latest);
        using var bitmap = new Bitmap(latest);
        Assert.Equal(48, bitmap.Width);
        Assert.Equal(36, bitmap.Height);
    }

    [Fact]
    public async Task ReleasingSnapshotPreventsFurtherBlurUpdates()
    {
        var path = await CaptureAsync(new RectInt32(0, 0, 40, 24));
        Assert.NotNull(path);
        _paths.Add(path);
        ReleaseSnapshot();

        Assert.Null(await DesktopSnapshotService.UpdateBlurFileAsync(30, CancellationToken.None));
    }

    [Fact]
    public async Task CaptureFrameAndUpdateBlurFrameProvideInMemoryPixelsAndRawSampling()
    {
        var frame = await DesktopSnapshotService.CaptureFrameAsync(
            new RectInt32(0, 0, 48, 36),
            6,
            IntPtr.Zero,
            CancellationToken.None);
        Assert.NotNull(frame);
        Assert.Equal(48, frame.Width);
        Assert.Equal(36, frame.Height);
        Assert.Equal(48 * 36 * 4, frame.Pixels.Length);

        Assert.True(DesktopSnapshotService.TrySampleRawRegion(
            new RectInt32(4, 4, 16, 8),
            out var sampleBytes,
            out var sampleStride));
        Assert.Equal(16 * 4, sampleStride);
        Assert.Equal(16 * 8 * 4, sampleBytes.Length);

        var updated = await DesktopSnapshotService.UpdateBlurFrameAsync(20, CancellationToken.None);
        Assert.NotNull(updated);
        Assert.Equal(48, updated.Width);
        Assert.Equal(36, updated.Height);
        Assert.Equal(48 * 36 * 4, updated.Pixels.Length);
    }

    [Fact]
    public void MovingOrResizingThePanelAndChangingBlurRequireNewVisiblePixels()
    {
        var view = new RectInt32(40, -100, 480, 260);
        Assert.True(DesktopSnapshotService.CanCompareLiveFrame(view, view, 20, 20));
        Assert.False(DesktopSnapshotService.CanCompareLiveFrame(null, view, 20, 20));
        Assert.False(DesktopSnapshotService.CanCompareLiveFrame(new RectInt32(40, -90, 480, 260), view, 20, 20));
        Assert.False(DesktopSnapshotService.CanCompareLiveFrame(new RectInt32(40, -100, 480, 520), view, 20, 20));
        Assert.False(DesktopSnapshotService.CanCompareLiveFrame(view, view, 19, 20));
        Assert.False(DesktopSnapshotService.CanCompareLiveFrame(view, view, -1, 20));
        Assert.True(DesktopSnapshotService.CanCompareLiveFrame(view, view, 60, 100));
    }

    [Fact]
    public void BoxBlurDoesNotMutateInputAndReturnsIndependentExactLengthPixels()
    {
        const int width = 7;
        const int height = 5;
        const int stride = width * 4;
        var input = Enumerable.Range(0, stride * height).Select(value => (byte)value).ToArray();
        var original = input.ToArray();

        var blurred = DesktopSnapshotService.ApplyBoxBlurBytes(
            input, width, height, stride, 9, CancellationToken.None);

        Assert.Equal(original, input);
        Assert.Equal(input.Length, blurred.Length);
        Assert.NotSame(input, blurred);
    }

    [Fact]
    public void PixelComparisonRequiresExactLengthAndDetectsSingleByteChanges()
    {
        var source = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.Copy(new byte[] { 1, 2, 3, 4 }, 0, source, 4);
            var buffer = new byte[] { 0, 1, 2, 3, 4, 0 };
            var segment = new ArraySegment<byte>(buffer, 1, 4);
            Assert.True(DesktopSnapshotService.PixelBufferEquals(source, segment, 4));
            Assert.False(DesktopSnapshotService.PixelBufferEquals(source, segment.Slice(0, 3), 4));
            buffer[4]++;
            Assert.False(DesktopSnapshotService.PixelBufferEquals(source, segment, 4));
        }
        finally
        {
            Marshal.FreeHGlobal(source);
        }
    }

    [Fact]
    public async Task SequentialBlurOnDifferentWorkersOnlyAllocatesOneNewFramePerCall()
    {
        const int side = 512;
        var source = new byte[side * side * 4];
        _ = DesktopSnapshotService.ApplyBoxBlurBytes(source, side, side, side * 4, 20);

        // 模拟相邻帧落到不同线程。预热后每轮仅应新建结果，留出并行调度开销。
        for (var i = 0; i < 3; i++)
        {
            var allocated = await Task.Factory.StartNew(() =>
            {
                var start = GC.GetAllocatedBytesForCurrentThread();
                var result = DesktopSnapshotService.ApplyBoxBlurBytes(source, side, side, side * 4, 20);
                var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
                GC.KeepAlive(result);
                return bytes;
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            Assert.InRange(allocated, source.Length, source.Length * 3L / 2);
        }
    }

    [Fact]
    public void BoxBlurPreservesTheExistingThreePassEdgeClampingOutput()
    {
        byte[] input = [0, 0, 0, 255, 100, 100, 100, 255];

        var blurred = DesktopSnapshotService.ApplyBoxBlurBytes(
            input, width: 2, height: 1, stride: 8, radius: 2, cancellationToken: CancellationToken.None);

        Assert.Equal(new byte[] { 47, 47, 47, 255, 51, 51, 51, 255 }, blurred);
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(89, 20)]
    [InlineData(89, 1)]
    [InlineData(89, 0)]
    [InlineData(200, 60)]
    public void LiveStripMatchesFullFrameAtEveryVisiblePixel(int firstRow, int radius)
    {
        var full = new RectInt32(-128, -100, 64, 240);
        var view = new RectInt32(-108, full.Y + firstRow, 44, 40);
        var strip = DesktopSnapshotService.GetLiveStrip(full, view, radius);
        Assert.True(strip.Height < full.Height);
        Assert.True(SnapshotViewportGeometry.Contains(full, strip));
        Assert.True(SnapshotViewportGeometry.Contains(strip, view));
        var stride = full.Width * 4;
        var source = new byte[full.Height * stride];
        new Random(42).NextBytes(source);
        var reference = DesktopSnapshotService.ApplyBoxBlurBytes(source, full.Width, full.Height, stride, radius);
        var part = source.AsSpan((strip.Y - full.Y) * stride, strip.Height * stride).ToArray();
        var actual = DesktopSnapshotService.ApplyBoxBlurBytes(part, strip.Width, strip.Height, stride, radius);
        Assert.True(reference.AsSpan(firstRow * stride, view.Height * stride)
            .SequenceEqual(actual.AsSpan((view.Y - strip.Y) * stride, view.Height * stride)));
    }

    private static Task<string?> CaptureAsync(RectInt32 bounds, CancellationToken cancellation = default) =>
        DesktopSnapshotService.CaptureFileAsync(bounds, 12, cancellation);

    private static void ReleaseSnapshot() => DesktopSnapshotService.ReleaseSnapshot();

    public void Dispose()
    {
        foreach (var path in _paths)
        {
            DesktopSnapshotService.DeleteImageFile(path);
        }
        DesktopSnapshotService.ReleaseSnapshot();
    }
}
