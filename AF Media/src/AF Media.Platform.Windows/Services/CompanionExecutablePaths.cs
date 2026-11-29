namespace AFMedia.Services;

internal static class CompanionExecutablePaths
{
    internal static string Resolve(string baseDirectory, string role, string standaloneFileName)
    {
        var publishedHost = Path.Combine(baseDirectory, "Helpers", role, "SoundView.exe");
        return File.Exists(publishedHost)
            ? publishedHost
            : Path.Combine(baseDirectory, standaloneFileName);
    }
}
