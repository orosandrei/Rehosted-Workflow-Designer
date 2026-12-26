// Adapted from the workflow designer view in lextudio/opendevelop-addins (MIT). See THIRD-PARTY-NOTICES.md.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using RehostedWorkflowDesigner.Engine;

#nullable enable

namespace RehostedWorkflowDesigner.Designer
{
    /// <summary>Running the workflow, breakpoints and stepping.</summary>
    public sealed partial class WorkflowCanvas
    {
        static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

        HashSet<string> breakpoints = new(StringComparer.Ordinal);
        string? pausedId;

        /// <summary>Raised when the run starts, pauses, continues and ends.</summary>
        public event EventHandler<WorkflowDebugState>? DebugStateChanged;

        public bool IsRunning { get; private set; }
        public bool IsPaused => pausedId != null;

        void RefreshBreakpoints() => breakpoints = session.GetDebugState().BreakpointElementIds.ToHashSet(StringComparer.Ordinal);

        /// <summary>
        /// Asks for the values of the arguments, runs the workflow and returns when it has ended.
        /// Returns null when the user cancels, or when it runs already.
        /// </summary>
        public async Task<WorkflowRunResult?> Run(IEnumerable<object> extensions)
        {
            if (IsRunning || AskForInputs() is not { } inputs) return null;
            IsRunning = true;
            Say("Running…");
            try {
                // The compiler reports the same errors, but not where they are.
                var validation = await Task.Run(session.ValidateWorkflow);
                ShowMarkers(validation);
                if (!validation.IsValid) {
                    var errors = validation.Diagnostics.Where(diagnostic => !diagnostic.IsWarning).ToList();
                    return new WorkflowRunResult { Message = string.Join(Environment.NewLine, errors.Select(Describe)) };
                }
                var run = Task.Run(() => session.Run(inputs, extensions));
                while (!run.IsCompleted) {
                    ShowDebugState(session.GetDebugState());
                    await Task.WhenAny(run, Task.Delay(PollInterval));
                }
                return await run;
            } finally {
                IsRunning = false;
                ShowDebugState(session.GetDebugState());
                CommandManager.InvalidateRequerySuggested();
            }
        }

        (bool, bool, string) lastDebugState;

        void ShowDebugState(WorkflowDebugState debug)
        {
            var current = (debug.IsPaused, debug.IsIdle, debug.CurrentElementId);
            if (current == lastDebugState) return;
            lastDebugState = current;

            pausedId = debug.IsPaused ? debug.CurrentElementId : null;
            if (pausedId != null) {
                Reveal(pausedId);
                Say("Paused at " + (debug.CallStack.LastOrDefault()?.DisplayName ?? "an activity") + ".", MessageKind.Warning);
            } else if (debug.IsIdle && debug.Bookmarks.FirstOrDefault(bookmark => !string.IsNullOrEmpty(bookmark.Name)) is { } waiting)
                Say("Waiting for \"" + waiting.Name + "\".");
            else if (IsRunning) Say("Running…");
            UpdateBoxes();
            DebugStateChanged?.Invoke(this, debug);
            CommandManager.InvalidateRequerySuggested();
        }

        public bool CanToggleBreakpoint => Selected != null;

        public void ToggleBreakpoint()
        {
            if (Selected is not { } node) return;
            try { session.ToggleBreakpoint(node.Id); }
            catch (InvalidOperationException exception) { Say(exception.Message, MessageKind.Error); }
            RefreshBreakpoints();
            UpdateBoxes();
        }

        public void Continue() => session.ContinueRun();
        public void StepInto() => session.StepRun();
        public void StepOver() => session.StepOverRun();
        public void StepOut() => session.StepOutRun();

        public void Stop()
        {
            if (!IsRunning) return;
            Say("Stopping…");
            Task.Run(session.CancelRun);
        }
    }
}
