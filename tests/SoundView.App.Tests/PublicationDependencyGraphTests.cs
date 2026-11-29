using System.Text.Json;

namespace SoundView.App.Tests;

public sealed class PublicationDependencyGraphTests
{
    [Theory]
    [InlineData("SoundView.Core")]
    [InlineData("SoundView.Contracts")]
    [InlineData("SoundView.Platform")]
    public void MainRuntimeGraphIncludesEachReferencedProject(string packageId)
    {
        var depsPath = Path.Combine(AppContext.BaseDirectory,
            typeof(PublicationDependencyGraphTests).Assembly.GetName().Name + ".deps.json");
        using var document = JsonDocument.Parse(File.ReadAllText(depsPath));
        var runtimeTarget = document.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString()!;
        var target = document.RootElement.GetProperty("targets").GetProperty(runtimeTarget);
        var libraries = document.RootElement.GetProperty("libraries");
        var main = target.EnumerateObject().Single(library =>
            libraries.GetProperty(library.Name).GetProperty("type").GetString() == "project"
            && library.Value.TryGetProperty("runtime", out var runtime)
            && runtime.TryGetProperty("SoundView.dll", out _));

        Assert.True(main.Value.GetProperty("dependencies").TryGetProperty(packageId, out var version),
            $"The generated runtime graph omitted the main application's dependency on {packageId}.");
        Assert.True(target.TryGetProperty(packageId + "/" + version.GetString(), out _),
            $"The generated runtime graph omitted the library for {packageId}.");
    }
}
