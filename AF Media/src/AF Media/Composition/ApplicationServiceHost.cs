using System.Windows;
using AFMedia.Services;
using Microsoft.Extensions.DependencyInjection;

namespace AFMedia.Composition;

/// <summary>Owns application-scoped services and their shared shutdown token.</summary>
internal sealed class ApplicationServiceHost : IDisposable
{
    internal SystemThemeService ThemeService { get; }
    internal SettingsCoordinator SettingsCoordinator { get; }
    internal ServiceProvider ServiceProvider { get; }
    internal SettingsWindowCoordinator SettingsWindowCoordinator { get; }
    internal ApplicationResourceCoordinator ResourceCoordinator { get; }
    internal MainWindowCoordinator MainWindowCoordinator { get; }
    internal CancellationToken ShutdownToken => _shutdownCancellation.Token;

    private readonly CancellationTokenSource _shutdownCancellation = new();
    private bool _disposed;

    internal ApplicationServiceHost(
        Application application,
        Func<bool>? isShutdown = null,
        Action<MainWindow>? windowCreated = null,
        Action<MainWindow>? windowClosed = null)
    {
        SettingsCoordinator = new SettingsCoordinator();
        ThemeService = new SystemThemeService(application);
        ServiceProvider = ServiceRegistration.Build(SettingsCoordinator);
        SettingsWindowCoordinator = new SettingsWindowCoordinator(ServiceProvider);
        ResourceCoordinator = new ApplicationResourceCoordinator(
            application,
            SettingsCoordinator,
            ThemeService,
            () => application.MainWindow as MainWindow);
        MainWindowCoordinator = new MainWindowCoordinator(
            application,
            ServiceProvider,
            application.Dispatcher,
            isShutdown ?? (() => application.Dispatcher.HasShutdownStarted),
            ShutdownToken,
            windowCreated,
            windowClosed);
    }

    internal void CancelShutdown() => _shutdownCancellation.Cancel();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shutdownCancellation.Cancel();
        MainWindowCoordinator.Dispose();
        SettingsWindowCoordinator.Dispose();
        ResourceCoordinator.Dispose();
        ServiceProvider.Dispose();
        ThemeService.Dispose();
        _shutdownCancellation.Dispose();
    }
}
