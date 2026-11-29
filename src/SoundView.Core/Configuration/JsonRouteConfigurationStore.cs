using System.Text.Json;

namespace SoundView.Core.Configuration;

public sealed class JsonRouteConfigurationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string _path;

    public JsonRouteConfigurationStore(string path)
    {
        _path = path;
    }

    public async Task<RouteConfiguration> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
        {
            return RouteConfiguration.CreateDefault();
        }

        try
        {
            using var stream = File.OpenRead(_path);
            var configuration = await JsonSerializer
                .DeserializeAsync<RouteConfiguration>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            return configuration ?? RouteConfiguration.CreateDefault();
        }
        catch (JsonException)
        {
            return RouteConfiguration.CreateDefault();
        }
    }

    public async Task SaveAsync(RouteConfiguration configuration, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       bufferSize: 4096,
                       FileOptions.Asynchronous))
            {
                await JsonSerializer
                    .SerializeAsync(stream, configuration, JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
