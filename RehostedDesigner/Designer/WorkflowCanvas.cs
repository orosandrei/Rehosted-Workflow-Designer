// Adapted from the workflow designer view in lextudio/opendevelop-addins (MIT). See THIRD-PARTY-NOTICES.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RehostedWorkflowDesigner.Engine;

#nullable enable

namespace RehostedWorkflowDesigner.Designer
{
    public enum MessageKind { Info, Success, Warning, Error }

    /// <summary>
    /// Shows a workflow as nested boxes, flowcharts and state machines, and edits it. All changes go through the
    /// <see cref="WorkflowSession"/>; after each one the canvas draws itself again from the new state.
    /// </summary>
    public sealed partial class WorkflowCanvas : UserControl
    {
        const string ElementDragFormat = "RehostedWorkflowDesigner.ElementId";

        readonly ScrollViewer scroller = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        readonly Border surface = new() { Padding = new Thickness(24), Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        readonly StackPanel breadcrumbs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 2, 4, 2) };
        readonly Slider zoom = new() { Minimum = 0.25, Maximum = 2, Value = 1, Width = 110, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Zoom" };
        readonly TextBlock zoomText = new() { Width = 38, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
        readonly DispatcherTimer validationTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };

        readonly Dictionary<string, Border> boxesById = new(StringComparer.Ordinal);
        readonly List<string> selectedIds = new();
        HashSet<string> collapsed = new(StringComparer.Ordinal);
        Dictionary<string, Point> positions = new(StringComparer.Ordinal);
        Dictionary<string, WorkflowValidationDiagnostic> validationMarkers = new(StringComparer.Ordinal);
        string drillRootId = "";

        WorkflowSession session;
        DesignerSessionState state;

        public WorkflowCanvas(WorkflowSession session, string? fileName)
        {
            this.session = session;
            state = session.GetState();
            FileName = fileName;
            Focusable = true;
            FocusVisualStyle = null;
            BuildLayout();
            BuildCommands();
            validationTimer.Tick += async (_, _) => { validationTimer.Stop(); await ValidateInBackground(); };
            Unloaded += (_, _) => validationTimer.Stop();
            LoadLayout();
            Rebuild();
            validationTimer.Start();
        }

        /// <summary>The selection, or a value of the selected element, has changed.</summary>
        public event EventHandler? SelectionChanged;
        /// <summary>The workflow has been edited.</summary>
        public event EventHandler? Edited;
        public event Action<string, MessageKind>? Message;

        public WorkflowSession Session => session;
        public DesignerSessionState State => state;
        public string? FileName { get; private set; }
        /// <summary>The language of new expressions, as long as the workflow has none yet.</summary>
        public bool PrefersVisualBasic { get; init; }

        public IReadOnlyList<DesignerElementNode> SelectedNodes => selectedIds.Select(Find).OfType<DesignerElementNode>().ToList();
        DesignerElementNode? Selected => selectedIds.Count == 0 ? null : Find(selectedIds[0]);

        void Say(string message, MessageKind kind = MessageKind.Info) => Message?.Invoke(message, kind);

        void BuildLayout()
        {
            scroller.Content = surface;
            surface.LayoutTransform = Transform.Identity;
            zoom.ValueChanged += (_, _) => ApplyZoom();
            ApplyZoom();
            PreviewMouseWheel += (_, e) => {
                if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
                zoom.Value += e.Delta > 0 ? 0.1 : -0.1;
                e.Handled = true;
            };

            var bar = new DockPanel { Margin = new Thickness(4, 2, 4, 2), LastChildFill = false };
            void AddButton(string text, string toolTip, Action action, Dock side = Dock.Left)
            {
                var button = new Button { Content = text, ToolTip = toolTip, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 4, 0) };
                button.Click += (_, _) => action();
                DockPanel.SetDock(button, side);
                bar.Children.Add(button);
            }
            AddButton("Variables", "Edit the variables of the workflow", ShowVariables);
            AddButton("Arguments", "Edit the inputs and outputs of the workflow", ShowArguments);
            AddButton("Imports", "Edit the namespaces that expressions can use", ShowImports);
            DockPanel.SetDock(zoomText, Dock.Right);
            DockPanel.SetDock(zoom, Dock.Right);
            bar.Children.Add(zoomText);
            bar.Children.Add(zoom);
            AddButton("Fit", "Zoom so that the whole workflow is visible", FitView, Dock.Right);
            AddButton("Collapse All", "Hide the contents of all containers", CollapseAll, Dock.Right);
            AddButton("Expand All", "Show the contents of all containers", ExpandAll, Dock.Right);

            var layout = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(0xF5, 0xF6, 0xF8)) };
            DockPanel.SetDock(breadcrumbs, Dock.Top);
            DockPanel.SetDock(bar, Dock.Bottom);
            layout.Children.Add(breadcrumbs);
            layout.Children.Add(bar);
            layout.Children.Add(scroller);
            Content = layout;

            scroller.MouseLeftButtonDown += (_, _) => { Focus(); Select(Array.Empty<string>()); };
            scroller.Background = Brushes.Transparent;
            scroller.AllowDrop = true;
            scroller.DragOver += (_, e) => CheckDrop(e, RootContainerId(), null);
            scroller.Drop += (_, e) => DropOn(e, RootContainerId(), -1, null);
            BuildDragHandling();
        }

        void BuildCommands()
        {
            void Bind(ICommand command, Action execute, Func<bool> canExecute) =>
                CommandBindings.Add(new CommandBinding(command, (_, _) => execute(), (_, e) => { e.CanExecute = canExecute(); e.Handled = true; }));
            Bind(ApplicationCommands.Undo, Undo, () => state.CanUndo);
            Bind(ApplicationCommands.Redo, Redo, () => state.CanRedo);
            Bind(ApplicationCommands.Delete, DeleteSelected, () => selectedIds.Count > 0);
            Bind(ApplicationCommands.Cut, () => Edit(() => session.CutElements(selectedIds.ToArray())), () => selectedIds.Count > 0);
            Bind(ApplicationCommands.Copy, CopySelected, () => selectedIds.Count > 0);
            Bind(ApplicationCommands.Paste, Paste, () => state.Tree != null);
            Bind(ApplicationCommands.Find, ShowSearch, () => state.Tree != null);
            PreviewKeyDown += (_, e) => {
                if (e.OriginalSource is TextBox) return;
                var control = Keyboard.Modifiers == ModifierKeys.Control;
                if (control && e.Key == Key.D) Duplicate();
                else if (control && e.Key == Key.A) { if (state.Tree != null) Select(VisibleNodes(state.Tree).Select(node => node.Id)); }
                else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Up) MoveSelected(-1);
                else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Down) MoveSelected(1);
                else if (e.Key == Key.F2 && Selected is { } node) BeginRename(node);
                else if (e.Key == Key.Enter && Selected is { } target && EditableExpressions(target).Any()) ShowExpressionEditor(target, null);
                else return;
                e.Handled = true;
            };
        }

        #region Editing

        /// <summary>
        /// Runs one change of the session and shows the result. Returns false, with a message, when it is not possible.
        /// </summary>
        bool Edit(Func<DesignerSessionState> change, bool selectResult = false)
        {
            DesignerSessionState next;
            try { next = change(); }
            catch (InvalidOperationException exception) {
                Say(exception.Message, MessageKind.Error);
                return false;
            }
            state = next;

            string? Moved(string id) => state.MovedIds.TryGetValue(id, out var moved) ? moved : null;
            var selection = selectedIds.Select(Moved).OfType<string>().ToList();
            if (selectResult && state.CreatedElementId is { } created) selection = new List<string> { created };
            selectedIds.Clear();
            selectedIds.AddRange(selection);
            collapsed = collapsed.Select(Moved).OfType<string>().ToHashSet(StringComparer.Ordinal);
            positions = positions.Where(entry => Moved(entry.Key) != null).ToDictionary(entry => Moved(entry.Key)!, entry => entry.Value, StringComparer.Ordinal);
            validationMarkers = validationMarkers.Where(entry => Moved(entry.Key) != null).ToDictionary(entry => Moved(entry.Key)!, entry => entry.Value, StringComparer.Ordinal);
            drillRootId = Moved(drillRootId) ?? "";
            if (dropPoint is { } point && state.CreatedElementId is { } dropped) positions[dropped] = point;
            RefreshBreakpoints();
            Say("");
            Rebuild();
            Edited?.Invoke(this, EventArgs.Empty);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            CommandManager.InvalidateRequerySuggested();
            validationTimer.Stop();
            validationTimer.Start();
            return true;
        }

        public void Undo() => Edit(session.Undo);
        public void Redo() => Edit(session.Redo);

        public bool SetProperty(string elementId, string name, string value) => Edit(() => session.SetProperty(elementId, name, value));

        /// <summary>
        /// Adds a toolbox item to the selected container, or next to the selected activity.
        /// </summary>
        public void AddToSelection(DesignerToolboxItemInfo item)
        {
            for (var id = Selected?.Id ?? RootContainerId(); ; id = ParentOf(id)?.Id ?? "") {
                if (Find(id) is { } node && (IsContainer(node) || id.Length == 0)) {
                    Add(item, id, -1, null);
                    return;
                }
                if (id.Length == 0) return;
            }
        }

        void Add(DesignerToolboxItemInfo item, string parentId, int index, string? slot)
        {
            var typeName = item.TypeName;
            if (typeName.Contains('`')) {
                var argument = AskForTypeArgument(item);
                if (argument == null) return;
                if (WorkflowSession.CloseGenericType(typeName, argument) is not { } closed) {
                    Say("'" + argument + "' is not a type that " + item.Name + " can use.", MessageKind.Error);
                    return;
                }
                typeName = closed;
            }
            Edit(() => session.AddElement(parentId, typeName, index, slot), selectResult: true);
        }

        void DeleteSelected() => Edit(() => session.DeleteElements(selectedIds.ToArray()));

        void CopySelected()
        {
            if (session.CopyElements(selectedIds.ToArray())) Say("Copied " + (selectedIds.Count == 1 ? "1 item." : selectedIds.Count + " items."));
            else Say("The selected item cannot be copied.", MessageKind.Error);
        }

        void Paste() => Edit(() => session.PasteElements(Selected is { } node ? IsContainer(node) ? node.Id : ParentOf(node.Id)?.Id ?? "" : RootContainerId()), selectResult: true);

        void Duplicate()
        {
            if (Selected is { Id.Length: > 0 } node && session.CopyElements(node.Id))
                Edit(() => session.PasteElements(ParentOf(node.Id)?.Id ?? ""), selectResult: true);
        }

        void MoveSelected(int offset)
        {
            if (Selected is { } node) Edit(() => session.MoveElement(node.Id, offset), selectResult: true);
        }

        #endregion

        #region Selection and structure

        public void Select(IEnumerable<string> ids)
        {
            selectedIds.Clear();
            selectedIds.AddRange(ids);
            UpdateBoxes();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            CommandManager.InvalidateRequerySuggested();
        }

        void ClickSelect(DesignerElementNode node)
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Select(new[] { node.Id });
            else if (selectedIds.Contains(node.Id)) Select(selectedIds.Where(id => id != node.Id).ToList());
            else Select(selectedIds.Append(node.Id).ToList());
        }

        /// <summary>Selects an element and makes sure that it is on screen.</summary>
        public void Reveal(string id)
        {
            if (Find(id) == null) return;
            var isShown = boxesById.ContainsKey(id);
            if (!isShown) {
                for (var parent = ParentOf(id); parent != null; parent = ParentOf(parent.Id)) collapsed.Remove(parent.Id);
                if (id != drillRootId && !IsInside(id, drillRootId)) drillRootId = "";
                Rebuild();
            }
            Select(new[] { id });
            // The contents of a state are only shown in the state's own view.
            for (var current = id; ; current = ParentOf(current)?.Id ?? "") {
                if (boxesById.TryGetValue(current, out var box)) { box.BringIntoView(); return; }
                if (current.Length == 0) return;
            }
        }

        DesignerElementNode? Find(string id) => state.Tree == null ? null : Flatten(state.Tree).FirstOrDefault(node => node.Id == id);
        public string? Describe(string id) => Find(id) is { } node ? HeaderText(node) + "  (" + BareType(node.Type) + ")" : null;
        DesignerElementNode? ParentOf(string id) => id.Length == 0 || state.Tree == null ? null : Flatten(state.Tree).FirstOrDefault(node => node.Children.Any(child => child.Id == id));
        string RootContainerId() => Find(drillRootId) == null ? "" : drillRootId;

        static bool IsInside(string id, string containerId) => containerId.Length == 0 || id.StartsWith(containerId + ".", StringComparison.Ordinal);
        static IEnumerable<DesignerElementNode> Flatten(DesignerElementNode node) => node.Children.SelectMany(Flatten).Prepend(node);
        static IEnumerable<DesignerElementNode> VisibleNodes(DesignerElementNode node) => node.Children.Where(child => !child.IsInternal).SelectMany(VisibleNodes).Prepend(node);

        internal static string BareType(string type) => type.IndexOf('`') is var tick and >= 0 ? type[..tick] : type;

        static bool IsContainer(DesignerElementNode node) => node.EmptySlots.Count > 0 || node.Children.Any(child => !child.IsInternal)
            || BareType(node.Type) is "Sequence" or "Parallel" or "Flowchart" or "StateMachine" or "State" or "Transition" or "Pick" or "PickBranch" or "TryCatch" or "Catch"
                or "Switch" or "SwitchCase" or "SwitchDefault" or "ForEachBody" or "ParallelForEachBody";

        #endregion

        #region View

        void ApplyZoom()
        {
            surface.LayoutTransform = new ScaleTransform(zoom.Value, zoom.Value);
            zoomText.Text = Math.Round(zoom.Value * 100) + "%";
        }

        void FitView()
        {
            if (surface.Child is not FrameworkElement content || content.ActualWidth <= 0 || content.ActualHeight <= 0) return;
            zoom.Value = Math.Min(1, Math.Min(scroller.ViewportWidth / (content.ActualWidth + 60), scroller.ViewportHeight / (content.ActualHeight + 60)));
        }

        void ExpandAll()
        {
            collapsed.Clear();
            Rebuild();
        }

        void CollapseAll()
        {
            if (Find(drillRootId) is not { } root) return;
            foreach (var node in VisibleNodes(root).Skip(1).Where(IsContainer)) collapsed.Add(node.Id);
            Rebuild();
        }

        void ShowOnly(DesignerElementNode node)
        {
            drillRootId = node.Id;
            collapsed.Remove(node.Id);
            Rebuild();
        }

        void Rebuild()
        {
            boxesById.Clear();
            breadcrumbs.Children.Clear();
            surface.Child = null;
            if (state.Tree == null) return;
            var root = Find(drillRootId) ?? state.Tree;
            drillRootId = root.Id;
            BuildBreadcrumbs(root);
            surface.Child = Box(root);
            UpdateBoxes();
        }

        void BuildBreadcrumbs(DesignerElementNode current)
        {
            var path = new List<DesignerElementNode>();
            for (var node = current; node != null; node = ParentOf(node.Id)) path.Insert(0, node);
            foreach (var node in path) {
                if (breadcrumbs.Children.Count > 0) breadcrumbs.Children.Add(new TextBlock { Text = "›", Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
                var button = new Button { Content = node.Name, Padding = new Thickness(6, 1, 6, 1), IsEnabled = node.Id != current.Id };
                button.Click += (_, _) => ShowOnly(node);
                breadcrumbs.Children.Add(button);
            }
        }

        #endregion

        #region Validation

        async Task ValidateInBackground()
        {
            if (!state.Accepted) return;
            var version = state.Version;
            var result = await Task.Run(session.ValidateWorkflow);
            if (state.Version != version) return;
            ShowMarkers(result);
            var errors = result.Diagnostics.Where(diagnostic => !diagnostic.IsWarning).ToList();
            if (errors.Count > 0 && !IsRunning) Say(errors.Count == 1 ? errors[0].Message : errors.Count + " errors. " + errors[0].Message, MessageKind.Warning);
        }

        public async Task ValidateNow()
        {
            Say("Validating…");
            var version = state.Version;
            var result = await Task.Run(session.ValidateWorkflow);
            if (state.Version != version) return;
            ShowMarkers(result);
            if (result.Diagnostics.Count == 0) Say("The workflow is valid.", MessageKind.Success);
            else ShowDiagnostics(result.Diagnostics);
        }

        void ShowMarkers(WorkflowValidationResult result)
        {
            validationMarkers = result.Diagnostics.GroupBy(diagnostic => diagnostic.ElementId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.OrderBy(diagnostic => diagnostic.IsWarning).First(), StringComparer.Ordinal);
            UpdateBoxes();
        }

        #endregion

        #region Files

        sealed class LayoutFile
        {
            public Dictionary<string, Point> Nodes { get; set; } = new();
            public List<string> Breakpoints { get; set; } = new();
        }

        static string LayoutFileName(string workflowFile) => workflowFile + ".workflowdesigner.layout.json";

        /// <summary>
        /// Positions of flowchart steps and states, and breakpoints, are kept beside the workflow: they are no part of it.
        /// </summary>
        void LoadLayout()
        {
            if (FileName == null || !File.Exists(LayoutFileName(FileName))) return;
            try {
                var layout = JsonSerializer.Deserialize<LayoutFile>(File.ReadAllText(LayoutFileName(FileName))) ?? new LayoutFile();
                positions = new Dictionary<string, Point>(layout.Nodes, StringComparer.Ordinal);
                foreach (var id in layout.Breakpoints)
                    try { session.ToggleBreakpoint(id); } catch (InvalidOperationException) { } // the activity is gone
                RefreshBreakpoints();
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) {
                Say("The layout of this workflow could not be read: " + exception.Message, MessageKind.Warning);
            }
        }

        public void Save(string fileName)
        {
            File.WriteAllText(fileName, session.ToXaml());
            FileName = fileName;
            var layoutFile = LayoutFileName(fileName);
            var used = positions.Where(entry => ParentOf(entry.Key)?.Type is "Flowchart" or "StateMachine").ToDictionary(entry => entry.Key, entry => entry.Value);
            if (used.Count == 0 && breakpoints.Count == 0) File.Delete(layoutFile);
            else File.WriteAllText(layoutFile, JsonSerializer.Serialize(new LayoutFile { Nodes = used, Breakpoints = breakpoints.ToList() }, new JsonSerializerOptions { WriteIndented = true }));
        }

        #endregion
    }
}
