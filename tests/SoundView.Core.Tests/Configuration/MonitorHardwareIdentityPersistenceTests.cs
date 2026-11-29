using System.Text.Json;
using SoundView.Core.Configuration;
using SoundView.Core.Models;
using SoundView.Core.Routing;

namespace SoundView.Core.Tests.Configuration;

public sealed class MonitorHardwareIdentityPersistenceTests
{
    [Fact]
    public async Task LoadAsync_LegacyMappingRetainsEndpointAndRequiresExplicitHardwareConfirmation()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, """
                {
                  "defaultSwitchDelay": "00:00:00.6500000",
                  "apps": [],
                  "monitorMappings": [{
                    "monitorId": "DISPLAY1",
                    "monitorName": "Old monitor",
                    "outputDeviceId": "endpoint:legacy",
                    "isPresent": true
                  }]
                }
                """);

            var loaded = await new JsonRouteConfigurationStore(path).LoadAsync(CancellationToken.None);

            var legacy = Assert.Single(loaded.MonitorMappings);
            Assert.Null(legacy.HardwareIdentity);
            Assert.False(legacy.RequiresConfirmation);
            var resolved = MonitorBindingResolver.Synchronize(loaded.MonitorMappings,
                [new MonitorInfo("DISPLAY1", "Current monitor", 0, 0, 1920, 1080, true, new("serial:a", "path:a"))]);
            var retained = resolved.Single(x => x.OutputDeviceId == "endpoint:legacy");
            Assert.False(retained.IsPresent);
            Assert.True(retained.RequiresConfirmation);
            Assert.Null(retained.HardwareIdentity);
            Assert.Null(Assert.Single(resolved.Where(x => x.IsPresent)).OutputDeviceId);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SaveAndLoadAsync_PreservesHardwareIdentityAndConfirmation()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, """
                {
                  "defaultSwitchDelay": "00:00:00.6500000",
                  "apps": [],
                  "monitorMappings": [{
                    "monitorId": "DISPLAY1",
                    "monitorName": "Dell U2720Q",
                    "outputDeviceId": "endpoint:original",
                    "isPresent": true,
                    "hardwareIdentity": {
                      "hardwareId": "DEL:1234:serial-a",
                      "connectionId": "path:a",
                      "isAmbiguous": true,
                      "collidingHardwareIds": ["serial:a", "serial:b"]
                    },
                    "requiresConfirmation": true
                  }]
                }
                """);
            var store = new JsonRouteConfigurationStore(path);

            var loaded = await store.LoadAsync(CancellationToken.None);
            await store.SaveAsync(loaded, CancellationToken.None);

            using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            var mapping = saved.RootElement.GetProperty("monitorMappings")[0];
            Assert.True(mapping.TryGetProperty("hardwareIdentity", out var identity));
            Assert.Equal("DEL:1234:serial-a", identity.GetProperty("hardwareId").GetString());
            Assert.Equal("path:a", identity.GetProperty("connectionId").GetString());
            Assert.True(identity.GetProperty("isAmbiguous").GetBoolean());
            Assert.True(identity.TryGetProperty("collidingHardwareIds", out var collisions));
            Assert.Equal(new[] { "serial:a", "serial:b" }, collisions.EnumerateArray().Select(item => item.GetString()));
            Assert.True(mapping.GetProperty("requiresConfirmation").GetBoolean());
            Assert.Equal("endpoint:original", mapping.GetProperty("outputDeviceId").GetString());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
