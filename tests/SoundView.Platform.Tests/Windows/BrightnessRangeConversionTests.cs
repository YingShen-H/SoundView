using SoundView.Platform.Windows;

namespace SoundView.Platform.Tests.Windows;

public sealed class BrightnessRangeConversionTests
{
    [Fact]
    public void ToPercent_ConvertsNativeRangeToZeroToOneHundred()
    {
        Assert.Equal(50, BrightnessRangeConversion.ToPercent(12, 240, 126));
    }

    [Theory]
    [InlineData(0, 12)]
    [InlineData(100, 240)]
    [InlineData(50, 126)]
    public void FromPercent_ConvertsUiValueToNativeRange(double percent, uint expected)
    {
        Assert.Equal(expected, BrightnessRangeConversion.FromPercent(percent, 12, 240));
    }

    [Fact]
    public void Conversion_ClampsUiValuesToNativeRange()
    {
        Assert.Equal(12u, BrightnessRangeConversion.FromPercent(-10, 12, 240));
        Assert.Equal(240u, BrightnessRangeConversion.FromPercent(110, 12, 240));
    }

    [Theory]
    [InlineData(20, 20, 20)]
    [InlineData(30, 20, 25)]
    [InlineData(20, 30, 31)]
    public void ToPercent_RejectsInvalidRangesOrValues(uint minimum, uint maximum, uint current)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BrightnessRangeConversion.ToPercent(minimum, maximum, current));
    }

    [Fact]
    public void VcpConversion_UsesZeroMinimumAndReportedMaximum()
    {
        var reading = DdcVcpBrightnessConversion.ToReading(126, 240);

        Assert.Equal(52.5, reading.Percent);
        Assert.Equal(0u, reading.Minimum);
        Assert.Equal(240u, reading.Maximum);
    }

    [Fact]
    public void VcpConversion_RejectsMissingMaximum()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DdcVcpBrightnessConversion.ToReading(0, 0));
    }

    [Fact]
    public void DdcFallback_ReadsVcpWhenHighLevelReadIsUnavailable()
    {
        var vcpCalls = 0;
        var succeeded = DdcBrightnessFallback.TryRead(
            () => null,
            () =>
            {
                vcpCalls++;
                return DdcVcpBrightnessConversion.ToReading(25, 100);
            },
            out var reading);

        Assert.True(succeeded);
        Assert.Equal(1, vcpCalls);
        Assert.Equal(25, reading?.Percent);
    }

    [Fact]
    public void DdcFallback_ReturnsFailureWhenNoReadingIsAvailable()
    {
        var succeeded = DdcBrightnessFallback.TryRead(
            () => null,
            () => null,
            out var reading);

        Assert.False(succeeded);
        Assert.Null(reading);
    }

    [Fact]
    public void DdcFallback_WritesVcpWhenHighLevelWriteFails()
    {
        var vcpCalls = 0;
        var succeeded = DdcBrightnessFallback.Write(
            () => false,
            () =>
            {
                vcpCalls++;
                return true;
            });

        Assert.True(succeeded);
        Assert.Equal(1, vcpCalls);
    }

    [Fact]
    public void DdcRetry_RetriesTransientFailureAndStopsAfterSuccess()
    {
        var attempts = 0;
        var delays = new List<TimeSpan>();
        var results = new List<(int Attempt, bool Succeeded, uint ErrorCode)>();

        var succeeded = DdcCiRetry.TryOperation(
            () => ++attempts == 3,
            () => DdcCiRetry.ErrorI2cReceivingData,
            delays.Add,
            (attempt, operationSucceeded, errorCode) =>
                results.Add((attempt, operationSucceeded, errorCode)));

        Assert.True(succeeded);
        Assert.Equal(3, attempts);
        Assert.Equal([TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(50)], delays);
        Assert.Equal(
            [
                (1, false, DdcCiRetry.ErrorI2cReceivingData),
                (2, false, DdcCiRetry.ErrorI2cReceivingData),
                (3, true, 0u)
            ],
            results);
    }

    [Fact]
    public void DdcRetryDoesNotRetryPermanentFailure()
    {
        var attempts = 0;

        var succeeded = DdcCiRetry.TryOperation(
            () =>
            {
                attempts++;
                return false;
            },
            () => DdcCiRetry.ErrorUnsupportedVcp,
            _ => throw new InvalidOperationException("永久错误不应等待重试"));

        Assert.False(succeeded);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void DdcRetryStopsAfterThreeTransientFailures()
    {
        var attempts = 0;

        var succeeded = DdcCiRetry.TryOperation(
            () =>
            {
                attempts++;
                return false;
            },
            () => DdcCiRetry.ErrorI2cTransmittingData,
            _ => { });

        Assert.False(succeeded);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public void DdcRetry_IgnoresDiagnosticsCallbackFailure()
    {
        var succeeded = DdcCiRetry.TryOperation(
            () => true,
            () => 0,
            _ => { },
            (_, _, _) => throw new IOException("日志不可用"));

        Assert.True(succeeded);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(0u, true)]
    [InlineData(1u, false)]
    public void WmiSetResult_HandlesBooleanAndNumericReturnContracts(object? returnValue, bool expected)
    {
        Assert.Equal(expected, WmiMonitorBrightnessProvider.IsSetBrightnessSuccessful(returnValue));
    }
}
