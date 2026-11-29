using System.Windows;
using AFMedia.Services;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Settings;

public partial class SettingsWindow
{
    private bool _fpsPermissionSetupInProgress;
    private PresentMonPermissionSetupResult? _lastFpsPermissionSetupResult;

    private void UpdateFpsPermissionStatus()
    {
        if (FpsPermissionStatusText is null || ConfigureFpsPermissionButton is null)
        {
            return;
        }

        var isMember = PresentMonPermissionService.IsCurrentUserInPerformanceLogUsers();
        var statusKey = isMember
            ? "Settings.Performance.FpsPermissionGranted"
            : _lastFpsPermissionSetupResult switch
            {
                PresentMonPermissionSetupResult.Configured => "Settings.Performance.FpsPermissionConfigured",
                PresentMonPermissionSetupResult.Cancelled => "Settings.Performance.FpsPermissionCancelled",
                PresentMonPermissionSetupResult.HelperUnavailable => "Settings.Performance.FpsPermissionUnavailable",
                PresentMonPermissionSetupResult.Failed => "Settings.Performance.FpsPermissionFailed",
                _ => "Settings.Performance.FpsPermissionNotConfigured"
            };
        FpsPermissionStatusText.Text = Loc.Get(statusKey);
        ConfigureFpsPermissionButton.IsEnabled =
            !_fpsPermissionSetupInProgress &&
            !isMember &&
            _lastFpsPermissionSetupResult != PresentMonPermissionSetupResult.Configured &&
            PresentMonPermissionService.IsHelperAvailable;
    }

    private async void ConfigureFpsPermission_OnClick(object sender, RoutedEventArgs e)
    {
        if (_fpsPermissionSetupInProgress)
        {
            return;
        }

        _fpsPermissionSetupInProgress = true;
        UpdateFpsPermissionStatus();
        try
        {
            _lastFpsPermissionSetupResult = await PresentMonPermissionService.ConfigureAsync();
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("fps-permission-setup-ui", exception);
            _lastFpsPermissionSetupResult = PresentMonPermissionSetupResult.Failed;
        }
        finally
        {
            _fpsPermissionSetupInProgress = false;
            UpdateFpsPermissionStatus();
        }
    }
}
