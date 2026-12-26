using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Limity.Models;

namespace Limity;

public static class RoutingUi
{
    public static FrameworkElement BuildCodexFastModeSwitch(string mode, bool canManage, Func<bool, Task> save)
    {
        var title = Loc.T("S_Codex_FastMode");
        var tooltip = Loc.T(mode switch
        {
            "flex" => "S_Codex_FastModeFlexTip",
            "default" => "S_Codex_FastModeDefaultTip",
            "ultrafast" => "S_Codex_FastModeUltrafastTip",
            _ => "S_Codex_FastModeTip"
        });
        if (!canManage) tooltip += "\n" + Loc.T("S_Strategy_ReadOnlyTip");
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = tooltip
        };
        var label = new TextBlock
        {
            Text = title,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        label.SetResourceReference(TextBlock.FontSizeProperty, "AppFontSize11_5");
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiary");
        row.Children.Add(label);
        var toggle = new CodexFastModeToggle(save)
        {
            IsChecked = mode == "priority",
            IsEnabled = canManage,
            VerticalAlignment = VerticalAlignment.Center
        };
        toggle.SetResourceReference(FrameworkElement.StyleProperty, "ToggleSwitchStyle");
        AutomationProperties.SetName(toggle, title);
        row.Children.Add(toggle);
        return row;
    }

    private sealed class CodexFastModeToggle(Func<bool, Task> save) : ToggleButton
    {
        protected override async void OnToggle()
        {
            if (!IsEnabled) return;
            IsEnabled = false;
            try
            {
                // Both views rebuild from the server-confirmed routing state.
                await save(IsChecked != true);
            }
            finally
            {
                IsEnabled = true;
            }
        }
    }

    public static ContextMenu BuildMenu(string provider, RoutingState? routing, Action<string> onSelect)
    {
        var menu = new ContextMenu();
        menu.SetResourceReference(Control.FontFamilyProperty, UiFont.FamilyResourceKey);
        if (Application.Current?.TryFindResource("AppContextMenuStyle") is Style menuStyle)
            menu.Style = menuStyle;

        var current = routing?.StrategyFor(provider) ?? "";
        foreach (var option in RoutingCatalog.MenuOptions(provider, routing))
        {
            var item = new MenuItem();
            if (Application.Current?.TryFindResource("AppMenuItemStyle") is Style itemStyle)
                item.Style = itemStyle;

            bool selected = string.Equals(current, option.Value, StringComparison.OrdinalIgnoreCase);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var check = new TextBlock
            {
                Text = selected ? "\uE73E" : "",
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                FontSize = UiFont.Size(11),
                VerticalAlignment = VerticalAlignment.Center
            };
            check.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            grid.Children.Add(check);

            var texts = new StackPanel();
            var title = new TextBlock
            {
                Text = option.Title,
                FontSize = UiFont.Size(12),
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            texts.Children.Add(title);

            if (!string.IsNullOrWhiteSpace(option.Description))
            {
                var desc = new TextBlock
                {
                    Text = option.Description,
                    FontSize = UiFont.Size(10.5),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = UiFont.Size(280),
                    Margin = new Thickness(0, 1, 0, 0)
                };
                desc.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiary");
                texts.Children.Add(desc);
            }

            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);
            item.Header = grid;
            item.Click += (_, _) => onSelect(option.Value);
            menu.Items.Add(item);
        }
        return menu;
    }
}
