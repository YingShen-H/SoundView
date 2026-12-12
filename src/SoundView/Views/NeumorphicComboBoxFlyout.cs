using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;

namespace SoundView.App.Views;

internal static class NeumorphicComboBoxFlyout
{
    private static readonly ConditionalWeakTable<ComboBox, Flyout> OpenFlyouts = new();

    public static Flyout Show(ComboBox combo, bool hideVerticalScrollBar = false)
    {
        Close(combo);

        var lightTheme = combo.ActualTheme == ElementTheme.Light;
        var transparent = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        var surfaceBrush = new SolidColorBrush(lightTheme
            ? Color.FromArgb(0xCC, 0xEE, 0xF3, 0xF9)
            : Color.FromArgb(0xCC, 0x18, 0x25, 0x38));
        var surfaceBorderBrush = new SolidColorBrush(lightTheme
            ? Color.FromArgb(0x2E, 0x64, 0x74, 0x8B)
            : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        var selectedBorderBrush = new SolidColorBrush(lightTheme
            ? Color.FromArgb(0x22, 0x64, 0x74, 0x8B)
            : Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
        var normalForeground = new SolidColorBrush(lightTheme
            ? Color.FromArgb(0xFF, 0x47, 0x55, 0x69)
            : Color.FromArgb(0xFF, 0xE2, 0xE8, 0xF0));
        var selectedForeground = new SolidColorBrush(Color.FromArgb(0xFF, 0x02, 0x84, 0xC7));
        var selectedBrush = new SolidColorBrush(lightTheme
            ? Color.FromArgb(0xA4, 0xFA, 0xFC, 0xFF)
            : Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
        var hoverBrush = new SolidColorBrush(lightTheme
            ? Color.FromArgb(0x64, 0xFA, 0xFC, 0xFF)
            : Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));

        var list = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
            Orientation = Orientation.Vertical,
        };
        var scrollViewer = new ScrollViewer
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MaxHeight = 270,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = hideVerticalScrollBar
                ? ScrollBarVisibility.Hidden
                : ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Enabled,
            Content = list,
        };
        Flyout? flyout = null;

        var selectedItem = combo.SelectedItem;
        foreach (var itemData in EnumerateItems(combo))
        {
            var isSelected = Equals(selectedItem, itemData);
            var text = new TextBlock
            {
                Text = GetDisplayText(combo, itemData),
                FontFamily = new FontFamily("Segoe UI Variable Text"),
                FontSize = combo.FontSize > 0 ? combo.FontSize : 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = isSelected ? selectedForeground : normalForeground,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var check = new FontIcon
            {
                Glyph = "\uE73E",
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                FontSize = 12,
                Foreground = selectedForeground,
                Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var contentGrid = new Grid { ColumnSpacing = 10 };
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(check, 1);
            contentGrid.Children.Add(text);
            contentGrid.Children.Add(check);

            var rowSurface = new Border
            {
                Height = 38,
                Padding = new Thickness(12, 0, 11, 0),
                Background = isSelected ? selectedBrush : transparent,
                BorderBrush = isSelected ? selectedBorderBrush : transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Child = contentGrid,
            };
            var itemContainer = new ListViewItem
            {
                Padding = new Thickness(0),
                Margin = new Thickness(0, 1, 0, 1),
                MinHeight = 38,
                Background = transparent,
                BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = rowSurface,
            };
            itemContainer.PointerEntered += (_, _) =>
            {
                if (!isSelected)
                {
                    rowSurface.Background = hoverBrush;
                }
            };
            itemContainer.PointerExited += (_, _) =>
            {
                if (!isSelected)
                {
                    rowSurface.Background = transparent;
                }
            };
            itemContainer.Tapped += (_, _) =>
            {
                combo.SelectedItem = itemData;
                flyout!.Hide();
            };
            itemContainer.KeyDown += (_, args) =>
            {
                if (args.Key == VirtualKey.Enter || args.Key == VirtualKey.Space)
                {
                    combo.SelectedItem = itemData;
                    flyout!.Hide();
                    args.Handled = true;
                }
            };
            list.Children.Add(itemContainer);
        }

        var comboWidth = Math.Max(1d, combo.ActualWidth);
        var surface = new Border
        {
            Width = comboWidth,
            MinWidth = comboWidth,
            MaxWidth = comboWidth,
            MaxHeight = 282,
            Padding = new Thickness(5),
            Background = surfaceBrush,
            BorderBrush = surfaceBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9.5),
            Child = scrollViewer,
            Shadow = new ThemeShadow(),
            Translation = new Vector3(0, 0, 24),
        };

        var presenterStyle = new Style(typeof(FlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(Control.BackgroundProperty, transparent));
        presenterStyle.Setters.Add(new Setter(Control.BorderBrushProperty, transparent));
        presenterStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        presenterStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        presenterStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(9.5)));
        presenterStyle.Setters.Add(new Setter(Control.MinWidthProperty, comboWidth));
        presenterStyle.Setters.Add(new Setter(Control.MaxWidthProperty, comboWidth));
        presenterStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        if (hideVerticalScrollBar)
        {
            // FlyoutPresenter has its own template ScrollViewer in addition to
            // the list ScrollViewer above. Hide that visual scrollbar too while
            // leaving the presenter scrollable by wheel, touch, and keyboard.
            presenterStyle.Setters.Add(new Setter(
                ScrollViewer.VerticalScrollBarVisibilityProperty,
                ScrollBarVisibility.Hidden));
            presenterStyle.Setters.Add(new Setter(
                ScrollViewer.VerticalScrollModeProperty,
                ScrollMode.Enabled));
            presenterStyle.Setters.Add(new Setter(
                ScrollViewer.HorizontalScrollBarVisibilityProperty,
                ScrollBarVisibility.Hidden));
            presenterStyle.Setters.Add(new Setter(
                ScrollViewer.HorizontalScrollModeProperty,
                ScrollMode.Disabled));
        }

        flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            Content = surface,
            FlyoutPresenterStyle = presenterStyle,
        };
        OpenFlyouts.Add(combo, flyout);
        flyout.Closed += (_, _) => OpenFlyouts.Remove(combo);

        flyout.ShowAt(combo);
        return flyout!;
    }

    public static void Close(ComboBox combo)
    {
        if (OpenFlyouts.TryGetValue(combo, out var flyout))
        {
            flyout.Hide();
            OpenFlyouts.Remove(combo);
        }
    }

    public static void CloseAll(DependencyObject root)
    {
        if (root is ComboBox combo)
        {
            Close(combo);
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            CloseAll(VisualTreeHelper.GetChild(root, index));
        }
    }

    private static IEnumerable<object?> EnumerateItems(ComboBox combo)
    {
        if (combo.ItemsSource is IEnumerable source)
        {
            foreach (var item in source)
            {
                yield return item;
            }

            yield break;
        }

        foreach (var item in combo.Items)
        {
            yield return item;
        }
    }

    private static string GetDisplayText(ComboBox combo, object? item)
    {
        if (item is null)
        {
            return string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(combo.DisplayMemberPath))
        {
            var property = item.GetType().GetProperty(
                combo.DisplayMemberPath,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
            if (property?.GetValue(item) is object value)
            {
                return value.ToString() ?? string.Empty;
            }
        }

        return item.ToString() ?? string.Empty;
    }
}
