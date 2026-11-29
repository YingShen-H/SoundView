using System.Diagnostics;
using System.Text.Json;
using AFMedia.Abstractions;
using AFMedia.Services;

if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: VolumeProbe <process-name> [--watch <milliseconds>]");
    return 2;
}

var service = new ApplicationVolumeService(new ProbeLocalizer());
if (args.Length > 1 && args[1] == "--watch")
{
    var duration = args.Length > 2 ? int.Parse(args[2]) : 2500;
    var watch = Stopwatch.StartNew();
    while (watch.ElapsedMilliseconds < duration)
    {
        var snapshot = service.GetCurrentMediaVolume(args[0], args[0]);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            At = DateTimeOffset.UtcNow,
            snapshot?.VolumePercent
        }));
        Thread.Sleep(25);
    }
    return 0;
}

var current = service.GetCurrentMediaVolume(args[0], args[0]);
Console.WriteLine(JsonSerializer.Serialize(current));
return current is null ? 1 : 0;

sealed class ProbeLocalizer : IStringLocalizer
{
    public string Get(string key, params object[] args) => key;
}
