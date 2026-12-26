// Adapted from the workflow designer view in lextudio/opendevelop-addins (MIT). See THIRD-PARTY-NOTICES.md.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using RehostedWorkflowDesigner.Engine;

#nullable enable

namespace RehostedWorkflowDesigner.Designer
{
    /// <summary>The windows for variables, arguments, imports and short questions.</summary>
    public sealed partial class WorkflowCanvas
    {
        static readonly string[] CommonTypes = { "String", "Int32", "Int64", "Boolean", "Double", "Decimal", "DateTime", "TimeSpan", "Guid", "Object" };

        Window Dialog(string title, UIElement content, double width, double? height = null) => new() {
            Title = title, Content = content, Width = width, Height = height ?? double.NaN, SizeToContent = height == null ? SizeToContent.Height : SizeToContent.Manual,
            Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };

        static StackPanel Buttons(params Button[] buttons)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            foreach (var button in buttons) {
                button.MinWidth = 80;
                button.Padding = new Thickness(10, 3, 10, 3);
                button.Margin = new Thickness(6, 0, 0, 0);
                panel.Children.Add(button);
            }
            return panel;
        }

        /// <summary>Shows a form with OK and Cancel. Returns whether the user chose OK.</summary>
        bool Confirm(string title, Panel form, string ok, Control focus, double width = 420)
        {
            var accept = new Button { Content = ok, IsDefault = true };
            form.Margin = new Thickness(12);
            form.Children.Add(Buttons(accept, new Button { Content = "Cancel", IsCancel = true }));
            var window = Dialog(title, form, width);
            window.ResizeMode = ResizeMode.NoResize;
            accept.Click += (_, _) => window.DialogResult = true;
            window.Loaded += (_, _) => focus.Focus();
            return window.ShowDialog() == true;
        }

        string? Prompt(string title, string label, string value)
        {
            var input = new TextBox { Text = value };
            var form = new StackPanel { Children = { new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) }, input } };
            input.SelectAll();
            return Confirm(title, form, "OK", input) ? input.Text : null;
        }

        string? AskForTypeArgument(DesignerToolboxItemInfo item)
        {
            var type = new ComboBox { IsEditable = true, ItemsSource = CommonTypes, Text = "String" };
            var form = new StackPanel { Children = { new TextBlock { Text = "The type of the values. Other .NET types can be entered by their full name.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) }, type } };
            return Confirm(item.DisplayName, form, "Insert", type) && !string.IsNullOrWhiteSpace(type.Text) ? type.Text.Trim() : null;
        }

        /// <summary>Returns null when the user cancels.</summary>
        Dictionary<string, string>? AskForInputs()
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var arguments = session.GetArguments().Where(argument => argument.Direction != "Out").ToList();
            if (arguments.Count == 0) return values;

            var form = new StackPanel();
            form.Children.Add(new TextBlock { Text = "Values for the arguments. An empty field uses the default.", Margin = new Thickness(0, 0, 0, 8) });
            var fields = new Dictionary<string, TextBox>();
            foreach (var argument in arguments) {
                var field = new TextBox { ToolTip = argument.DefaultValue.Length == 0 ? "No default" : "Default: " + argument.DefaultValue };
                fields.Add(argument.Name, field);
                form.Children.Add(new TextBlock { Text = argument.Name + " (" + argument.TypeName + ")" + (argument.DefaultValue.Length == 0 ? "" : ", default " + argument.DefaultValue), Margin = new Thickness(0, 4, 0, 2) });
                form.Children.Add(field);
            }
            if (!Confirm("Run Workflow", form, "Run", fields.Values.First(), 460)) return null;
            foreach (var (name, field) in fields) if (field.Text.Length > 0) values.Add(name, field.Text);
            return values;
        }

        string Describe(WorkflowValidationDiagnostic diagnostic) => (diagnostic.IsWarning ? "Warning: " : "Error: ")
            + (Find(diagnostic.ElementId) is { } node ? node.Name + (diagnostic.PropertyName.Length > 0 ? "." + diagnostic.PropertyName : "") + ": " : "") + diagnostic.Message;

        void ShowDiagnostics(IReadOnlyList<WorkflowValidationDiagnostic> diagnostics)
        {
            PickFromList("Problems", diagnostics.Select(diagnostic => (Describe(diagnostic), diagnostic.ElementId)).ToList(), filter: false);
        }

        void ShowSearch() => PickFromList("Find Activity", VisibleNodes(state.Tree!).Select(node =>
            (HeaderText(node) + "  (" + BareType(node.Type) + ")" + string.Concat(node.Properties.Where(property => !property.Name.StartsWith('$') && property.Value.Length > 0).Select(property => "  " + property.DisplayName + ": " + property.Value)), node.Id)).ToList(), filter: true);

        void PickFromList(string title, List<(string Text, string Id)> items, bool filter)
        {
            var list = new ListBox { MinHeight = 200 };
            var query = new TextBox { Margin = new Thickness(0, 0, 0, 6) };
            var panel = new DockPanel { Margin = new Thickness(10) };
            if (filter) {
                DockPanel.SetDock(query, Dock.Top);
                panel.Children.Add(query);
            }
            panel.Children.Add(list);
            var window = Dialog(title, panel, 640, 360);
            void Refresh()
            {
                list.Items.Clear();
                foreach (var (text, id) in items.Where(item => item.Text.Contains(query.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
                    list.Items.Add(new ListBoxItem { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, Tag = id });
                list.SelectedIndex = 0;
            }
            void Accept()
            {
                if (list.SelectedItem is not ListBoxItem { Tag: string id }) return;
                window.Close();
                Reveal(id);
            }
            query.TextChanged += (_, _) => Refresh();
            list.MouseDoubleClick += (_, _) => Accept();
            window.PreviewKeyDown += (_, e) => {
                if (e.Key == Key.Enter) Accept();
                else if (e.Key == Key.Escape) window.Close();
                else return;
                e.Handled = true;
            };
            window.Loaded += (_, _) => { if (filter) query.Focus(); else list.Focus(); };
            Refresh();
            window.ShowDialog();
        }

        static DataGrid Table<T>(params (string Header, string Property)[] columns)
        {
            var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush = Brushes.Gainsboro, MinHeight = 120 };
            foreach (var (header, property) in columns)
                grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(property), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            return grid;
        }

        /// <summary>A table with a form below it for adding, changing and deleting rows.</summary>
        void EditTable(string title, Control table, (string Label, Control Field)[] fields, Action refresh, Func<DesignerSessionState> add, Func<DesignerSessionState>? update, Func<DesignerSessionState> remove, Func<bool> hasSelection, Action clear)
        {
            var error = new TextBlock { Foreground = ErrorEdge, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            void Apply(Func<DesignerSessionState> change, bool clearFields)
            {
                error.Text = "";
                void Show(string message, MessageKind kind) { if (kind == MessageKind.Error) error.Text = message; }
                Message += Show;
                try {
                    if (!Edit(change)) return;
                    refresh();
                    if (clearFields) clear();
                } finally { Message -= Show; }
            }
            Button Command(string text, Func<DesignerSessionState> change, bool needsSelection, bool clearFields)
            {
                var button = new Button { Content = text };
                button.Click += (_, _) => {
                    if (needsSelection && !hasSelection()) error.Text = "Select a row first.";
                    else Apply(change, clearFields);
                };
                return button;
            }

            var form = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            for (var index = 0; index < fields.Length; index++) {
                form.ColumnDefinitions.Add(new ColumnDefinition());
                var cell = new StackPanel { Margin = new Thickness(index == 0 ? 0 : 6, 0, 0, 0), Children = { new TextBlock { Text = fields[index].Label, Margin = new Thickness(0, 0, 0, 2) }, fields[index].Field } };
                Grid.SetColumn(cell, index);
                form.Children.Add(cell);
            }
            var commands = new List<Button> { Command("Add", add, false, true) };
            if (update != null) commands.Add(Command("Change Selected", update, true, false));
            commands.Add(Command("Delete Selected", remove, true, true));
            commands.Add(new Button { Content = "Close", IsCancel = true });
            commands[0].IsDefault = true;

            var bottom = new StackPanel { Children = { form, error, Buttons(commands.ToArray()) } };
            var panel = new DockPanel { Margin = new Thickness(12) };
            DockPanel.SetDock(bottom, Dock.Bottom);
            panel.Children.Add(bottom);
            panel.Children.Add(table);
            refresh();
            var window = Dialog(title, panel, 680, 400);
            window.Loaded += (_, _) => fields[0].Field.Focus();
            window.ShowDialog();
        }

        void ShowVariables()
        {
            var grid = Table<WorkflowVariableInfo>(("Name", nameof(WorkflowVariableInfo.Name)), ("Type", nameof(WorkflowVariableInfo.TypeName)), ("Scope", nameof(WorkflowVariableInfo.Scope)), ("Default", nameof(WorkflowVariableInfo.DefaultValue)));
            var scopes = session.GetVariableScopes();
            if (scopes.Count == 0) {
                Say("Variables belong to a container such as a Sequence. Add one first.", MessageKind.Warning);
                return;
            }
            var name = new TextBox();
            var type = new ComboBox { IsEditable = true, ItemsSource = CommonTypes, Text = "String" };
            var scope = new ComboBox { ItemsSource = scopes, DisplayMemberPath = nameof(WorkflowVariableInfo.Scope), SelectedIndex = 0, ToolTip = "The variable can be used in this activity and everything inside it" };
            var value = new TextBox { ToolTip = "A literal, =C# or =vb: expression. Optional." };
            // The innermost scope around the selection.
            for (var node = Selected; node != null; node = ParentOf(node.Id))
                if (scopes.FindIndex(candidate => candidate.ScopeId == node.Id) is var index and >= 0) { scope.SelectedIndex = index; break; }
            string ScopeId() => (scope.SelectedItem as WorkflowVariableInfo)?.ScopeId ?? "";
            WorkflowVariableInfo? Row() => grid.SelectedItem as WorkflowVariableInfo;
            grid.SelectionChanged += (_, _) => {
                if (Row() is not { } row) return;
                (name.Text, type.Text, value.Text) = (row.Name, row.TypeName, row.DefaultValue);
                scope.SelectedIndex = scopes.FindIndex(candidate => candidate.ScopeId == row.ScopeId);
            };
            EditTable("Variables", grid, new (string, Control)[] { ("Name", name), ("Type", type), ("Scope", scope), ("Default", value) },
                () => grid.ItemsSource = session.GetVariables(),
                () => session.AddVariable(name.Text.Trim(), type.Text.Trim(), value.Text, ScopeId()),
                () => session.UpdateVariable(Row()!.Name, name.Text.Trim(), type.Text.Trim(), value.Text, Row()!.ScopeId),
                () => session.RemoveVariable(Row()!.Name, Row()!.ScopeId),
                () => Row() != null, () => { name.Clear(); value.Clear(); });
        }

        void ShowArguments()
        {
            var grid = Table<WorkflowArgumentInfo>(("Name", nameof(WorkflowArgumentInfo.Name)), ("Direction", nameof(WorkflowArgumentInfo.Direction)), ("Type", nameof(WorkflowArgumentInfo.TypeName)), ("Default", nameof(WorkflowArgumentInfo.DefaultValue)));
            var name = new TextBox();
            var direction = new ComboBox { ItemsSource = new[] { "In", "Out", "InOut" }, SelectedIndex = 0 };
            var type = new ComboBox { IsEditable = true, ItemsSource = CommonTypes, Text = "String" };
            var value = new TextBox { ToolTip = "A literal, =C# or =vb: expression. Only for In." };
            string Direction() => direction.SelectedItem as string ?? "In";
            WorkflowArgumentInfo? Row() => grid.SelectedItem as WorkflowArgumentInfo;
            grid.SelectionChanged += (_, _) => {
                if (Row() is not { } row) return;
                (name.Text, type.Text, value.Text, direction.SelectedItem) = (row.Name, row.TypeName, row.DefaultValue, row.Direction);
            };
            EditTable("Arguments", grid, new (string, Control)[] { ("Name", name), ("Direction", direction), ("Type", type), ("Default", value) },
                () => grid.ItemsSource = session.GetArguments(),
                () => session.AddArgument(name.Text.Trim(), type.Text.Trim(), value.Text, Direction()),
                () => session.UpdateArgument(Row()!.Name, name.Text.Trim(), type.Text.Trim(), value.Text, Direction()),
                () => session.RemoveArgument(Row()!.Name),
                () => Row() != null, () => { name.Clear(); value.Clear(); });
        }

        void ShowImports()
        {
            var list = new ListBox { MinHeight = 160 };
            var name = new TextBox { ToolTip = "For example System.Text" };
            EditTable("Imports", list, new (string, Control)[] { ("Namespace", name) },
                () => list.ItemsSource = session.GetImports(),
                () => session.AddImport(name.Text.Trim()), null,
                () => session.RemoveImport((string)list.SelectedItem),
                () => list.SelectedItem != null, () => name.Clear());
        }

        static IEnumerable<DesignerPropertyInfo> EditableExpressions(DesignerElementNode node) =>
            node.Properties.Where(property => !property.IsReadOnly && !property.Name.StartsWith('$') && property.Name is not ("ValidateUnconnectedNodes" or "IsFinal"));

        /// <summary>New expressions start in the language of those that are there.</summary>
        bool UsesVisualBasic() => state.Tree != null && Flatten(state.Tree).SelectMany(node => node.Properties).FirstOrDefault(property => property.Value.StartsWith('=')) is { } first
            ? first.Value.StartsWith("=vb:", StringComparison.OrdinalIgnoreCase) : PrefersVisualBasic;

        /// <param name="propertyName">The property to edit, or null for the first one.</param>
        public void ShowExpressionEditor(DesignerElementNode node, string? propertyName)
        {
            var editor = new ExpressionEditor(session, node, EditableExpressions(node).ToList(), propertyName, UsesVisualBasic(), SetProperty) { Owner = Window.GetWindow(this) };
            void Show(string message, MessageKind kind) { if (kind == MessageKind.Error) editor.ShowError(message); }
            Message += Show;
            try { editor.ShowDialog(); } finally { Message -= Show; }
        }
    }
}
