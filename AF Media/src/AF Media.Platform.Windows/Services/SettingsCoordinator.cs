using AFMedia.Models;
using AFMedia.Layout.Defaults;
using AFMedia.Layout.Serialization;

namespace AFMedia.Services;

/// <summary>
/// 持有不可变设置快照，并协调现有注册表服务的读写与精准分区通知。
/// Owns the immutable settings snapshot and coordinates registry stores with precise section notifications.
/// </summary>
public sealed class SettingsCoordinator
{
    public SettingsCoordinator()
    {
        var metrics = MetricSettingsService.Load();
        var window = WindowSettingsService.Load();
        Current = new ApplicationSettings(
            metrics,
            ThemeSettingsService.Load(),
            FontSettingsService.Load(),
            LanguageSettingsService.Load(),
            window,
            PlacementSettingsService.Load(),
            LayoutSettingsService.Load(window, metrics));
    }

    public ApplicationSettings Current { get; private set; }

    public event EventHandler<SettingsChangedEventArgs>? Changed;

    public void UpdateMetrics(MetricSettings settings)
    {
        if (settings == Current.Metrics)
        {
            return;
        }

        MetricSettingsService.Save(settings);
        Current = Current with { Metrics = settings };
        Publish(SettingsSection.Performance);
    }

    public void UpdateTheme(ThemeSettings settings)
    {
        if (settings == Current.Theme)
        {
            return;
        }

        ThemeSettingsService.Save(settings);
        Current = Current with { Theme = settings };
        Publish(SettingsSection.Appearance);
    }

    public void UpdateFont(FontSettings settings)
    {
        if (settings == Current.Font)
        {
            return;
        }

        FontSettingsService.Save(settings);
        Current = Current with { Font = settings };
        Publish(SettingsSection.Font);
    }

    public void UpdateLanguage(AppLanguage language)
    {
        if (language == Current.Language)
        {
            return;
        }

        LanguageSettingsService.Save(language);
        Current = Current with { Language = language };
        Publish(SettingsSection.Language);
    }

    public void UpdateWindow(WindowSettings settings)
    {
        // Whole-window edge collapse is represented by layout edge containers.
        // Clear the legacy field so stale callers cannot re-enable that animation.
        settings = NoMediaPresentationService.NormalizeSettings(settings with
        {
            EdgeAutoCollapse = false
        });
        if (settings == Current.Window)
        {
            return;
        }

        var previousMetrics = Current.Metrics;
        var previousWindow = Current.Window;
        var wasLegacyLayout = IsLegacyLayout(previousWindow, previousMetrics);
        WindowSettingsService.Save(settings);
        var changedSections = SettingsSection.Window |
            SettingsSection.Interaction |
            SettingsSection.Layout;
        if (settings.NoMediaStateEnabled != Current.Window.NoMediaStateEnabled ||
            settings.NoMediaMode != Current.Window.NoMediaMode ||
            settings.NoMediaTitle != Current.Window.NoMediaTitle ||
            settings.NoMediaSubtitle != Current.Window.NoMediaSubtitle ||
            settings.HideArtworkWhenNoMedia != Current.Window.HideArtworkWhenNoMedia ||
            settings.HideMiddleContainerWhenNoMedia != Current.Window.HideMiddleContainerWhenNoMedia ||
            settings.HideTrailingContainerWhenNoMedia != Current.Window.HideTrailingContainerWhenNoMedia)
        {
            changedSections |= SettingsSection.General;
        }

        Current = Current with { Window = settings };
        SynchronizeLegacyLayoutIfUncustomized(wasLegacyLayout);
        if (settings.LengthScalePercent != previousWindow.LengthScalePercent ||
            settings.ThicknessScalePercent != previousWindow.ThicknessScalePercent)
        {
            SynchronizeLayoutSurfaceScale(settings);
        }
        Publish(changedSections);
    }

    public void UpdateLayout(LayoutDocument layout)
    {
        var normalized = LayoutDocumentNormalizer.Normalize(layout);
        if (normalized == Current.Layout)
        {
            return;
        }

        LayoutSettingsService.Save(normalized);
        Current = Current with { Layout = normalized };
        Publish(SettingsSection.Layout);
    }

    public void ApplyLayoutWithoutSaving(LayoutDocument layout)
    {
        var normalized = LayoutDocumentNormalizer.Normalize(layout);
        if (normalized == Current.Layout) return;
        Current = Current with { Layout = normalized };
        Publish(SettingsSection.Layout);
    }

    public void SynchronizeLayout(LayoutDocument layout)
    {
        var normalized = LayoutDocumentNormalizer.Normalize(layout);
        if (normalized == Current.Layout)
        {
            return;
        }

        LayoutSettingsService.Save(normalized);
        Current = Current with { Layout = normalized };
    }

    public void SynchronizeWindow(WindowSettings settings)
    {
        settings = NoMediaPresentationService.NormalizeSettings(settings with { EdgeAutoCollapse = false });
        if (settings == Current.Window)
        {
            return;
        }

        WindowSettingsService.Save(settings);
        Current = Current with { Window = settings };
    }

    public void UpdatePlacement(PlacementSettings settings)
    {
        if (settings == Current.Placement)
        {
            return;
        }

        PlacementSettingsService.Save(settings);
        Current = Current with { Placement = settings };
        Publish(SettingsSection.Placement);
    }

    public void SynchronizePlacement(PlacementSettings settings)
    {
        if (settings == Current.Placement)
        {
            return;
        }

        PlacementSettingsService.Save(settings);
        Current = Current with { Placement = settings };
    }

    public void ResetAll()
    {
        MetricSettingsService.Save(MetricSettings.Default);
        ThemeSettingsService.Save(ThemeSettings.Default);
        FontSettingsService.Save(FontSettings.Default);
        LanguageSettingsService.Save(AppLanguage.FollowSystem);
        WindowSettingsService.Save(WindowSettings.Default);
        PlacementSettingsService.Save(PlacementSettings.Default);
        var layout = LayoutDefaultTemplates.LoadDocument();
        LayoutSettingsService.Save(layout);
        Current = new ApplicationSettings(
            MetricSettings.Default,
            ThemeSettings.Default,
            FontSettings.Default,
            AppLanguage.FollowSystem,
            WindowSettings.Default,
            PlacementSettings.Default,
            layout);
        Publish(SettingsSection.All);
    }

    public void ApplyImportedConfiguration(
        ConfigurationExportSettings? settings,
        LayoutDocument? layout)
    {
        var changedSections = SettingsSection.None;
        var next = Current;

        if (settings is not null)
        {
            var normalizedWindow = NoMediaPresentationService.NormalizeSettings(
                settings.Window with { EdgeAutoCollapse = false });
            var normalizedFont = settings.Font with
            {
                Weight = FontSettings.NormalizeWeight(settings.Font.Weight)
            };

            MetricSettingsService.Save(settings.Metrics);
            ThemeSettingsService.Save(settings.Theme);
            FontSettingsService.Save(normalizedFont);
            LanguageSettingsService.Save(settings.Language);
            WindowSettingsService.Save(normalizedWindow);
            PlacementSettingsService.Save(settings.Placement);

            next = next with
            {
                Metrics = settings.Metrics,
                Theme = settings.Theme,
                Font = normalizedFont,
                Language = settings.Language,
                Window = normalizedWindow,
                Placement = settings.Placement
            };
            changedSections |= SettingsSection.General |
                SettingsSection.Window |
                SettingsSection.Placement |
                SettingsSection.Appearance |
                SettingsSection.Interaction |
                SettingsSection.Performance |
                SettingsSection.Font |
                SettingsSection.Language;
        }

        if (layout is not null)
        {
            var normalizedLayout = LayoutDocumentNormalizer.Normalize(layout);
            LayoutSettingsService.Save(normalizedLayout);
            next = next with { Layout = normalizedLayout };
            changedSections |= SettingsSection.Layout;
        }

        if (changedSections == SettingsSection.None)
        {
            return;
        }

        Current = next;
        Publish(changedSections);
    }

    /// <summary>
    /// Synchronize legacy options only while the document still matches their generated defaults.
    /// </summary>
    private void SynchronizeLegacyLayoutIfUncustomized(bool wasLegacyLayout)
    {
        if (!wasLegacyLayout)
        {
            return;
        }

        var layout = LayoutDefaultTemplates.LoadDocument();
        LayoutSettingsService.Save(layout);
        Current = Current with { Layout = layout };
    }

    /// <summary>
    /// Preserve an edited layout tree while keeping window-level scales effective for both profiles.
    /// </summary>
    private void SynchronizeLayoutSurfaceScale(WindowSettings window)
    {
        var layout = Current.Layout;
        var updated = layout with
        {
            Horizontal = layout.Horizontal with
            {
                Surface = layout.Horizontal.Surface with
                {
                    LengthScalePercent = window.LengthScalePercent,
                    ThicknessScalePercent = window.ThicknessScalePercent
                }
            },
            Vertical = layout.Vertical with
            {
                Surface = layout.Vertical.Surface with
                {
                    LengthScalePercent = window.LengthScalePercent,
                    ThicknessScalePercent = window.ThicknessScalePercent
                }
            }
        };
        updated = LayoutDocumentNormalizer.Normalize(updated);
        if (updated == layout)
        {
            return;
        }

        LayoutSettingsService.Save(updated);
        Current = Current with { Layout = updated };
    }

    private bool IsLegacyLayout(WindowSettings window, MetricSettings metrics)
    {
        try
        {
            return Current.Layout == LayoutDefaultTemplates.LoadDocument();
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("legacy-layout-compare", exception);
            return false;
        }
    }

    private void Publish(SettingsSection sections)
    {
        Changed?.Invoke(this, new SettingsChangedEventArgs(Current, sections));
    }
}
