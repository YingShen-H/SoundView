using AFMedia.Models;

namespace AFMedia.Abstractions;

public interface IMusicPlayer
{
    bool Validate(int pid);

    PlayerInfo? GetPlayerInfo();
}
