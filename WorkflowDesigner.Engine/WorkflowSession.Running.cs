// Adapted from WorkflowDesigner.Host in lextudio/opendevelop-addins (MIT). See THIRD-PARTY-NOTICES.md.
using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Activities.XamlIntegration;

namespace RehostedWorkflowDesigner.Engine;

public sealed partial class WorkflowSession
{
	readonly object runGate = new();
	readonly HashSet<string> breakpoints = new(StringComparer.Ordinal);
	WorkflowApplication? runningApplication;
	WorkflowDebugRun? debugRun;
	bool wasCancelled;

	/// <summary>Runs the workflow as it is now and waits for its end, including the time it is paused at a
	/// breakpoint. Later edits do not affect the run.</summary>
	/// <param name="inputs">Values for the In arguments, as text.</param>
	/// <param name="extensions">Workflow extensions, for example a tracking participant or a service that activities use.</param>
	public WorkflowRunResult Run(IReadOnlyDictionary<string, string>? inputs = null, IEnumerable<object>? extensions = null)
	{
		var document = new WorkflowDocument();
		lock (documentGate) {
			if (Document.Root == null) return new WorkflowRunResult { Message = "No workflow is loaded." };
			// Run a copy: editing or validating the open document while a run is paused prepares its
			// activities again, which would take the compiled expressions away from the run.
			document.Reset(Document.ToXaml());
		}
		if (document.Root == null) return new WorkflowRunResult { Message = document.Error };
		var waitingStateMachines = StateMachinesWaitingForExternalEvent(document.Root);
		if (waitingStateMachines.Count != 0)
			return new WorkflowRunResult { Message = "StateMachine " + string.Join(", ", waitingStateMachines) + " starts with transitions that have no Trigger. This designer run has no external state-machine event source; add a Trigger such as Delay before running." };
		if (!document.TryCreateRunInputs(inputs, out var runInputs, out var inputError)) return new WorkflowRunResult { Message = inputError };
		try {
			var runtimeActivity = document.CreateRuntimeActivity();
			if (runtimeActivity == null) return new WorkflowRunResult { Message = "No workflow implementation is loaded." };
			if (TextExpressions(document.Root!).Any()) {
				// CoreWF adds only a few assemblies by itself. What passes the validation must compile here too.
				TextExpression.SetReferencesForImplementation(runtimeActivity, TextExpression.GetReferencesForImplementation(runtimeActivity)
					.Concat(ExpressionReferences.ForRun(activityLibraries)).ToList());
				ActivityXamlServices.Compile((DynamicActivity)runtimeActivity, new ActivityXamlServicesSettings { CompileExpressions = true });
			}
			var application = new WorkflowApplication(runtimeActivity, runInputs);
			WorkflowDebugRun debug;
			lock (runGate) {
				if (runningApplication != null) return new WorkflowRunResult { Message = "A workflow run is already active." };
				debug = new WorkflowDebugRun(BuildDebugIds(runtimeActivity), breakpoints,
					runInputs.ToDictionary(input => input.Key, input => input.Value?.ToString() ?? ""));
				wasCancelled = false;
				runningApplication = application;
				debugRun = debug;
			}
			var trace = new WorkflowTraceParticipant(debug);
			application.Extensions.Add(trace);
			foreach (var extension in extensions ?? Array.Empty<object>()) application.Extensions.Add(extension);
			using var completed = new ManualResetEventSlim();
			IDictionary<string, object> outputs = new Dictionary<string, object>();
			Exception? failure = null;
			application.Completed += args => { outputs = args.Outputs; completed.Set(); };
			application.Aborted += args => { failure = args.Reason; completed.Set(); };
			application.OnUnhandledException = args => { failure = args.UnhandledException; completed.Set(); return UnhandledExceptionAction.Abort; };
			application.Idle += args => debug.SetBookmarks(args.Bookmarks.Select(bookmark => new WorkflowBookmarkInfo { Name = bookmark.BookmarkName, OwnerDisplayName = bookmark.OwnerDisplayName }));
			application.Run();
			// A workflow that has reached Idle with external bookmarks is not hung: it is waiting
			// for its host. Do not impose the old fixed 30-second wall here, or a perfectly valid
			// event-driven activity becomes impossible to debug. Stop/Cancel or Resume Bookmark
			// remain explicit user-controlled ways to finish that wait.
			completed.Wait();
			if (failure != null) return new WorkflowRunResult { WasCancelled = wasCancelled, Message = wasCancelled ? "Workflow cancelled." : failure.GetBaseException().Message, Trace = trace.Records };
			return new WorkflowRunResult {
				Succeeded = true,
				Message = outputs.Count == 0 ? "Workflow completed." : "Workflow completed with outputs.",
				Outputs = outputs.ToDictionary(output => output.Key, output => output.Value?.ToString() ?? ""),
				Trace = trace.Records
			};
		} catch (Exception exception) {
			return new WorkflowRunResult { WasCancelled = wasCancelled, Message = wasCancelled ? "Workflow cancelled." : exception.GetBaseException().Message };
		} finally {
			lock (runGate) {
				runningApplication = null;
				debugRun = null;
			}
		}
	}

	static List<string> StateMachinesWaitingForExternalEvent(Activity root)
	{
		var result = new List<string>();
		void Visit(Activity activity)
		{
			if (activity is StateMachine stateMachine && stateMachine.InitialState is { } initial && initial.Transitions.Count != 0 && initial.Transitions.All(transition => transition.Trigger == null)) result.Add(string.IsNullOrWhiteSpace(stateMachine.DisplayName) ? "(unnamed)" : stateMachine.DisplayName);
			foreach (var child in InspectChildren(activity)) Visit(child);
		}
		Visit(root);
		return result;
	}


	static Dictionary<string, string> BuildRuntimeIds(Activity runtimeRoot)
	{
		var result = new Dictionary<string, string>(StringComparer.Ordinal);
		// The executable root is a DynamicActivity wrapper so declared workflow arguments
		// are available. Its implementation remains the visual root and must therefore
		// retain path "" rather than becoming a synthetic "0" node for breakpoints.
		InspectChildren(runtimeRoot);
		// Not simply the first child: the default values of arguments are children too.
		var visualRoot = runtimeRoot is DynamicActivity wrapper ? wrapper.Implementation() : runtimeRoot;
		if (visualRoot != null) AddRuntimeIds(visualRoot, "", result);
		return result;
	}

	/// <summary>The activities where a run can pause: those that the user sees. An expression is a part of its
	/// activity, and the condition of a decision, which is no activity itself, stands for the decision.</summary>
	static Dictionary<string, string> BuildDebugIds(Activity runtimeRoot)
	{
		var result = BuildRuntimeIds(runtimeRoot);
		void Visit(Activity activity)
		{
			var path = activity.Id == null ? null : result.GetValueOrDefault(activity.Id);
			foreach (var child in InspectChildren(activity)) {
				Visit(child);
				// The body of a loop or a handler has a path of another kind, and is never an expression.
				if (path != null && child.Id != null && result.TryGetValue(child.Id, out var childPath) && childPath.Length > path.Length && int.TryParse(childPath[(path.Length == 0 ? 0 : path.Length + 1)..], out _)
					&& IsPartOfParent(activity, child, FindHolder(activity, child))) result.Remove(child.Id);
			}
			if (path == null || activity is not Flowchart flowchart) return;
			for (var index = 0; index < flowchart.Nodes.Count; index++)
				if (flowchart.Nodes[index] is FlowDecision { Condition.Id: { } conditionId }) result[conditionId] = (path.Length == 0 ? "" : path + ".") + "$decision-" + index;
		}
		Visit(runtimeRoot);
		return result;
	}

	static void AddRuntimeIds(Activity activity, string path, Dictionary<string, string> result)
	{
		// Inspecting the children is also what gives the activities their ids.
		var children = InspectChildren(activity);
		if (activity.Id == null) return; // a flowchart step that no connection leads to
		result[activity.Id] = path;
		if (GenericActivityShapes.SwitchShape.For(activity) is { } switchForChildren)
			children = children.Where(child => !switchForChildren.Branches.Any(branch => ReferenceEquals(branch, child)) && !ReferenceEquals(switchForChildren.Default, child)).ToArray();
		if (activity is TryCatch tryCatchForChildren)
			children = children.Where(child => !tryCatchForChildren.Catches.Any(@catch => ReferenceEquals((@catch.GetType().GetProperty("Action")?.GetValue(@catch) as ActivityDelegate)?.Handler, child))).ToArray();
		// CoreWF wraps the branches in activities of its own. The branches themselves are added below.
		if (activity is Pick) children = Array.Empty<Activity>();
		if (GenericActivityShapes.ForEachShape.For(activity) is { } loopForChildren)
			children = children.Where(child => !ReferenceEquals(loopForChildren.Handler, child) && !ReferenceEquals(loopForChildren.ValuesExpression, child)).ToArray();
		// StateMachine inspection exposes implementation activities from State/Transition as if
		// they were direct children. They belong exclusively to the virtual State nodes below;
		// rendering them here duplicates the tree and gives them unstable ordinary paths.
		if (activity is StateMachine) children = Array.Empty<Activity>();
		for (var index = 0; index < children.Length; index++)
			AddRuntimeIds(children[index], path.Length == 0 ? index.ToString() : path + "." + index, result);
		if (activity is StateMachine stateMachineForRuntimeIds) {
			for (var index = 0; index < stateMachineForRuntimeIds.States.Count; index++) {
				var state = stateMachineForRuntimeIds.States[index];
				var statePath = (path.Length == 0 ? "" : path + ".") + "$state-" + index;
				if (state.Entry != null) AddRuntimeIds(state.Entry, statePath + ".0", result);
				if (state.Exit != null) AddRuntimeIds(state.Exit, statePath + ".1", result);
				for (var transitionIndex = 0; transitionIndex < state.Transitions.Count; transitionIndex++) {
					var transition = state.Transitions[transitionIndex];
					var transitionPath = statePath + ".$transition-" + transitionIndex;
					if (transition.Trigger != null) AddRuntimeIds(transition.Trigger, transitionPath + ".0", result);
					if (transition.Action != null) AddRuntimeIds(transition.Action, transitionPath + ".1", result);
				}
			}
		}
		if (GenericActivityShapes.SwitchShape.For(activity) is { } switchForRuntimeIds) {
			// Case element ids are ordinal, so this must walk the cases in the same enumeration
			// order the tree projection uses.
			var caseKeys = switchForRuntimeIds.Keys;
			for (var index = 0; index < caseKeys.Count; index++)
				if (switchForRuntimeIds.ActivityAt(index) is { } branch) AddRuntimeIds(branch, (path.Length == 0 ? "" : path + ".") + "$case-" + index + ".0", result);
			if (switchForRuntimeIds.Default != null) AddRuntimeIds(switchForRuntimeIds.Default, (path.Length == 0 ? "" : path + ".") + "$default.0", result);
		}
		if (activity is TryCatch tryCatchForRuntimeIds)
			for (var index = 0; index < tryCatchForRuntimeIds.Catches.Count; index++)
				if (tryCatchForRuntimeIds.Catches[index].GetType().GetProperty("Action")?.GetValue(tryCatchForRuntimeIds.Catches[index]) is ActivityDelegate action && action.Handler != null)
					AddRuntimeIds(action.Handler, (path.Length == 0 ? "" : path + ".") + "$catch-" + index + ".0", result);
		if (activity is Pick pickForRuntimeIds)
			for (var index = 0; index < pickForRuntimeIds.Branches.Count; index++) {
				var branchPath = (path.Length == 0 ? "" : path + ".") + "$pick-" + index;
				if (pickForRuntimeIds.Branches[index].Trigger != null) AddRuntimeIds(pickForRuntimeIds.Branches[index].Trigger!, branchPath + ".0", result);
				if (pickForRuntimeIds.Branches[index].Action != null) AddRuntimeIds(pickForRuntimeIds.Branches[index].Action!, branchPath + ".1", result);
			}
		if (GenericActivityShapes.ForEachShape.For(activity) is { Handler: { } loopHandler } loopForRuntimeIds)
			AddRuntimeIds(loopHandler, (path.Length == 0 ? "" : path + ".") + (loopForRuntimeIds.IsParallel ? "$parallelforeach-body.0" : "$foreach-body.0"), result);
	}

	public bool CancelRun()
	{
		WorkflowApplication application;
		lock (runGate) {
			if (runningApplication == null) return false;
			wasCancelled = true;
			debugRun?.Cancel();
			application = runningApplication;
		}
		// Outside the lock: this waits for the activity that is executing.
		application.Abort("Cancelled from Workflow Designer.");
		return true;
	}

	bool CanBreakAt(string elementId) => Document.TryFindFlowDecision(elementId, out _, out _) || Document.Find(elementId) != null;

	public WorkflowDebugState ToggleBreakpoint(string elementId)
	{
		lock (documentGate) lock (runGate) {
			if (!CanBreakAt(elementId)) throw new InvalidOperationException("Breakpoints can only be set on activities.");
			if (!breakpoints.Add(elementId)) breakpoints.Remove(elementId);
			debugRun?.SetBreakpoints(breakpoints);
			return DebugState();
		}
	}

	public WorkflowDebugState GetDebugState()
	{
		lock (documentGate) lock (runGate) return DebugState();
	}

	public bool ContinueRun()
	{
		lock (runGate) return debugRun?.Resume(WorkflowDebugRun.StepMode.None) == true;
	}

	public bool ResumeBookmark(string bookmarkName, string? value = null)
	{
		lock (runGate) {
			if (runningApplication == null || string.IsNullOrWhiteSpace(bookmarkName)) return false;
			debugRun?.ClearBookmarks();
			return runningApplication.ResumeBookmark(bookmarkName, value) == BookmarkResumptionResult.Success;
		}
	}

	public bool StepRun()
	{
		lock (runGate) return debugRun?.Resume(WorkflowDebugRun.StepMode.Next) == true;
	}

	public bool StepOverRun()
	{
		lock (runGate) return debugRun?.Resume(WorkflowDebugRun.StepMode.Over) == true;
	}

	public bool StepOutRun()
	{
		lock (runGate) return debugRun?.Resume(WorkflowDebugRun.StepMode.Out) == true;
	}

	WorkflowDebugState DebugState()
	{
		var run = debugRun;
		var debug = run?.Snapshot();
		var currentElementId = debug?.CurrentElementId ?? "";
		return new WorkflowDebugState {
			IsRunning = runningApplication != null,
			IsPaused = debug?.IsPaused == true,
			IsIdle = debug?.IsIdle == true,
			CurrentElementId = currentElementId,
			BreakpointElementIds = breakpoints.OrderBy(id => id, StringComparer.Ordinal).ToList(),
			Inputs = run?.Inputs ?? new Dictionary<string, string>(),
			Bookmarks = run?.Bookmarks ?? new List<WorkflowBookmarkInfo>(),
			Trace = debug?.Trace ?? new List<string>(),
			CallStack = debug?.IsPaused == true ? DebugStack(Document, currentElementId) : new List<WorkflowDebugFrame>()
		};
	}

	static List<WorkflowDebugFrame> DebugStack(WorkflowDocument document, string elementId)
	{
		var result = new List<WorkflowDebugFrame>();
		var ids = new List<string> { "" };
		if (!string.IsNullOrEmpty(elementId)) {
			var current = "";
			foreach (var part in elementId.Split('.', StringSplitOptions.RemoveEmptyEntries)) {
				current = current.Length == 0 ? part : current + "." + part;
				ids.Add(current);
			}
		}
		foreach (var id in ids) {
			var activity = document.Find(id);
			var marker = id.Split('.', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(part => part.StartsWith('$'));
			var typeName = activity?.GetType().Name ?? (marker?.StartsWith("$case-", StringComparison.Ordinal) == true ? "Switch case" : marker?.StartsWith("$state-", StringComparison.Ordinal) == true ? "State" : marker?.StartsWith("$transition-", StringComparison.Ordinal) == true ? "Transition" : "Workflow scope");
			var displayName = document.TryFindTransition(id, out _, out var transition, out _, out var transitionSuffix) && transitionSuffix.Length == 0 ? transition.DisplayName
				: document.TryFindFlowDecision(id, out var decision, out _) ? decision.DisplayName
				: document.TryFindState(id, out _, out var state, out _, out var stateSuffix) && stateSuffix.Length == 0 ? state.DisplayName
				: activity?.DisplayName;
			result.Add(new WorkflowDebugFrame { ElementId = id, TypeName = typeName, DisplayName = string.IsNullOrWhiteSpace(displayName) ? (id.Length == 0 ? "Workflow" : typeName) : displayName });
		}
		return result;
	}

	sealed class WorkflowTraceParticipant : TrackingParticipant
	{
		readonly WorkflowDebugRun debug;
		public List<string> Records { get; } = new();
		public WorkflowTraceParticipant(WorkflowDebugRun debug)
		{
			this.debug = debug;
			TrackingProfile = new TrackingProfile();
			var activityStates = new ActivityStateQuery();
			activityStates.States.Add("*");
			TrackingProfile.Queries.Add(activityStates);
			TrackingProfile.Queries.Add(new ActivityScheduledQuery { ActivityName = "*", ChildActivityName = "*" });
		}

		protected override void Track(TrackingRecord record, TimeSpan timeout)
		{
			if (record is ActivityStateRecord state) {
				var entry = state.Activity.Name + ": " + state.State;
				Records.Add(entry);
				debug.Record(entry);
			}
			// This one comes before the activity runs. CoreWF delivers "Executing" only afterwards.
			if (record is ActivityScheduledRecord scheduled) debug.Observe(scheduled.Child.Id);
		}
	}

	/// <summary>Blocks the workflow tracking callback at configured activities. CoreWF invokes a
	/// tracking participant on the execution path, which makes this a real runtime pause rather
	/// than a post-run trace viewer. The session releases it through Continue/Step/Cancel.</summary>
	sealed class WorkflowDebugRun
	{
		readonly Dictionary<string, string> activityIds;
		readonly HashSet<string> breakpoints;
		readonly Dictionary<string, string> inputs;
		readonly List<WorkflowBookmarkInfo> bookmarks = new();
		readonly ManualResetEventSlim resume = new(false);
		readonly object gate = new();
		StepMode stepMode;
		string stepOrigin = "";
		bool cancelled;
		readonly List<string> trace = new();
		public bool IsPaused { get; private set; }
		public bool IsIdle { get; private set; }
		public string CurrentElementId { get; private set; } = "";
		public Dictionary<string, string> Inputs { get { lock (gate) return new Dictionary<string, string>(inputs); } }
		public List<WorkflowBookmarkInfo> Bookmarks { get { lock (gate) return bookmarks.Select(bookmark => new WorkflowBookmarkInfo { Name = bookmark.Name, OwnerDisplayName = bookmark.OwnerDisplayName }).ToList(); } }
		public (bool IsPaused, bool IsIdle, string CurrentElementId, List<string> Trace) Snapshot()
		{
			lock (gate) return (IsPaused, IsIdle, CurrentElementId, trace.ToList());
		}
		public void Record(string entry)
		{
			lock (gate) trace.Add(entry);
		}
		public void SetBookmarks(IEnumerable<WorkflowBookmarkInfo> values)
		{
			lock (gate) { bookmarks.Clear(); bookmarks.AddRange(values); IsIdle = bookmarks.Count != 0; }
		}
		public void ClearBookmarks()
		{
			lock (gate) { bookmarks.Clear(); IsIdle = false; }
		}
		public enum StepMode { None, Next, Over, Out }

		public WorkflowDebugRun(Dictionary<string, string> activityIds, IEnumerable<string> breakpoints, Dictionary<string, string> inputs)
		{
			this.activityIds = activityIds;
			this.breakpoints = new HashSet<string>(breakpoints, StringComparer.Ordinal);
			this.inputs = inputs;
		}

		public void Observe(string runtimeActivityId)
		{
			lock (gate) {
				// Cancel ends a pause; the abort that follows takes a moment, and must not find a new one.
				if (cancelled) return;
				if (!activityIds.TryGetValue(runtimeActivityId, out var elementId)) return;
				var pauseForStep = stepMode switch {
					StepMode.Next => true,
					StepMode.Over => stepOrigin.Length != 0 && !elementId.StartsWith(stepOrigin + ".", StringComparison.Ordinal),
					StepMode.Out => OutsideParentScope(elementId, stepOrigin),
					_ => false
				};
				if (!breakpoints.Contains(elementId) && !pauseForStep) return;
				CurrentElementId = elementId;
				stepMode = StepMode.None;
				IsPaused = true;
				resume.Reset();
			}
			resume.Wait();
		}

		public void SetBreakpoints(IEnumerable<string> ids)
		{
			lock (gate) { breakpoints.Clear(); breakpoints.UnionWith(ids); }
		}

		static string Parent(string id) => id.LastIndexOf('.') is var index and >= 0 ? id[..index] : "";
		static bool OutsideParentScope(string candidate, string origin)
		{
			var scope = Parent(origin);
			return scope.Length > 0 && candidate != scope && !candidate.StartsWith(scope + ".", StringComparison.Ordinal);
		}

		public bool Resume(StepMode mode)
		{
			lock (gate) {
				if (!IsPaused || cancelled) return false;
				stepOrigin = CurrentElementId;
				stepMode = mode;
				IsPaused = false;
				resume.Set();
				return true;
			}
		}

		public void Cancel()
		{
			lock (gate) {
				cancelled = true;
				IsPaused = false;
				resume.Set();
			}
		}
	}
}
