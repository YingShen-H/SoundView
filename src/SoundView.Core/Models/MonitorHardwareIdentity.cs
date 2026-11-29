namespace SoundView.Core.Models;

public sealed record MonitorHardwareIdentity(
    string? HardwareId,
    string? ConnectionId,
    bool IsAmbiguous = false,
    IReadOnlyList<string>? CollidingHardwareIds = null)
{
    public bool Equals(MonitorHardwareIdentity? other)
        => other is not null
            && StringComparer.Ordinal.Equals(HardwareId, other.HardwareId)
            && StringComparer.Ordinal.Equals(ConnectionId, other.ConnectionId)
            && IsAmbiguous == other.IsAmbiguous
            && (CollidingHardwareIds ?? []).SequenceEqual(other.CollidingHardwareIds ?? [], StringComparer.Ordinal);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(HardwareId, StringComparer.Ordinal);
        hash.Add(ConnectionId, StringComparer.Ordinal);
        hash.Add(IsAmbiguous);
        foreach (var hardwareId in CollidingHardwareIds ?? [])
        {
            hash.Add(hardwareId, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }
}
