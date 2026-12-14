using AFMedia.Services;
using AFMedia.Settings;
using AFMedia.Components;
using AFMedia.Components.Abstractions;
using AFMedia.Components.BuiltIn;
using AFMedia.Components.Plugins;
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
        services.AddSingleton(PluginCatalogService.Shared);
        services.AddSingleton(serviceProvider =>
            new WirelessBatteryPluginService(serviceProvider.GetRequiredService<PluginCatalogService>()));
        services.AddSingleton<BuiltInComponentRegistry>();
        services.AddSingleton<PluginComponentRegistry>();
        services.AddSingleton<IComponentRegistry>(serviceProvider => new CompositeComponentRegistry(
            serviceProvider.GetRequiredService<BuiltInComponentRegistry>(),
            serviceProvider.GetRequiredService<PluginComponentRegistry>()));
        services.AddSingleton<IComponentSettingsMapper>(serviceProvider =>
            new Schema5ComponentSettingsMapper(serviceProvider.GetRequiredService<IComponentRegistry>()));
        services.AddSingleton<IComponentViewFactory, DefaultComponentViewFactory>();
        services.AddTransient<MainWindow>(serviceProvider => new MainWindow(
            serviceProvider.GetRequiredService<IComponentSettingsMapper>(),
            serviceProvider.GetRequiredService<IComponentViewFactory>(),
            serviceProvider.GetRequiredService<PluginCatalogService>(),
            serviceProvider.GetRequiredService<WirelessBatteryPluginService>()));
        services.AddTransient<SettingsWindow>(serviceProvider => new SettingsWindow(
            serviceProvider.GetRequiredService<SettingsCoordinator>(),
            serviceProvider.GetRequiredService<SettingsWindowViewModel>(),
            serviceProvider.GetRequiredService<IComponentRegistry>(),
            serviceProvider.GetRequiredService<IComponentSettingsMapper>(),
            serviceProvider.GetRequiredService<IComponentViewFactory>(),
            pluginCatalog: serviceProvider.GetRequiredService<PluginCatalogService>(),
            wirelessBatteryPlugin: serviceProvider.GetRequiredService<WirelessBatteryPluginService>()));
        services.AddTransient<SettingsWindowViewModel>();
        return services.BuildServiceProvider();
    }
}
