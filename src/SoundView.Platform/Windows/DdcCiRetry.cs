namespace SoundView.Platform.Windows;

internal static class DdcCiRetry
{
    private const int MaximumAttempts = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(50);

    internal const uint ErrorI2cTransmittingData = 0xC0262582;
    internal const uint ErrorI2cReceivingData = 0xC0262583;
    internal const uint ErrorUnsupportedVcp = 0xC0262584;
    private const uint ErrorInvalidTimingStatus = 0xC0262586;
    private const uint ErrorInvalidMessageCommand = 0xC0262589;
    private const uint ErrorInvalidMessageLength = 0xC026258A;
    private const uint ErrorInvalidMessageChecksum = 0xC026258B;

    public static bool TryOperation(
        Func<bool> operation,
        Func<uint> getLastError,
        Action<TimeSpan> delay,
        Action<int, bool, uint>? report = null)
    {
        for (var attempt = 1; attempt <= MaximumAttempts; attempt++)
        {
            if (attempt > 1)
            {
                delay(RetryDelay);
            }

            var succeeded = operation();
            var errorCode = succeeded ? 0u : getLastError();
            try
            {
                report?.Invoke(attempt, succeeded, errorCode);
            }
            catch
            {
                // Diagnostics must not change the native operation result.
            }

            if (succeeded)
            {
                return true;
            }

            if (!IsTransientError(errorCode))
            {
                return false;
            }
        }

        return false;
    }

    internal static bool IsTransientError(uint errorCode) => errorCode is
        ErrorI2cTransmittingData or
        ErrorI2cReceivingData or
        ErrorInvalidTimingStatus or
        ErrorInvalidMessageCommand or
        ErrorInvalidMessageLength or
        ErrorInvalidMessageChecksum;
}
