using AFMedia.Services;
using AFMedia.Settings;
using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn;
using AFMedia.Layout.Widgets;
using AFMedia.Components.Wpf;
using Microsoft.Extensions.DependencyInjection;

namespace AFMedia.Composition;

/// <summary>Application composition root for presentation services.</summary>
internal static class ServiceRegistration
{
    internal static ServiceProvider Build(SettingsCoordinator coordinator)
    {
        var services = new ServiceCollection();
        services.AddSingleton(coordinator);
        services.AddSingleton<IComponentRegistry, BuiltInComponentRegistry>();
        services.AddSingleton<IComponentSettingsMapper>(serviceProvider =>
            new Schema5ComponentSettingsMapper(serviceProvider.GetRequiredService<IComponentRegistry>()));
        services.AddSingleton<IComponentViewFactory, DefaultComponentViewFactory>();
        services.AddTransient<MainWindow>();
        services.AddTransient<SettingsWindow>(serviceProvider => new SettingsWindow(
            serviceProvider.GetRequiredService<SettingsCoordinator>(),
            serviceProvider.GetRequiredService<SettingsWindowViewModel>(),
            serviceProvider.GetRequiredService<IComponentRegistry>(),
            serviceProvider.GetRequiredService<IComponentSettingsMapper>(),
            serviceProvider.GetRequiredService<IComponentViewFactory>()));
        services.AddTransient<SettingsWindowViewModel>();
        return services.BuildServiceProvider();
    }
}
