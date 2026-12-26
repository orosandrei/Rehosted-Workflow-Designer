// Adapted from the workflow designer view in lextudio/opendevelop-addins (MIT). See THIRD-PARTY-NOTICES.md.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Highlighting;
using RehostedWorkflowDesigner.Engine;

#nullable enable

namespace RehostedWorkflowDesigner.Designer
{
    /// <summary>
    /// Edits one value of an activity: a literal, or a C# or Visual Basic expression with completion and error checking.
    /// </summary>
    sealed class ExpressionEditor : Window
    {
        static readonly (string Name, string Prefix, string? Highlighting)[] Languages = {
            ("C# expression", "=", "C#"), ("Visual Basic expression", "=vb:", "VB"), ("Plain value", "", null)
        };
        static readonly Brush ErrorInk = Brushes.Firebrick;

        readonly WorkflowSession session;
        readonly DesignerElementNode node;
        readonly bool usesVisualBasic;
        readonly Func<string, string, string, bool> apply;
        readonly ComboBox property = new() { DisplayMemberPath = nameof(DesignerPropertyInfo.DisplayName), MinWidth = 160 };
        readonly ComboBox language = new() { MinWidth = 160, Margin = new Thickness(8, 0, 0, 0) };
        readonly TextEditor editor = new() { FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace"), FontSize = 14, WordWrap = true, Padding = new Thickness(4), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        readonly TextBlock result = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 34, Margin = new Thickness(0, 6, 0, 0) };
        readonly DispatcherTimer validationTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
        CompletionWindow? completion;
        bool isClosed;

        /// <param name="apply">Gets the element id, the property name and the new value.</param>
        public ExpressionEditor(WorkflowSession session, DesignerElementNode node, IReadOnlyList<DesignerPropertyInfo> properties, string? propertyName, bool usesVisualBasic, Func<string, string, string, bool> apply)
        {
            (this.session, this.node, this.usesVisualBasic, this.apply) = (session, node, usesVisualBasic, apply);
            Title = "Edit " + (node.Name ?? node.Type);
            Width = 620;
            Height = 340;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            property.ItemsSource = properties;
            language.ItemsSource = Languages.Select(entry => entry.Name).ToList();
            editor.Options.EnableEmailHyperlinks = false;
            editor.Options.EnableHyperlinks = false;

            var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8), Children = { property, language } };
            var ok = new Button { Content = "OK", MinWidth = 80, Padding = new Thickness(10, 3, 10, 3) };
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0) };
            var hint = new TextBlock { Text = "Ctrl+Space completes, Ctrl+Enter accepts.", Foreground = Brushes.DimGray, VerticalAlignment = VerticalAlignment.Center };
            var buttons = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = false };
            DockPanel.SetDock(cancel, Dock.Right);
            DockPanel.SetDock(ok, Dock.Right);
            buttons.Children.Add(hint);
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            var panel = new DockPanel { Margin = new Thickness(12) };
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(buttons, Dock.Bottom);
            DockPanel.SetDock(result, Dock.Bottom);
            panel.Children.Add(top);
            panel.Children.Add(buttons);
            panel.Children.Add(result);
            panel.Children.Add(new Border { BorderBrush = Brushes.Silver, BorderThickness = new Thickness(1), Child = editor });
            Content = panel;

            property.SelectionChanged += (_, _) => LoadValue();
            language.SelectionChanged += (_, _) => { UpdateHighlighting(); RestartValidation(); };
            property.SelectedItem = properties.FirstOrDefault(candidate => candidate.Name == propertyName) ?? properties[0];
            editor.TextChanged += (_, _) => {
                RestartValidation();
                Dispatcher.BeginInvoke(() => { if (completion?.CompletionList.ListBox?.Items.Count == 0) completion.Close(); });
            };
            editor.TextArea.TextEntered += async (_, e) => { if (e.Text == ".") await Complete(); };
            editor.PreviewKeyDown += async (_, e) => {
                if (Keyboard.Modifiers != ModifierKeys.Control) return;
                if (e.Key == Key.Space) { e.Handled = true; await Complete(); }
                else if (e.Key == Key.Enter) { e.Handled = true; Accept(); }
            };
            validationTimer.Tick += async (_, _) => { validationTimer.Stop(); await Validate(); };
            ok.Click += (_, _) => Accept();
            Loaded += (_, _) => { editor.Focus(); editor.CaretOffset = editor.Text.Length; };
            Closed += (_, _) => { isClosed = true; validationTimer.Stop(); completion?.Close(); };
        }

        (string Name, string Prefix, string? Highlighting) Chosen => Languages[Math.Max(0, language.SelectedIndex)];
        string Value => Chosen.Prefix + editor.Text;

        public void ShowError(string message)
        {
            result.Foreground = ErrorInk;
            result.Text = message;
        }

        void LoadValue()
        {
            if (property.SelectedItem is not DesignerPropertyInfo selected) return;
            var value = selected.Value;
            // The prefix is chosen by name here, so the text is only the expression.
            language.SelectedIndex = value.StartsWith("=vb:", StringComparison.OrdinalIgnoreCase) ? 1 : value.StartsWith('=') ? 0 : value.Length > 0 ? 2 : usesVisualBasic ? 1 : 0;
            editor.Text = value[Math.Min(value.Length, value.StartsWith('=') ? Chosen.Prefix.Length : 0)..];
            editor.CaretOffset = editor.Text.Length;
            UpdateHighlighting();
        }

        void UpdateHighlighting() => editor.SyntaxHighlighting = Chosen.Highlighting == null ? null : HighlightingManager.Instance.GetDefinition(Chosen.Highlighting);

        void RestartValidation()
        {
            result.Text = "";
            validationTimer.Stop();
            validationTimer.Start();
        }

        async Task Validate()
        {
            if (Chosen.Prefix.Length == 0 || string.IsNullOrWhiteSpace(editor.Text)) return;
            var (value, name) = (Value, (property.SelectedItem as DesignerPropertyInfo)?.Name);
            var validation = await Task.Run(() => session.ValidateExpression(value, node.Id, name));
            if (isClosed || value != Value) return;
            if (!validation.IsValid) { ShowError(string.Join(Environment.NewLine, validation.Diagnostics.Take(3))); return; }
            result.Foreground = Brushes.ForestGreen;
            result.Text = "The expression is valid.";
        }

        async Task Complete()
        {
            if (Chosen.Prefix.Length == 0) return;
            completion?.Close();
            var caret = editor.CaretOffset;
            var start = caret;
            while (start > 0 && (char.IsLetterOrDigit(editor.Text[start - 1]) || editor.Text[start - 1] == '_')) start--;
            var (text, prefix) = (Chosen.Prefix + editor.Text[..caret], editor.Text[start..caret]);
            var items = await Task.Run(() => session.CompleteExpression(text, prefix, node.Id));
            // The user may have gone on typing in the meantime.
            if (isClosed || items.Count == 0 || editor.CaretOffset < start || !editor.Text.StartsWith(text[Chosen.Prefix.Length..], StringComparison.Ordinal)) return;
            completion = new CompletionPopup(editor.TextArea) { StartOffset = start, EndOffset = editor.CaretOffset, CloseWhenCaretAtBeginning = false };
            foreach (var item in items) completion.CompletionList.CompletionData.Add(new CompletionItem(item));
            completion.Closed += (_, _) => completion = null;
            completion.Show();
            if (prefix.Length > 0) completion.CompletionList.SelectItem(prefix);
        }

        void Accept()
        {
            if (property.SelectedItem is not DesignerPropertyInfo selected) return;
            if (apply(node.Id, selected.Name, editor.Text.Length == 0 ? "" : Value)) Close();
        }

        /// <summary>
        /// OpenAvalon leaves the window on screen when it is closed while visible, so it is hidden first.
        /// </summary>
        sealed class CompletionPopup(TextArea textArea) : CompletionWindow(textArea)
        {
            protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
            {
                base.OnClosing(e);
                if (!IsVisible) return;
                e.Cancel = true; // a window cannot be hidden while it is closing
                Dispatcher.BeginInvoke(() => { if (IsVisible) { Hide(); Close(); } });
            }
        }

        sealed class CompletionItem(string text) : ICompletionData
        {
            public ImageSource? Image => null;
            public string Text => text;
            public object Content => text;
            public object? Description => null;
            public double Priority => 0;
            public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) => textArea.Document.Replace(completionSegment, text);
        }
    }
}
