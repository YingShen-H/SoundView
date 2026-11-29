namespace AFMedia.Services;

internal readonly record struct AudioSessionProcessCandidate(
    uint ProcessId,
    string ProcessName,
    string? DisplayName,
    bool IsActive);

internal static class AudioSessionProcessResolver
{
    internal static uint? Resolve(
        IEnumerable<AudioSessionProcessCandidate> candidates,
        string? sourceId,
        string? sourceName,
        string unknownSourceName,
        string? preferredProcessName = null)
    {
        var matches = candidates
            .Select(candidate => (Candidate: candidate, Rank: GetMatchRank(
                candidate,
                sourceId,
                sourceName,
                unknownSourceName,
                preferredProcessName)))
            .Where(match => match.Candidate.ProcessId != 0 && match.Rank >= 0)
            .ToArray();
        if (matches.Length == 0)
        {
            return null;
        }

        var bestRank = matches.Min(match => match.Rank);
        var hasActiveBestMatch = matches.Any(match =>
            match.Rank == bestRank && match.Candidate.IsActive);
        var bestProcessIds = matches
            .Where(match =>
                match.Rank == bestRank &&
                match.Candidate.IsActive == hasActiveBestMatch)
            .Select(match => match.Candidate.ProcessId)
            .Distinct()
            .Take(2)
            .ToArray();

        // Ambiguous processes with the same display name must not make the spectrum
        // capture an arbitrary application's audio. Retry after the source can be identified.
        return bestProcessIds.Length == 1 ? bestProcessIds[0] : null;
    }

    private static int GetMatchRank(
        AudioSessionProcessCandidate candidate,
        string? sourceId,
        string? sourceName,
        string unknownSourceName,
        string? preferredProcessName)
    {
        if (!string.IsNullOrWhiteSpace(preferredProcessName) &&
            string.Equals(candidate.ProcessName, preferredProcessName, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (!string.IsNullOrWhiteSpace(sourceId) &&
            sourceId.Contains(candidate.ProcessName, StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (string.IsNullOrWhiteSpace(sourceName) ||
            string.Equals(sourceName, unknownSourceName, StringComparison.OrdinalIgnoreCase))
        {
            return -1;
        }

        if (string.Equals(candidate.DisplayName, sourceName, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        var processDisplayName = MediaSourceNameFormatter.GetDisplayName(
            candidate.ProcessName,
            unknownSourceName);
        return string.Equals(processDisplayName, sourceName, StringComparison.OrdinalIgnoreCase)
            ? 3
            : -1;
    }
}

public static class SpectrumSourceResolutionPolicy
{
    public static bool ShouldResolveSource(bool sourceChanged, bool monitorServiceRecreated)
    {
        return sourceChanged || monitorServiceRecreated;
    }

    public static bool ShouldStartResolution(
        bool resolutionInProgress,
        long nowTick,
        long retryAfterTick)
    {
        return !resolutionInProgress && nowTick >= retryAfterTick;
    }

    public static bool ShouldRetry(
        uint? processId,
        bool processIsAlive,
        long nowTick,
        long retryAfterTick)
    {
        return nowTick >= retryAfterTick && (processId is null || !processIsAlive);
    }
}
