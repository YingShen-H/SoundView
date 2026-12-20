using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AFMedia.Models;
using AFMedia.Services;
using SoundView.Shared;
using Loc = AFMedia.Services.Localization;

namespace AFMedia.Settings;

/// <summary>
/// 可搜索的应用选择窗：从只读应用目录里挑一个候选，把它的进程名交回调用方。
/// Searchable application picker: picks one candidate from the read-only catalog and
/// hands its process name back to the caller.
/// </summary>
internal sealed class ApplicationPickerWindow : Window
{
    private readonly ApplicationCatalogService _catalog = new();
    private readonly HashSet<string> _existingProcessNames;
    private readonly ThemeSettings _theme;
    private readonly SystemThemeService? _themeService;
    private readonly TextBox _search;
    private readonly ListView _list;
    private readonly TextBlock _status;
    private readonly TextBlock _warning;
    private readonly Button _add;
    private readonly CancellationTokenSource _loadCancellation = new();
    private HwndSource? _windowSource;
    private PickerRow[] _rows = [];
    private bool _isLoaded;
    private bool _isClosed;
    private bool _backdropRefreshQueued;

    public ApplicationPickerWindow(
        Window owner,
        IEnumerable<string> existingProcessNames,
        ThemeSettings theme)
    {
        _existingProcessNames = new HashSet<string>(existingProcessNames, StringComparer.OrdinalIgnoreCase);
        _theme = theme;
        _themeService = (Application.Current as App)?.ThemeService;
        if (_themeService is not null)
        {
            _themeService.ThemeApplied += ThemeService_OnThemeApplied;
        }

        Owner = owner;
        Title = Loc.Get("Settings.AppPicker.Title");
        Width = 780;
        Height = 560;
        MinWidth = 620;
        MinHeight = 420;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "MenuBackgroundBrush");
        Foreground = owner.Foreground;
        FontFamily = owner.FontFamily;
        SetResourceReference(FontWeightProperty, "SettingsTextFontWeight");

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });      // header
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });      // search
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // list
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });      // status
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });      // warning
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });      // buttons

        var header = new TextBlock
        {
            Text = Loc.Get("Settings.AppPicker.Title"),
            Margin = new Thickness(0, 0, 0, 8)
        };
        header.SetResourceReference(TextBlock.FontWeightProperty, "SettingsDisplayFontWeight");
        root.Children.Add(header);

        _search = new TextBox
        {
            Margin = new Thickness(0, 0, 0, 8),
            ToolTip = Loc.Get("Settings.AppPicker.SearchPlaceholder")
        };
        _search.TextChanged += (_, _) => ApplyFilter();
        _search.KeyDown += Search_OnKeyDown;
        root.Children.Add(_search);
        Grid.SetRow(_search, 1);

        _list = new ListView
        {
            Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(1)
        };
        var columns = new GridView();
        columns.Columns.Add(new GridViewColumn
        {
            Header = Loc.Get("Settings.AppPicker.ColumnName"),
            Width = 330,
            DisplayMemberBinding = new Binding(nameof(PickerRow.DisplayName))
        });
        columns.Columns.Add(new GridViewColumn
        {
            Header = Loc.Get("Settings.AppPicker.ColumnProcess"),
            Width = 220,
            DisplayMemberBinding = new Binding(nameof(PickerRow.ProcessName))
        });
        columns.Columns.Add(new GridViewColumn
        {
            Header = Loc.Get("Settings.AppPicker.ColumnSource"),
            Width = 150,
            DisplayMemberBinding = new Binding(nameof(PickerRow.SourceLabel))
        });
        _list.View = columns;
        _list.SelectionChanged += (_, _) => UpdateWarning();
        _list.MouseDoubleClick += (_, _) => Accept();
        _list.KeyDown += List_OnKeyDown;
        root.Children.Add(_list);
        Grid.SetRow(_list, 2);

        _status = new TextBlock
        {
            Text = Loc.Get("Settings.AppPicker.Loading"),
            Margin = new Thickness(0, 0, 0, 6),
            TextWrapping = TextWrapping.Wrap
        };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "MenuSecondaryTextBrush");
        root.Children.Add(_status);
        Grid.SetRow(_status, 3);

        _warning = new TextBlock
        {
            Text = Loc.Get("Settings.AppPicker.LauncherWarning"),
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 0, 0, 6),
            TextWrapping = TextWrapping.Wrap
        };
        _warning.SetResourceReference(TextBlock.ForegroundProperty, "MenuSecondaryTextBrush");
        root.Children.Add(_warning);
        Grid.SetRow(_warning, 4);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var chooseFile = new Button
        {
            Content = Loc.Get("Settings.AppPicker.ChooseFile"),
            MinWidth = 128,
            Margin = new Thickness(0, 0, 8, 0)
        };
        chooseFile.Click += (_, _) => ChooseFile();
        var cancel = new Button
        {
            Content = Loc.Get("Settings.Common.Cancel"),
            MinWidth = 84,
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        };
        // 目录还在扫描时不允许确认，避免用户在空列表上点“添加”却什么都没发生。
        // Confirm stays disabled while the catalog is still being scanned, so pressing Add on an
        // empty list can never look like a no-op.
        _add = new Button
        {
            Content = Loc.Get("Settings.AppPicker.Add"),
            MinWidth = 84,
            IsDefault = true,
            IsEnabled = false
        };
        _add.Click += (_, _) => Accept();
        buttons.Children.Add(chooseFile);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_add);
        root.Children.Add(buttons);
        Grid.SetRow(buttons, 5);

        Content = root;
        Loaded += OnLoaded;
        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
    }

    /// <summary>用户确认的进程名；取消时为 null。</summary>
    public string? SelectedProcessName { get; private set; }

    private void ApplyMenuBackdrop()
    {
        var policy = _themeService?.BackdropPolicy ?? SystemBackdropPolicy.Capture();
        var enabled = MenuBackdropService.ShouldEnable(
            _theme,
            _themeService?.IsHighContrast == true,
            policy);

        // Surface first so the first rendered frame already matches the backdrop state.
        Background = enabled
            ? Brushes.Transparent
            : (Brush)FindResource("MenuBackgroundBrush");

        var applied = MenuBackdropService.Apply(
            this,
            enabled,
            _themeService?.MenuUsesLightTheme ?? false,
            policy);

        if (!applied)
        {
            Background = (Brush)FindResource("MenuBackgroundBrush");
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        _windowSource = HwndSource.FromHwnd(handle);
        _windowSource?.AddHook(WindowMessageHook);
        ApplyMenuBackdrop();
    }

    private nint WindowMessageHook(
        nint hwnd,
        int message,
        nint wParam,
        nint lParam,
        ref bool handled)
    {
        if (SettingsWindowBackdropMessage.RequiresRefresh(message))
        {
            _themeService?.RefreshBackdropPolicy();
            QueueBackdropRefresh();
        }

        return nint.Zero;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        if (_themeService is not null)
        {
            _themeService.ThemeApplied -= ThemeService_OnThemeApplied;
        }
        _loadCancellation.Cancel();
        if (_windowSource is not null)
        {
            _windowSource.RemoveHook(WindowMessageHook);
            _windowSource = null;
        }

        SourceInitialized -= OnSourceInitialized;
        Closed -= OnClosed;
    }

    private void ThemeService_OnThemeApplied(object? sender, EventArgs e) => QueueBackdropRefresh();

    private void QueueBackdropRefresh()
    {
        if (_isClosed || !IsLoaded || _backdropRefreshQueued) return;
        _backdropRefreshQueued = true;
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Render,
            new Action(() =>
            {
                _backdropRefreshQueued = false;
                if (!_isClosed && IsLoaded) ApplyMenuBackdrop();
            }));
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _search.Focus();
        try
        {
            _rows = (await _catalog.LoadAsync(_loadCancellation.Token))
                .Select(entry => new PickerRow(
                    entry,
                    _existingProcessNames.Contains(entry.ProcessName),
                    GetSourceLabel(entry.Source)))
                .ToArray();
        }
        catch (OperationCanceledException)
        {
            // 窗口已关闭，扫描被取消：不再回写界面。
            // The window closed and the scan was cancelled, so nothing is written back to the UI.
            return;
        }
        catch (Exception exception)
        {
            DiagnosticsLogService.Write("application-picker-load", exception);
            _rows = [];
        }

        _isLoaded = true;
        _add.IsEnabled = true;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = _search.Text.Trim();
        var filtered = query.Length == 0
            ? _rows
            : _rows.Where(row =>
                    row.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    row.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToArray();

        _list.ItemsSource = filtered;
        _status.Text = _rows.Length == 0
            ? Loc.Get("Settings.AppPicker.Empty")
            : filtered.Length == 0
                ? Loc.Get("Settings.AppPicker.NoMatch")
                : string.Empty;

        UpdateWarning();
    }

    private void UpdateWarning()
    {
        var showWarning = _list.SelectedItem is PickerRow { Entry.IsLauncher: true };
        _warning.Visibility = showWarning ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Search_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        if (_list.Items.Count == 0)
        {
            return;
        }

        _list.SelectedIndex = 0;
        if (_list.Items.Count == 1)
        {
            Accept();
            return;
        }

        _list.Focus();
    }

    private void List_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Accept();
        }
    }

    private void ChooseFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Loc.Get("Settings.AppPicker.ExecutableFilter"),
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var processName = Path.GetFileNameWithoutExtension(dialog.FileName);
        if (string.IsNullOrWhiteSpace(processName))
        {
            return;
        }

        if (!ConfirmAmbiguousProcessName(processName, ApplicationCatalogService.IsLauncherExecutable(processName)))
        {
            return;
        }

        SelectedProcessName = processName;
        DialogResult = true;
    }

    private void Accept()
    {
        if (!_isLoaded || _list.SelectedItem is not PickerRow row)
        {
            return;
        }

        if (!ConfirmAmbiguousProcessName(row.Entry.ProcessName, row.Entry.IsLauncher))
        {
            return;
        }

        SelectedProcessName = row.Entry.ProcessName;
        DialogResult = true;
    }

    /// <summary>
    /// 启动器进程与通用名（Launcher/Client/Game…）会命中无关进程，因此确认一次再添加。
    /// Platform processes and bare generic names (Launcher, Client, Game…) also match unrelated
    /// processes, so the user confirms once before such a trigger is added.
    /// </summary>
    private bool ConfirmAmbiguousProcessName(string processName, bool isLauncher)
    {
        if (!isLauncher && !ApplicationCatalogService.IsGenericProcessName(processName))
        {
            return true;
        }

        return MessageBox.Show(
            this,
            Loc.Get("Settings.AppPicker.AmbiguousProcessConfirm", processName),
            Loc.Get("Settings.AppPicker.AmbiguousProcessConfirmTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private static string GetSourceLabel(ApplicationCatalogSource source)
    {
        return source switch
        {
            ApplicationCatalogSource.RecentlyRun => Loc.Get("Settings.AppPicker.SourceRecentlyRun"),
            ApplicationCatalogSource.AppPaths => Loc.Get("Settings.AppPicker.SourceAppPaths"),
            _ => Loc.Get("Settings.AppPicker.SourceStartMenu")
        };
    }

    /// <summary>列表行：显示名带上“已添加”标记，来源显示本地化文案。</summary>
    private sealed class PickerRow
    {
        public PickerRow(ApplicationCatalogEntry entry, bool alreadyAdded, string sourceLabel)
        {
            Entry = entry;
            DisplayName = alreadyAdded
                ? entry.DisplayName + "  ·  " + Loc.Get("Settings.AppPicker.AlreadyAdded")
                : entry.DisplayName;
            ProcessName = entry.ProcessName;
            SourceLabel = sourceLabel;
        }

        public ApplicationCatalogEntry Entry { get; }

        public string DisplayName { get; }

        public string ProcessName { get; }

        public string SourceLabel { get; }
    }
}
