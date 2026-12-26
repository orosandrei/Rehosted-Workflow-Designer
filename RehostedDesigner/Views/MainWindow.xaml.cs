using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MeetupWfIntro.MeetupActivityLibrary;
using Microsoft.Win32;
using RehostedWorkflowDesigner.Designer;
using RehostedWorkflowDesigner.Engine;
using RehostedWorkflowDesigner.Helpers;

namespace RehostedWorkflowDesigner.Views
{
    public partial class MainWindow : IUserNotifier
    {
        const string ApplicationTitle = "Rehosted WF Designer Showcase";
        const string FileFilter = "Workflows (.xaml)|*.xaml";

        // Their activities are in the toolbox, and can be used by the workflows that are opened.
        static readonly Assembly[] ActivityLibraries = { typeof(IUserNotifier).Assembly };

        // Written by the designer of .NET Framework, and lost when this app saves the file.
        static readonly Regex OldLayout = new Regex(@"schemas\.microsoft\.com/netfx/20\d\d/xaml/activities/presentation");

        readonly ToolboxPanel _toolbox = new ToolboxPanel();
        readonly PropertyPanel _properties = new PropertyPanel();
        readonly ConsoleWriter _consoleWriter = new ConsoleWriter();
        WorkflowCanvas _canvas;
        bool _isModified;
        bool _hasOldLayout;
        bool _closeWhenStopped;

        public MainWindow()
        {
            InitializeComponent();

            WfToolboxBorder.Child = _toolbox;
            WfPropertyBorder.Child = _properties;
            _toolbox.ItemChosen += item => _canvas.AddToSelection(item);

            _consoleWriter.WriteEvent += ConsoleOutput.Append;
            Console.SetOut(_consoleWriter);

            NewWorkflow("defaultWorkflowCSharp.xaml", prefersVisualBasic: false);
            // Later, as a message about the file needs this window
            if (Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(File.Exists) is { } fileName)
                Loaded += (sender, e) => Dispatcher.BeginInvoke(() => OpenWorkflow(fileName));
            _toolbox.Show(_canvas.Session.GetToolbox());
            ShowMessage(string.Format("Loaded Activities: {0}", _canvas.Session.GetToolbox().Count), MessageKind.Info);

            // The first use of the compiler takes seconds. This way the user does not wait for it.
            var session = new WorkflowSession(_canvas.Session.ToXaml(), ActivityLibraries);
            Task.Run(() => session.CompleteExpression("=\"\".", "", ""));
        }


        #region Workflow Files

        void NewWorkflow(string template, bool prefersVisualBasic)
        {
            var session = new WorkflowSession(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, template)), ActivityLibraries);
            _hasOldLayout = false;
            Show(new WorkflowCanvas(session, null) { PrefersVisualBasic = prefersVisualBasic });
        }

        bool OpenWorkflow(string fileName)
        {
            string error;
            try
            {
                var xaml = File.ReadAllText(fileName);
                var session = new WorkflowSession(xaml, ActivityLibraries);
                var state = session.GetState();
                if (state.Accepted)
                {
                    _hasOldLayout = OldLayout.IsMatch(xaml);
                    Show(new WorkflowCanvas(session, Path.GetFullPath(fileName)));
                    return true;
                }
                var missing = WorkflowSession.GetMissingLibraries(xaml, ActivityLibraries);
                error = missing.Count == 0 ? state.Error : "The workflow uses libraries that this app does not have: " + string.Join(", ", missing) + ".";
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                error = ex.Message;
            }
            MessageBox.Show(this, error, "Cannot open " + Path.GetFileName(fileName), MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        void Show(WorkflowCanvas canvas)
        {
            _canvas = canvas;
            _canvas.Message += ShowMessage;
            _canvas.Edited += (sender, e) => SetModified(true);
            _canvas.DebugStateChanged += (sender, debug) => ShowDebugState(debug);
            _properties.Attach(_canvas);
            WfDesignerBorder.Child = _canvas;
            ConsoleExecutionLog.Reset();
            ConsoleOutput.Reset();
            DebugList.Items.Clear();
            SetModified(false);
            ShowMessage("", MessageKind.Info);
            CommandManager.InvalidateRequerySuggested();
        }

        bool SaveWorkflow(bool askForName)
        {
            if (!_properties.CommitPending()) return false;
            var fileName = _canvas.FileName;
            if (askForName || fileName == null)
            {
                var dialogSave = new SaveFileDialog { Title = "Save Workflow", Filter = FileFilter, DefaultExt = ".xaml", FileName = Path.GetFileName(fileName ?? "") };
                if (dialogSave.ShowDialog(this) != true) return false;
                fileName = dialogSave.FileName;
            }
            else if (_hasOldLayout && MessageBox.Show(this, "This file has layout data of the .NET Framework designer. It is lost when you save the file here. The workflow itself stays the same.\n\nOverwrite the file?",
                         "Save Workflow", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return false;

            try
            {
                _canvas.Save(fileName);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(this, ex.Message, "Save Workflow", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            _hasOldLayout = false;
            SetModified(false);
            ShowMessage("Saved " + fileName, MessageKind.Success);
            return true;
        }

        /// <summary>
        /// Asks what to do with unsaved changes. Returns false when the user wants to keep working on them
        /// </summary>
        bool CanDiscard()
        {
            _properties.CommitPending();
            if (!_isModified) return true;
            var answer = MessageBox.Show(this, "Save the changes to " + (Path.GetFileName(_canvas.FileName) ?? "the new workflow") + "?", ApplicationTitle, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            return answer == MessageBoxResult.No || answer == MessageBoxResult.Yes && SaveWorkflow(askForName: false);
        }

        void SetModified(bool isModified)
        {
            _isModified = isModified;
            Title = (isModified ? "*" : "") + (Path.GetFileName(_canvas.FileName) ?? "New Workflow") + " - " + ApplicationTitle;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel) return;
            if (!_closeWhenStopped && !CanDiscard()) e.Cancel = true;
            else if (_canvas.IsRunning)
            {
                // Closes when the workflow has ended
                e.Cancel = true;
                _closeWhenStopped = true;
                _canvas.Stop();
            }
        }

        #endregion


        #region Messages, Log and Call Stack

        void ShowMessage(string message, MessageKind kind)
        {
            LabelStatusBar.Text = message.Split('\n')[0].TrimEnd();
            LabelStatusBar.ToolTip = message.Length > 0 ? message : null;
            StatusBar.Background = new SolidColorBrush(kind switch
            {
                MessageKind.Success => Color.FromRgb(0x2E, 0x7D, 0x32),
                MessageKind.Warning => Color.FromRgb(0x9A, 0x62, 0x00),
                MessageKind.Error => Color.FromRgb(0xB3, 0x26, 0x1E),
                _ => Color.FromRgb(0x5A, 0x64, 0x72)
            });
        }

        void ShowDebugState(WorkflowDebugState debug)
        {
            DebugList.Items.Clear();
            if (!debug.IsPaused) return;
            // The innermost activity first, as in other debuggers
            foreach (var frame in debug.CallStack.AsEnumerable().Reverse())
                DebugList.Items.Add(new ListBoxItem { Content = _canvas.Describe(frame.ElementId) ?? frame.DisplayName, Tag = frame.ElementId });
            foreach (var input in debug.Inputs)
                DebugList.Items.Add(new ListBoxItem { Content = input.Key + " = " + input.Value, Foreground = Brushes.DimGray });
        }

        void DebugList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DebugList.SelectedItem is ListBoxItem { Tag: string id }) _canvas.Reveal(id);
        }

        /// <summary>
        /// The ShowMessageBox activity ends up here, on the thread of the workflow
        /// </summary>
        void IUserNotifier.Show(string message)
        {
            Dispatcher.Invoke(() => MessageBox.Show(this, message, "Workflow"));
        }

        #endregion


        #region Commands Handlers - Executed

        void CmdWorkflowNewCSharp(object sender, ExecutedRoutedEventArgs e)
        {
            if (!_canvas.IsRunning && CanDiscard()) NewWorkflow("defaultWorkflowCSharp.xaml", prefersVisualBasic: false);
        }

        void CmdWorkflowNewVB(object sender, ExecutedRoutedEventArgs e)
        {
            if (!_canvas.IsRunning && CanDiscard()) NewWorkflow("defaultWorkflow.xaml", prefersVisualBasic: true);
        }

        void CmdWorkflowOpen(object sender, ExecutedRoutedEventArgs e)
        {
            if (!CanDiscard()) return;
            var dialogOpen = new OpenFileDialog { Title = "Open Workflow", Filter = FileFilter };
            if (dialogOpen.ShowDialog(this) == true) OpenWorkflow(dialogOpen.FileName);
        }

        void CmdWorkflowSave(object sender, ExecutedRoutedEventArgs e) => SaveWorkflow(askForName: false);

        void CmdWorkflowSaveAs(object sender, ExecutedRoutedEventArgs e) => SaveWorkflow(askForName: true);

        void CmdClose(object sender, ExecutedRoutedEventArgs e) => Close();

        void CmdUndo(object sender, ExecutedRoutedEventArgs e) => _canvas.Undo();

        void CmdRedo(object sender, ExecutedRoutedEventArgs e) => _canvas.Redo();

        /// <summary>
        /// Executes the current workflow, or continues it when it is paused
        /// </summary>
        async void CmdWorkflowRun(object sender, ExecutedRoutedEventArgs e)
        {
            if (_canvas.IsPaused)
            {
                _canvas.Continue();
                return;
            }
            if (!_properties.CommitPending()) return;

            ConsoleExecutionLog.Reset();
            ConsoleOutput.Reset();
            var executionLog = new CustomTrackingParticipant();
            executionLog.Tracked += line => ConsoleExecutionLog.Append(line + Environment.NewLine);

            try
            {
                var result = await _canvas.Run(new object[] { executionLog, this });
                if (result == null) return;
                foreach (var output in result.Outputs)
                    ConsoleOutput.Append(string.Format("[{0}] {1}", output.Key, output.Value) + Environment.NewLine);
                if (!result.Succeeded) ConsoleOutput.Append(result.Message + Environment.NewLine);
                ShowMessage(result.Message, result.Succeeded ? MessageKind.Success : result.WasCancelled ? MessageKind.Info : MessageKind.Error);
            }
            catch (Exception ex)
            {
                ConsoleOutput.Append(ex + Environment.NewLine);
                ShowMessage(ex.Message, MessageKind.Error);
            }
            if (_closeWhenStopped) Close();
        }

        void CmdWorkflowStop(object sender, ExecutedRoutedEventArgs e) => _canvas.Stop();

        async void CmdWorkflowValidate(object sender, ExecutedRoutedEventArgs e)
        {
            if (_properties.CommitPending()) await _canvas.ValidateNow();
        }

        void CmdWorkflowBreakpoint(object sender, ExecutedRoutedEventArgs e) => _canvas.ToggleBreakpoint();

        void CmdWorkflowContinue(object sender, ExecutedRoutedEventArgs e) => _canvas.Continue();

        void CmdWorkflowStepInto(object sender, ExecutedRoutedEventArgs e) => _canvas.StepInto();

        void CmdWorkflowStepOver(object sender, ExecutedRoutedEventArgs e) => _canvas.StepOver();

        void CmdWorkflowStepOut(object sender, ExecutedRoutedEventArgs e) => _canvas.StepOut();

        #endregion


        #region Commands Handlers - CanExecute

        void CanEdit(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _canvas != null && !_canvas.IsRunning;

        void CanUndo(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _canvas != null && _canvas.State.CanUndo;

        void CanRedo(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _canvas != null && _canvas.State.CanRedo;

        void CanRun(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _canvas != null && (!_canvas.IsRunning || _canvas.IsPaused);

        void CanStop(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _canvas != null && _canvas.IsRunning;

        void CanStep(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _canvas != null && _canvas.IsPaused;

        void CanToggleBreakpoint(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _canvas != null && _canvas.CanToggleBreakpoint;

        #endregion
    }
}
