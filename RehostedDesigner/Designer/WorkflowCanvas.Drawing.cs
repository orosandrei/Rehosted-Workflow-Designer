// Adapted from the workflow designer view in lextudio/opendevelop-addins (MIT). See THIRD-PARTY-NOTICES.md.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using RehostedWorkflowDesigner.Engine;
using RehostedWorkflowDesigner.Helpers;
using Polygon = System.Windows.Shapes.Polygon;

#nullable enable

namespace RehostedWorkflowDesigner.Designer
{
    /// <summary>The boxes for activities, and dragging and dropping them.</summary>
    public sealed partial class WorkflowCanvas
    {
        static readonly Brush Ink = Solid(0x1E, 0x1E, 0x1E);
        static readonly Brush HintInk = Solid(0x70, 0x70, 0x70);
        static readonly Brush HeaderFill = Solid(0xEF, 0xF1, 0xF4);
        static readonly Brush SelectedHeaderFill = Solid(0xCF, 0xE3, 0xF8);
        static readonly Brush PausedHeaderFill = Solid(0xFF, 0xE0, 0x8A);
        static readonly Brush Edge = Solid(0xA5, 0xAF, 0xBA);
        static readonly Brush SelectedEdge = Solid(0x1F, 0x6F, 0xC4);
        static readonly Brush PausedEdge = Solid(0xD9, 0x8C, 0x00);
        static readonly Brush ErrorEdge = Solid(0xD0, 0x3A, 0x2B);
        static readonly Brush ConnectorInk = Solid(0x8A, 0x96, 0xA3);
        static readonly Brush DropFill = Solid(0xD5, 0xE9, 0xFC);

        static Brush Solid(byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
            brush.Freeze();
            return brush;
        }

        /// <summary>The parts of a box that show its state.</summary>
        sealed record BoxParts(Border Header, FrameworkElement Breakpoint, FrameworkElement Problem);

        Border Box(DesignerElementNode node)
        {
            var isCollapsed = collapsed.Contains(node.Id) && node.Id != drillRootId;
            var parts = Header(node, isCollapsed);
            var stack = new StackPanel();
            stack.Children.Add(parts.Header);
            if (!isCollapsed) {
                foreach (var row in PropertyRows(node)) stack.Children.Add(row);
                if (Body(node) is { } body) stack.Children.Add(body);
            }

            var border = new Border {
                BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Background = Brushes.White,
                Margin = new Thickness(4), MinWidth = 170, HorizontalAlignment = HorizontalAlignment.Center, Child = stack, Tag = parts,
                ContextMenu = BuildContextMenu(node)
            };
            TextElement.SetForeground(border, Ink);
            border.MouseLeftButtonDown += (_, e) => {
                Focus(); // first, so that a value still being edited is applied
                ClickSelect(node);
                if (e.ClickCount == 2) OpenNode(node);
                else BeginDrag(node, e);
                e.Handled = true;
            };
            border.MouseRightButtonDown += (_, e) => {
                Focus();
                if (!selectedIds.Contains(node.Id)) Select(new[] { node.Id });
                e.Handled = true;
            };
            if (IsContainer(node)) {
                border.AllowDrop = true;
                border.DragOver += (_, e) => CheckDrop(e, node.Id, null);
                border.Drop += (_, e) => DropOn(e, node.Id, -1, null);
            }
            boxesById[node.Id] = border;
            return border;
        }

        void OpenNode(DesignerElementNode node)
        {
            if (IsContainer(node) && node.Id != drillRootId) ShowOnly(node);
            else if (EditableExpressions(node).Any()) ShowExpressionEditor(node, null);
        }

        FrameworkElement? Body(DesignerElementNode node)
        {
            if (node.Type == "Flowchart") return FlowchartGraph(node);
            if (node.Type == "StateMachine") return StateMachineGraph(node);
            var children = node.Children.Where(child => !child.IsInternal).ToList();
            if (children.Count == 0 && !IsContainer(node)) return null;

            // Branches that run side by side, or of which one runs, are drawn side by side.
            var isHorizontal = node.Type is "Parallel" or "If" or "Pick";
            var panel = new StackPanel { Orientation = isHorizontal ? Orientation.Horizontal : Orientation.Vertical, Margin = new Thickness(6, 4, 6, 6), HorizontalAlignment = HorizontalAlignment.Center };
            if (node.Type is "Sequence" or "Parallel") {
                for (var index = 0; index <= children.Count; index++) {
                    panel.Children.Add(DropGap(node.Id, index, children.Count, isHorizontal));
                    if (index < children.Count) panel.Children.Add(Box(children[index]));
                }
                return panel;
            }

            // Named properties, in the order Then - Else, Trigger - Action, Try - Finally.
            var slots = node.EmptySlots.Select(slot => (Name: slot, Child: (DesignerElementNode?)null))
                .Concat(children.Where(child => child.Role.Length > 0).Select(child => (Name: child.Role, Child: (DesignerElementNode?)child)))
                .OrderBy(slot => Array.IndexOf(SlotOrder, slot.Name)).ToList();
            foreach (var (name, child) in slots.Where(slot => slot.Name != "Finally")) panel.Children.Add(Slot(node, name, child));
            foreach (var child in children.Where(child => child.Role.Length == 0)) panel.Children.Add(Box(child));
            foreach (var (name, child) in slots.Where(slot => slot.Name == "Finally")) panel.Children.Add(Slot(node, name, child));
            if (panel.Children.Count == 0) panel.Children.Add(DropHint(node.Id, null, BareType(node.Type) switch { "Pick" => "Drop a Pick Branch here", "Switch" => "Drop a Switch Case here", _ => "Drop activity here" }));
            return panel;
        }

        static readonly string[] SlotOrder = { "Entry", "Exit", "Trigger", "Action", "Then", "Else", "Try", "Body", "Finally" };

        FrameworkElement Slot(DesignerElementNode owner, string name, DesignerElementNode? child)
        {
            var panel = new StackPanel { Margin = new Thickness(2) };
            panel.Children.Add(new TextBlock { Text = name, Foreground = HintInk, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center });
            panel.Children.Add(child == null ? DropHint(owner.Id, name, "Drop activity here") : Box(child));
            return panel;
        }

        FrameworkElement DropHint(string parentId, string? slot, string text)
        {
            var hint = new Border {
                BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Background = Brushes.WhiteSmoke, Margin = new Thickness(4), Padding = new Thickness(12, 8, 12, 8),
                Child = new TextBlock { Text = text, FontStyle = FontStyles.Italic, Foreground = HintInk, HorizontalAlignment = HorizontalAlignment.Center }
            };
            MakeDropTarget(hint, Brushes.WhiteSmoke, parentId, -1, slot);
            return hint;
        }

        /// <summary>The space before, between and after the activities of a list. It takes drops for its position.</summary>
        FrameworkElement DropGap(string parentId, int index, int count, bool isHorizontal)
        {
            if (count == 0) return DropHint(parentId, null, "Drop activity here");
            var gap = new Border { Background = Brushes.Transparent, MinHeight = isHorizontal ? 40 : 14, MinWidth = isHorizontal ? 14 : 120 };
            if (!isHorizontal && index > 0 && index < count)
                gap.Child = new Polygon { Points = new PointCollection { new Point(0, 0), new Point(10, 0), new Point(5, 7) }, Fill = ConnectorInk, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            MakeDropTarget(gap, Brushes.Transparent, parentId, index, null);
            return gap;
        }

        void MakeDropTarget(Border target, Brush normal, string parentId, int index, string? slot)
        {
            target.AllowDrop = true;
            target.DragOver += (_, e) => { CheckDrop(e, parentId, slot); if (e.Effects != DragDropEffects.None) target.Background = DropFill; };
            target.DragLeave += (_, _) => target.Background = normal;
            target.Drop += (_, e) => { target.Background = normal; DropOn(e, parentId, index, slot); };
        }

        BoxParts Header(DesignerElementNode node, bool isCollapsed)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            if (IsContainer(node) && node.Id != drillRootId) {
                var chevron = new TextBlock { Text = isCollapsed ? "▸" : "▾", Foreground = HintInk, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, ToolTip = isCollapsed ? "Expand" : "Collapse" };
                chevron.MouseLeftButtonDown += (_, e) => { if (!collapsed.Remove(node.Id)) collapsed.Add(node.Id); Rebuild(); e.Handled = true; };
                header.Children.Add(chevron);
            }
            var breakpoint = new System.Windows.Shapes.Ellipse { Width = 11, Height = 11, Fill = ErrorEdge, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Breakpoint" };
            header.Children.Add(breakpoint);
            if (TryFindResource("Icon." + IconName(node.Type)) is ImageSource icon)
                header.Children.Add(new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            header.Children.Add(new TextBlock { Text = HeaderText(node), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var problem = new TextBlock { Text = " !", Foreground = ErrorEdge, FontWeight = FontWeights.Black, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            header.Children.Add(problem);
            var band = new Border { Background = HeaderFill, BorderBrush = Edge, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 5, 8, 5), Child = header };
            return new BoxParts(band, breakpoint, problem);
        }

        internal static string IconName(string type) => BareType(type) switch {
            "Sequence" => "Sequence",
            "Parallel" or "ParallelForEach" => "Parallel",
            "While" or "DoWhile" or "ForEach" or "ForEachBody" or "ParallelForEachBody" => "Loop",
            "If" or "FlowDecision" or "Switch" or "SwitchCase" or "SwitchDefault" or "Pick" or "PickBranch" => "Decision",
            "TryCatch" or "Catch" or "Throw" or "Rethrow" => "TryCatch",
            "StateMachine" or "State" => "State",
            "Transition" => "Transition",
            "Flowchart" => "Flowchart",
            "Assign" => "Assign",
            "WriteLine" => "Text",
            "Delay" => "Time",
            _ => "Activity"
        };

        internal static string HeaderText(DesignerElementNode node) => string.IsNullOrWhiteSpace(node.Name) ? BareType(node.Type) : node.Name!;

        /// <summary>The values an activity has, so that the diagram can be read without selecting every box.</summary>
        IEnumerable<FrameworkElement> PropertyRows(DesignerElementNode node)
        {
            foreach (var property in node.Properties) {
                if (property.Name.StartsWith('$') || string.IsNullOrWhiteSpace(property.Value) || property.Name is "ValidateUnconnectedNodes" or "IsFinal") continue;
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 3, 8, 3) };
                row.Children.Add(new TextBlock { Text = property.DisplayName, Foreground = HintInk, Margin = new Thickness(0, 0, 8, 0) });
                row.Children.Add(new TextBlock { Text = property.Value.ReplaceLineEndings(" "), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260, ToolTip = property.Value });
                yield return row;
            }
        }

        /// <summary>Shows selection, breakpoints, problems and the paused activity without drawing everything again.</summary>
        void UpdateBoxes()
        {
            foreach (var (id, box) in boxesById) {
                var isPaused = id == pausedId;
                var isSelected = selectedIds.Contains(id);
                validationMarkers.TryGetValue(id, out var problem);
                box.BorderBrush = isPaused ? PausedEdge : isSelected ? SelectedEdge : problem != null ? ErrorEdge : Edge;
                if (box.Tag is not BoxParts parts) continue;
                parts.Header.Background = isPaused ? PausedHeaderFill : isSelected ? SelectedHeaderFill : HeaderFill;
                parts.Breakpoint.Visibility = breakpoints.Contains(id) ? Visibility.Visible : Visibility.Collapsed;
                parts.Problem.Visibility = problem != null ? Visibility.Visible : Visibility.Collapsed;
                parts.Problem.ToolTip = problem?.Message;
            }
        }

        void BeginRename(DesignerElementNode node)
        {
            if (node.Properties.All(property => property.Name != "$displayName")) return;
            if (Prompt("Rename", "Name", node.Name ?? "") is { } name && name != node.Name) SetProperty(node.Id, "$displayName", name);
        }

        ContextMenu BuildContextMenu(DesignerElementNode node)
        {
            var menu = new ContextMenu();
            void Item(string header, Action action, string gesture = "")
            {
                var item = new MenuItem { Header = header, InputGestureText = gesture };
                item.Click += (_, _) => action();
                menu.Items.Add(item);
            }
            menu.Opened += (_, _) => {
                menu.Items.Clear();
                if (EditableExpressions(node).Any()) Item("Edit Expression…", () => ShowExpressionEditor(node, null), "Enter");
                if (IsContainer(node) && node.Id != drillRootId) Item("Open", () => ShowOnly(node));
                Item("Rename…", () => BeginRename(node), "F2");
                menu.Items.Add(new Separator());
                Item("Cut", () => ApplicationCommands.Cut.Execute(null, this), "Ctrl+X");
                Item("Copy", CopySelected, "Ctrl+C");
                Item("Paste", Paste, "Ctrl+V");
                Item("Duplicate", Duplicate, "Ctrl+D");
                Item("Delete", DeleteSelected, "Del");
                var parent = ParentOf(node.Id);
                if (parent?.Type is "Sequence" or "Parallel") {
                    menu.Items.Add(new Separator());
                    Item("Move Up", () => MoveSelected(-1), "Alt+Up");
                    Item("Move Down", () => MoveSelected(1), "Alt+Down");
                }
                AddGraphItems(node, parent, Item, () => menu.Items.Add(new Separator()));
                menu.Items.Add(new Separator());
                Item(breakpoints.Contains(node.Id) ? "Remove Breakpoint" : "Set Breakpoint", ToggleBreakpoint, "F9");
            };
            menu.Items.Add(new MenuItem()); // an empty menu would not open
            return menu;
        }

        #region Drag and drop

        DesignerElementNode? pressedNode;
        Point pressedAt;
        FrameworkElement? movingNode;
        Point movingFrom;

        void BeginDrag(DesignerElementNode node, MouseButtonEventArgs e)
        {
            if (node.Id.Length == 0 || node.Id == drillRootId) return;
            pressedNode = node;
            pressedAt = e.GetPosition(surface);
        }

        void BuildDragHandling()
        {
            PreviewMouseMove += (_, e) => {
                if (e.LeftButton != MouseButtonState.Pressed) { pressedNode = null; return; }
                var offset = e.GetPosition(surface) - pressedAt;
                if (movingNode != null) { MoveGraphNode(offset); e.Handled = true; return; }
                if (pressedNode is not { } node) return;
                if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                if (positions.TryGetValue(node.Id, out movingFrom) && boxesById.TryGetValue(node.Id, out var box) && box.Parent is Canvas) {
                    // Steps and states stay in their diagram, so dragging changes their place in it.
                    movingNode = box;
                    CaptureMouse();
                } else {
                    pressedNode = null;
                    DragDrop.DoDragDrop(this, new DataObject(ElementDragFormat, node.Id), DragDropEffects.Move);
                }
                e.Handled = true;
            };
            PreviewMouseLeftButtonUp += (_, e) => {
                pressedNode = null;
                if (movingNode == null) return;
                movingNode = null;
                ReleaseMouseCapture();
                Rebuild();
                Edited?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
            };
        }

        void MoveGraphNode(Vector offset)
        {
            const double grid = 10;
            var position = new Point(Math.Max(0, Math.Round((movingFrom.X + offset.X) / grid) * grid), Math.Max(0, Math.Round((movingFrom.Y + offset.Y) / grid) * grid));
            positions[pressedNode!.Id] = position;
            Canvas.SetLeft(movingNode!, position.X);
            Canvas.SetTop(movingNode!, position.Y);
        }

        void CheckDrop(DragEventArgs e, string parentId, string? slot)
        {
            e.Effects = e.Data.GetDataPresent(typeof(DesignerToolboxItemInfo)) ? DragDropEffects.Copy
                : e.Data.GetData(ElementDragFormat) is string id && id != parentId && !IsInside(parentId, id) ? DragDropEffects.Move
                : DragDropEffects.None;
            e.Handled = true;
        }

        void DropOn(DragEventArgs e, string parentId, int index, string? slot)
        {
            e.Handled = true;
            Action? action = null;
            if (e.Data.GetData(typeof(DesignerToolboxItemInfo)) is DesignerToolboxItemInfo item) {
                dropPoint = GraphPoint(e, parentId);
                action = () => Add(item, parentId, index, slot);
            } else if (e.Data.GetData(ElementDragFormat) is string id && id != parentId && !IsInside(parentId, id))
                action = () => Edit(() => session.MoveElement(id, parentId, index, slot), selectResult: true);
            // After the drag has ended: adding may open a dialog, and drawing again removes the drop target.
            if (action != null) Dispatcher.BeginInvoke(() => { Focus(); action(); dropPoint = null; });
        }

        #endregion
    }
}
