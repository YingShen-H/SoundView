namespace SoundView.Core.Time;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
