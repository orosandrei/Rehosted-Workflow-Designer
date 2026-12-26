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
    /// <summary>
    /// The properties of the selected activity. A value is applied with Enter or by leaving its field.
    /// </summary>
    public sealed class PropertyPanel : DockPanel
    {
        // Edited by drawing arrows and by dropping activities.
        static readonly HashSet<string> Hidden = new(StringComparer.Ordinal) { "$flowNext", "$flowTrue", "$flowFalse", "$flowStartNode", "$entry", "$exit" };

        readonly TextBlock title = new() { FontWeight = FontWeights.Bold, Margin = new Thickness(8, 6, 8, 6), TextTrimming = TextTrimming.CharacterEllipsis };
        readonly StackPanel rows = new() { Margin = new Thickness(8, 0, 8, 8) };
        readonly List<Field> fields = new();
        WorkflowCanvas? canvas;
        string? shownKey;
        bool isApplying;

        sealed class Field(DesignerPropertyInfo property, Func<string> read, Action<string> write)
        {
            /// <summary>The value the workflow has.</summary>
            public DesignerPropertyInfo Property { get; set; } = property;
            public Func<string> Read => read;
            public Action<string> Write => write;
        }

        public PropertyPanel()
        {
            SetDock(title, Dock.Top);
            Children.Add(title);
            Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }

        public void Attach(WorkflowCanvas newCanvas)
        {
            if (canvas != null) canvas.SelectionChanged -= Refresh;
            canvas = newCanvas;
            canvas.SelectionChanged += Refresh;
            shownKey = null;
            Refresh(null, EventArgs.Empty);
        }

        /// <summary>Applies a value that is still being typed. Returns false when it is not accepted.</summary>
        public bool CommitPending() => fields.ToList().All(Apply);

        void Refresh(object? sender, EventArgs e)
        {
            var nodes = canvas!.SelectedNodes;
            var node = nodes.Count == 1 ? nodes[0] : null;
            title.Text = node != null ? WorkflowCanvas.HeaderText(node) + "  (" + WorkflowCanvas.BareType(node.Type) + ")" : nodes.Count == 0 ? "Select an activity" : nodes.Count + " items selected";
            var properties = node?.Properties.Where(property => !Hidden.Contains(property.Name) && !property.Name.StartsWith("$pick", StringComparison.Ordinal)).ToList() ?? new List<DesignerPropertyInfo>();

            // The same fields stay in place after an edit, so that Tab goes on to the next one.
            var key = node == null ? null : node.Id + "|" + node.Type + "|" + string.Join("|", properties.Select(property => property.Name));
            if (key != null && key == shownKey) {
                for (var index = 0; index < fields.Count; index++) {
                    var isUnchanged = fields[index].Read() == fields[index].Property.Value;
                    fields[index].Property = properties.First(property => property.Name == fields[index].Property.Name);
                    if (isUnchanged || isApplying) fields[index].Write(fields[index].Property.Value);
                }
                return;
            }
            shownKey = key;
            fields.Clear();
            rows.Children.Clear();
            if (node == null) return;
            foreach (var category in properties.GroupBy(property => property.Category)) {
                if (category.Key.Length > 0) rows.Children.Add(new TextBlock { Text = category.Key, Foreground = Brushes.DimGray, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) });
                foreach (var property in category) rows.Children.Add(Row(node, property));
            }
        }

        FrameworkElement Row(DesignerElementNode node, DesignerPropertyInfo property)
        {
            var row = new StackPanel { Margin = new Thickness(0, 4, 0, 0), ToolTip = property.Description.Length > 0 ? property.Description : null };
            row.Children.Add(new TextBlock { Text = property.DisplayName, Margin = new Thickness(0, 0, 0, 2) });
            var line = new DockPanel();
            var isExpression = !property.IsReadOnly && !property.Name.StartsWith('$') && property.Kind != "Boolean" && property.Name is not "IsFinal";
            if (isExpression) {
                var edit = new Button { Content = "…", ToolTip = "Edit the expression", Width = 26, Margin = new Thickness(4, 0, 0, 0), Focusable = false };
                edit.Click += (_, _) => { if (CommitPending() && canvas!.SelectedNodes is [var current]) canvas.ShowExpressionEditor(current, property.Name); };
                SetDock(edit, Dock.Right);
                line.Children.Add(edit);
            }
            line.Children.Add(property.Name == "$target" ? StateList(node, property) : property.AllowedValues.Count > 0 ? ValueList(property) : Text(property));
            row.Children.Add(line);
            return row;
        }

        Control Text(DesignerPropertyInfo property)
        {
            var box = new TextBox { Text = property.Value, IsReadOnly = property.IsReadOnly, Padding = new Thickness(2) };
            if (property.IsReadOnly) box.Background = Brushes.WhiteSmoke;
            else Register(box, new Field(property, () => box.Text, value => box.Text = value));
            return box;
        }

        Control ValueList(DesignerPropertyInfo property)
        {
            // Editable, because arguments with a fixed set of values can be expressions as well.
            var box = new ComboBox { IsEditable = true, ItemsSource = property.AllowedValues, Text = property.Value, IsEnabled = !property.IsReadOnly };
            var field = new Field(property, () => box.Text, value => box.Text = value);
            box.DropDownClosed += (_, _) => Apply(field);
            Register(box, field);
            return box;
        }

        Control StateList(DesignerElementNode transition, DesignerPropertyInfo property)
        {
            var machine = AllNodes(canvas!.State.Tree!).Where(node => node.Type == "StateMachine" && transition.Id.StartsWith(node.Id.Length == 0 ? "" : node.Id + ".", StringComparison.Ordinal)).MaxBy(node => node.Id.Length);
            var box = new ComboBox { ItemsSource = machine?.Children.Where(node => node.Type == "State").ToList(), DisplayMemberPath = nameof(DesignerElementNode.Name), SelectedValuePath = nameof(DesignerElementNode.Id), SelectedValue = property.Value };
            var field = new Field(property, () => box.SelectedValue as string ?? "", value => box.SelectedValue = value);
            box.DropDownClosed += (_, _) => Apply(field);
            Register(box, field);
            return box;
        }

        static IEnumerable<DesignerElementNode> AllNodes(DesignerElementNode node) => node.Children.SelectMany(AllNodes).Prepend(node);

        void Register(Control control, Field field)
        {
            fields.Add(field);
            control.LostKeyboardFocus += (_, e) => { if (e.NewFocus is not DependencyObject target || !IsInside(target, control)) Apply(field); };
            control.PreviewKeyDown += (_, e) => {
                if (e.Key == Key.Enter) Apply(field);
                else if (e.Key == Key.Escape) field.Write(field.Property.Value);
                else return;
                e.Handled = true;
            };
        }

        static bool IsInside(DependencyObject? element, DependencyObject container)
        {
            for (; element is Visual; element = VisualTreeHelper.GetParent(element)) if (element == container) return true;
            return false;
        }

        bool Apply(Field field)
        {
            // Fields of the previous selection lose the focus after the panel has moved on.
            if (isApplying || !fields.Contains(field) || canvas?.SelectedNodes is not [var node]) return true;
            var value = field.Read();
            if (value == field.Property.Value) return true;
            isApplying = true;
            try { return canvas.SetProperty(node.Id, field.Property.Name, value); }
            finally { isApplying = false; }
        }
    }
}
