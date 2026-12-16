using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Limity.Models;

namespace Limity;

public static class RoutingUi
{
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