using AFMedia.Models;

namespace AFMedia.Services;

public static class WindowHostModeService
{
    public static WindowHostMode GetAlternateMode(WindowHostMode currentMode) => currentMode switch
    {
        WindowHostMode.Taskbar => WindowHostMode.Floating,
        WindowHostMode.Floating => WindowHostMode.Taskbar,
        _ => throw new ArgumentOutOfRangeException(nameof(currentMode), currentMode, null)
    };
}
