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
using Ellipse = System.Windows.Shapes.Ellipse;
using Line = System.Windows.Shapes.Line;
using Polygon = System.Windows.Shapes.Polygon;
using Polyline = System.Windows.Shapes.Polyline;

#nullable enable

namespace RehostedWorkflowDesigner.Designer
{
    /// <summary>Flowcharts and state machines: nodes at free positions, with arrows between them.</summary>
    public sealed partial class WorkflowCanvas
    {
        const double NodeWidth = 190;

        static readonly Brush NextColor = Solid(0x2B, 0x7A, 0x8C);
        static readonly Brush TrueColor = Solid(0x38, 0x8A, 0x34);
        static readonly Brush FalseColor = Solid(0xC0, 0x39, 0x2B);
        static readonly Brush TransitionColor = Solid(0x6B, 0x57, 0xA8);
        static readonly Brush GraphFill = Solid(0xFA, 0xFB, 0xFC);

        /// <summary>Where the user dropped a new element, while it is being added.</summary>
        Point? dropPoint;

        static string PropertyValue(DesignerElementNode node, string name) => node.Properties.FirstOrDefault(property => property.Name == name)?.Value ?? "";

        FrameworkElement FlowchartGraph(DesignerElementNode flowchart)
        {
            var nodes = flowchart.Children.Where(child => !child.IsInternal).ToList();
            var graph = CreateGraph(flowchart, nodes, "Drop activities and Flow Decisions here", out var rectangles);
            DrawStart(graph, rectangles, PropertyValue(flowchart, "$flowStartNode"));
            foreach (var node in nodes)
                foreach (var (property, label, color) in new[] { ("$flowNext", "", NextColor), ("$flowTrue", "True", TrueColor), ("$flowFalse", "False", FalseColor) })
                    if (rectangles.TryGetValue(PropertyValue(node, property), out var target)) DrawEdge(graph, rectangles[node.Id], target, color, label);
            foreach (var node in nodes) {
                var box = rectangles[node.Id];
                if (node.Type == "FlowDecision") {
                    AddHandle(graph, new Point(box.Left + box.Width * 0.25, box.Bottom), TrueColor, "Drag to the step for True", node.Id, target => session.ConnectFlowDecision(node.Id, target, trueBranch: true));
                    AddHandle(graph, new Point(box.Left + box.Width * 0.75, box.Bottom), FalseColor, "Drag to the step for False", node.Id, target => session.ConnectFlowDecision(node.Id, target, trueBranch: false));
                } else AddHandle(graph, new Point(box.Left + box.Width / 2, box.Bottom), NextColor, "Drag to the next step", node.Id, target => session.ConnectFlow(node.Id, target));
            }
            return graph;
        }

        FrameworkElement StateMachineGraph(DesignerElementNode stateMachine)
        {
            var states = stateMachine.Children.Where(child => child.Type == "State").ToList();
            var graph = CreateGraph(stateMachine, states, "Drop states here", out var rectangles);
            DrawStart(graph, rectangles, states.FirstOrDefault(state => PropertyValue(state, "$initial") == "True")?.Id ?? "");
            foreach (var state in states) {
                var drawn = new Dictionary<string, int>();
                foreach (var transition in state.Children.Where(child => child.Type == "Transition"))
                    if (PropertyValue(transition, "$target") is var targetId && rectangles.TryGetValue(targetId, out var target)) {
                        var number = drawn.GetValueOrDefault(targetId);
                        drawn[targetId] = number + 1;
                        DrawEdge(graph, rectangles[state.Id], target, TransitionColor, transition.Name ?? "", transition, number);
                    }
                var box = rectangles[state.Id];
                if (PropertyValue(state, "IsFinal") != "True")
                    AddHandle(graph, new Point(box.Left + box.Width / 2, box.Bottom), TransitionColor, "Drag to another state to add a transition", state.Id, target => session.ConnectStates(state.Id, target), selectResult: true);
            }
            return graph;
        }

        Canvas CreateGraph(DesignerElementNode owner, List<DesignerElementNode> nodes, string hint, out Dictionary<string, Rect> rectangles)
        {
            var graph = new Canvas { Background = GraphFill, Margin = new Thickness(6), Tag = owner.Id };
            rectangles = new Dictionary<string, Rect>(StringComparer.Ordinal);
            foreach (var node in nodes) {
                // A step can hold a whole workflow. It is opened on its own, as there is no room for it here.
                if (IsContainer(node)) collapsed.Add(node.Id);
                var box = Box(node);
                box.Width = NodeWidth;
                box.Margin = new Thickness(0);
                var position = PositionOf(node, nodes);
                Canvas.SetLeft(box, position.X);
                Canvas.SetTop(box, position.Y);
                Panel.SetZIndex(box, 1);
                box.Measure(new Size(NodeWidth, double.PositiveInfinity));
                rectangles[node.Id] = new Rect(position, new Size(NodeWidth, box.DesiredSize.Height));
                graph.Children.Add(box);
            }
            graph.Width = Math.Max(640, rectangles.Values.Select(box => box.Right).DefaultIfEmpty().Max() + 90);
            graph.Height = Math.Max(260, rectangles.Values.Select(box => box.Bottom).DefaultIfEmpty().Max() + 60);
            if (nodes.Count == 0) {
                var text = new TextBlock { Text = hint, FontStyle = FontStyles.Italic, Foreground = HintInk };
                Canvas.SetLeft(text, 24);
                Canvas.SetTop(text, 24);
                graph.Children.Add(text);
            }
            return graph;
        }

        /// <summary>The saved position, or the first free place from top to bottom.</summary>
        Point PositionOf(DesignerElementNode node, List<DesignerElementNode> siblings)
        {
            if (positions.TryGetValue(node.Id, out var saved)) return saved;
            var taken = siblings.Where(sibling => positions.ContainsKey(sibling.Id)).Select(sibling => positions[sibling.Id]).ToList();
            for (var index = 0; ; index++) {
                var candidate = new Point(70 + index / 5 * 260, 80 + index % 5 * 120);
                if (taken.Any(point => Math.Abs(point.X - candidate.X) < NodeWidth + 20 && Math.Abs(point.Y - candidate.Y) < 90)) continue;
                positions[node.Id] = candidate;
                return candidate;
            }
        }

        Point? GraphPoint(DragEventArgs e, string parentId)
        {
            if (!boxesById.TryGetValue(parentId, out var box) || FindGraph(box, parentId) is not { } graph) return null;
            var point = e.GetPosition(graph);
            return new Point(Math.Max(0, Math.Round((point.X - NodeWidth / 2) / 10) * 10), Math.Max(0, Math.Round((point.Y - 15) / 10) * 10));
        }

        static Canvas? FindGraph(DependencyObject parent, string id)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++) {
                var child = VisualTreeHelper.GetChild(parent, index);
                if (child is Canvas { Tag: string tag } graph && tag == id) return graph;
                if (FindGraph(child, id) is { } found) return found;
            }
            return null;
        }

        void ArrangeGraph(DesignerElementNode owner)
        {
            foreach (var child in owner.Children) positions.Remove(child.Id);
            Rebuild();
            Edited?.Invoke(this, EventArgs.Empty);
        }

        static void DrawStart(Canvas graph, Dictionary<string, Rect> rectangles, string startId)
        {
            if (!rectangles.TryGetValue(startId, out var target)) return;
            const double radius = 13;
            // Above the first node, or to its left when there is no room above.
            var above = target.Top >= radius * 2 + 24;
            var center = above ? new Point(target.Left + target.Width / 2, target.Top - radius - 24) : new Point(Math.Max(radius + 2, target.Left - radius - 24), target.Top + 14);
            var circle = new Ellipse { Width = radius * 2, Height = radius * 2, Fill = TrueColor, ToolTip = "Start" };
            Canvas.SetLeft(circle, center.X - radius);
            Canvas.SetTop(circle, center.Y - radius);
            graph.Children.Add(circle);
            DrawArrow(graph, above ? new[] { new Point(center.X, center.Y + radius), new Point(center.X, target.Top) } : new[] { new Point(center.X + radius, center.Y), new Point(target.Left, center.Y) }, TrueColor);
        }

        /// <param name="number">How many arrows between the same two nodes have been drawn before.</param>
        void DrawEdge(Canvas graph, Rect source, Rect target, Brush color, string label, DesignerElementNode? transition = null, int number = 0)
        {
            Point[] points;
            Point middle;
            if (source == target) {
                var top = source.Top - 18 - number * 20;
                var (left, right) = (source.Right - 62 - number * 8, source.Right - 14 + number * 8);
                points = new[] { new Point(left, source.Top), new Point(left, top), new Point(right, top), new Point(right, source.Top) };
                middle = new Point((left + right) / 2, top);
            } else {
                var from = Center(source);
                var to = Center(target);
                // To one side, so that arrows in both directions do not cover each other.
                var direction = to - from;
                direction.Normalize();
                var side = new Vector(-direction.Y, direction.X) * (9 + number * 16);
                from = ToBorder(source, from + side, direction);
                to = ToBorder(target, to + side, -direction);
                points = new[] { from, to };
                middle = from + (to - from) * (0.45 + number * 0.12);
            }
            DrawArrow(graph, points, color);
            if (label.Length == 0) return;

            var text = new Border { Background = GraphFill, BorderThickness = new Thickness(transition == null ? 0 : 1), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0, 4, 1), Child = new TextBlock { Text = label, Foreground = color, FontSize = 11 } };
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(text, middle.X - text.DesiredSize.Width / 2);
            Canvas.SetTop(text, middle.Y - text.DesiredSize.Height / 2);
            Panel.SetZIndex(text, 2);
            graph.Children.Add(text);
            if (transition == null) { text.IsHitTestVisible = false; return; }
            text.Cursor = Cursors.Hand;
            text.ToolTip = "Double-click to edit the trigger and the action";
            text.ContextMenu = BuildContextMenu(transition);
            text.MouseLeftButtonDown += (_, e) => {
                Focus();
                ClickSelect(transition);
                if (e.ClickCount == 2) ShowOnly(transition);
                e.Handled = true;
            };
            text.MouseRightButtonDown += (_, e) => { Focus(); Select(new[] { transition.Id }); e.Handled = true; };
            boxesById[transition.Id] = text;
        }

        static Point Center(Rect box) => new(box.Left + box.Width / 2, box.Top + box.Height / 2);

        /// <summary>Goes from a point inside the rectangle to its border.</summary>
        static Point ToBorder(Rect box, Point inside, Vector direction)
        {
            var x = direction.X > 0 ? (box.Right - inside.X) / direction.X : direction.X < 0 ? (box.Left - inside.X) / direction.X : double.PositiveInfinity;
            var y = direction.Y > 0 ? (box.Bottom - inside.Y) / direction.Y : direction.Y < 0 ? (box.Top - inside.Y) / direction.Y : double.PositiveInfinity;
            return inside + direction * Math.Max(0, Math.Min(x, y));
        }

        static void DrawArrow(Canvas graph, Point[] points, Brush color)
        {
            graph.Children.Add(new Polyline { Points = new PointCollection(points), Stroke = color, StrokeThickness = 1.6, IsHitTestVisible = false });
            var end = points[^1];
            var direction = end - points[^2];
            if (direction.Length < 1) return;
            direction.Normalize();
            var back = end - direction * 9;
            var side = new Vector(-direction.Y, direction.X) * 4.5;
            graph.Children.Add(new Polygon { Points = new PointCollection { end, back + side, back - side }, Fill = color, IsHitTestVisible = false });
        }

        /// <summary>The dot on the border of a node from which the user draws a connection.</summary>
        void AddHandle(Canvas graph, Point center, Brush color, string toolTip, string sourceId, Func<string, DesignerSessionState> connect, bool selectResult = false)
        {
            var handle = new Ellipse { Width = 13, Height = 13, Fill = color, Stroke = Brushes.White, StrokeThickness = 1.5, ToolTip = toolTip, Cursor = Cursors.Cross };
            Canvas.SetLeft(handle, center.X - 6.5);
            Canvas.SetTop(handle, center.Y - 6.5);
            Panel.SetZIndex(handle, 3);
            Line? line = null;
            var hasLeft = false; // a click on the dot is no connection of a state with itself
            handle.MouseLeftButtonDown += (_, e) => {
                line = new Line { X1 = center.X, Y1 = center.Y, X2 = center.X, Y2 = center.Y, Stroke = color, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 3, 2 }, IsHitTestVisible = false };
                Panel.SetZIndex(line, 4);
                graph.Children.Add(line);
                handle.CaptureMouse();
                hasLeft = false;
                e.Handled = true;
            };
            handle.MouseMove += (_, e) => {
                if (line == null) return;
                var point = e.GetPosition(graph);
                (line.X2, line.Y2) = (point.X, point.Y);
                hasLeft |= (point - center).Length > 40;
                e.Handled = true;
            };
            handle.MouseLeftButtonUp += (_, e) => {
                if (line == null) return;
                graph.Children.Remove(line);
                line = null;
                handle.ReleaseMouseCapture();
                e.Handled = true;
                var point = e.GetPosition(graph);
                var target = boxesById.FirstOrDefault(entry => entry.Value.Parent == graph && entry.Value.Tag is BoxParts
                    && new Rect(Canvas.GetLeft(entry.Value), Canvas.GetTop(entry.Value), entry.Value.ActualWidth, entry.Value.ActualHeight).Contains(point)).Key;
                if (target != null && hasLeft) Edit(() => connect(target), selectResult);
            };
            graph.Children.Add(handle);
        }

        void AddGraphItems(DesignerElementNode node, DesignerElementNode? parent, Action<string, Action, string> item, Action separator)
        {
            if (node.Type is "Flowchart" or "StateMachine") {
                separator();
                item("Arrange Automatically", () => ArrangeGraph(node), "");
            }
            if (parent?.Type == "Flowchart") {
                separator();
                item("Set as Start", () => Edit(() => session.SetFlowStart(node.Id)), "");
                foreach (var branch in new[] { "Next", "True", "False" })
                    if (PropertyValue(node, "$flow" + branch).Length > 0) item("Remove Connection: " + branch, () => Edit(() => session.DisconnectFlow(node.Id, branch)), "");
            }
            if (node.Type == "State" && PropertyValue(node, "$initial") != "True") {
                separator();
                item("Set as Initial State", () => SetProperty(node.Id, "$initial", "True"), "");
                item(PropertyValue(node, "IsFinal") == "True" ? "Not Final" : "Set as Final State", () => SetProperty(node.Id, "IsFinal", PropertyValue(node, "IsFinal") == "True" ? "False" : "True"), "");
            }
        }
    }
}
