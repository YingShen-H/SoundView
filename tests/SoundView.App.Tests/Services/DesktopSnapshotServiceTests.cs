using System.Drawing;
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
