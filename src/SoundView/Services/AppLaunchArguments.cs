namespace SoundView.App.Services;

internal static class AppLaunchArguments
{
    public const string SilentStartupArgument = "--startup";

    public static bool IsSilentStartup(IEnumerable<string> arguments) =>
        arguments.Any(argument => string.Equals(
            argument,
            SilentStartupArgument,
            StringComparison.OrdinalIgnoreCase));
}
