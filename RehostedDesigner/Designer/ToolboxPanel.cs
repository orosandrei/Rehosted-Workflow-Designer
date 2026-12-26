using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RehostedWorkflowDesigner.Engine;

#nullable enable

namespace RehostedWorkflowDesigner.Designer
{
    /// <summary>The activities that can be added, by category. Drag one onto the canvas, or double-click it.</summary>
    public sealed class ToolboxPanel : DockPanel
    {
        readonly TextBox filter = new() { Margin = new Thickness(4), ToolTip = "Filter the activities" };
        readonly TextBlock filterHint = new() { Text = "Search activities", Foreground = Brushes.Gray, IsHitTestVisible = false, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly StackPanel categories = new();
        readonly HashSet<string> closedCategories = new();
        IReadOnlyList<DesignerToolboxItemInfo> items = Array.Empty<DesignerToolboxItemInfo>();
        Point pressedAt;
        DesignerToolboxItemInfo? pressedItem;

        public ToolboxPanel()
        {
            var search = new Grid { Children = { filter, filterHint } };
            SetDock(search, Dock.Top);
            Children.Add(search);
            Children.Add(new ScrollViewer { Content = categories, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            filter.TextChanged += (_, _) => Refresh();
            PreviewMouseMove += (_, e) => {
                if (e.LeftButton != MouseButtonState.Pressed) { pressedItem = null; return; }
                if (pressedItem is not { } item) return;
                var offset = e.GetPosition(this) - pressedAt;
                if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                pressedItem = null;
                DragDrop.DoDragDrop(this, new DataObject(typeof(DesignerToolboxItemInfo), item), DragDropEffects.Copy);
            };
        }

        public event Action<DesignerToolboxItemInfo>? ItemChosen;

        public void Show(IReadOnlyList<DesignerToolboxItemInfo> newItems)
        {
            items = newItems;
            Refresh();
        }

        void Refresh()
        {
            var text = filter.Text.Trim();
            filterHint.Visibility = filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            categories.Children.Clear();
            foreach (var category in items.Where(item => item.DisplayName.Replace(" ", "").Contains(text.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)).GroupBy(item => item.Category)) {
                var list = new StackPanel();
                foreach (var item in category) list.Children.Add(Row(item));
                var expander = new Expander { Header = category.Key, FontWeight = FontWeights.SemiBold, IsExpanded = text.Length > 0 || !closedCategories.Contains(category.Key), Content = list, Margin = new Thickness(4, 2, 4, 2) };
                expander.Expanded += (_, _) => closedCategories.Remove(category.Key);
                expander.Collapsed += (_, _) => closedCategories.Add(category.Key);
                categories.Children.Add(expander);
            }
        }

        Border Row(DesignerToolboxItemInfo item)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            if (TryFindResource("Icon." + WorkflowCanvas.IconName(item.Name)) is ImageSource icon)
                content.Children.Add(new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) });
            content.Children.Add(new TextBlock { Text = item.DisplayName, FontWeight = FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
            var row = new Border { Background = Brushes.Transparent, Padding = new Thickness(14, 3, 4, 3), Child = content, ToolTip = item.Description.Length > 0 ? item.Description : item.DisplayName };
            row.MouseEnter += (_, _) => row.Background = Brushes.AliceBlue;
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonDown += (_, e) => {
                e.Handled = true;
                if (e.ClickCount == 2) { pressedItem = null; ItemChosen?.Invoke(item); return; }
                pressedItem = item;
                pressedAt = e.GetPosition(this);
            };
            return row;
        }
    }
}
