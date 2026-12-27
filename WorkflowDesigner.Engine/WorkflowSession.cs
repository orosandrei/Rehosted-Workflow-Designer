// Adapted from WorkflowDesigner.Host in lextudio/opendevelop-addins (MIT). See THIRD-PARTY-NOTICES.md.
using System.Activities;
using System.Reflection;
using System.Text.RegularExpressions;

namespace RehostedWorkflowDesigner.Engine;

/// <summary>One open workflow: editing with undo, expressions, validation, and running it with breakpoints.
/// Edits throw <see cref="InvalidOperationException"/> when the workflow does not allow them. Every method can
/// be called from any thread; <see cref="Run"/> returns only when the workflow has ended.</summary>
public sealed partial class WorkflowSession
{
	static readonly object clipboardGate = new();
	static List<string> clipboard = new();

	readonly object documentGate = new();
	readonly IReadOnlyList<Assembly> activityLibraries;
	readonly Stack<HistoryEntry> undoStack = new();
	readonly Stack<HistoryEntry> redoStack = new();
	Dictionary<string, object> elements = new();
	long version;

	/// <param name="xaml">The workflow. Check <see cref="DesignerSessionState.Accepted"/> of <see cref="GetState"/> for load errors.</param>
	/// <param name="activityLibraries">Assemblies whose activities appear in the toolbox and whose types expressions can use.</param>
	public WorkflowSession(string xaml, IEnumerable<Assembly>? activityLibraries = null)
	{
		this.activityLibraries = activityLibraries?.ToArray() ?? Array.Empty<Assembly>();
		Document.Reset(NameAssembliesOfLocalTypes(xaml, this.activityLibraries));
		CurrentState();
	}

	internal WorkflowDocument Document { get; } = new();

	public DesignerSessionState GetState() { lock (documentGate) return CurrentState(); }

	public string ToXaml() { lock (documentGate) return Document.ToXaml(); }

	public DesignerSessionState SetProperty(string elementId, string propertyName, string value) =>
		Edit(() => Document.SetProperty(elementId, propertyName, TextForObject(elementId, propertyName, value)), "'" + value + "' is not a valid value for " + propertyName.TrimStart('$') + ".");

	/// <summary>CoreWF has no literals of type Object. Plain text for such an argument becomes a string expression.</summary>
	string TextForObject(string elementId, string propertyName, string value)
	{
		if (value.Length == 0 || value[0] is '=' or '@' || Document.GetExpressionType(elementId, propertyName) != typeof(object)) return value;
		return TextExpressions(Document.Root!).FirstOrDefault() is System.Activities.Expressions.ITextExpression { Language: "VB" }
			? "=vb:\"" + value.Replace("\"", "\"\"") + "\""
			: "=" + Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(value, quote: true);
	}

	/// <summary>The libraries that a workflow uses and that cannot be loaded, to explain why it does not open.</summary>
	public static IReadOnlyList<string> GetMissingLibraries(string xaml, IEnumerable<Assembly> activityLibraries)
	{
		// Visual Studio also declares the namespace of the workflow's own class, which needs no library.
		var ownClass = Regex.Match(xaml, "x:Class=[\"'](?:[^\"']*\\.)?([^\"'.]+)[\"']").Groups[1].Value;
		var unnamed = LocalNamespace.Matches(NameAssembliesOfLocalTypes(xaml, activityLibraries))
			.Where(match => Regex.Matches(xaml, @"\b" + Regex.Escape(match.Groups["prefix"].Value) + @":(\w+)").Any(use => use.Groups[1].Value != ownClass))
			.Select(match => "the library with the namespace " + match.Groups["namespace"].Value);
		return MissingNamedLibraries(xaml, activityLibraries).Concat(unnamed).Distinct().ToList();
	}

	static readonly Regex LocalNamespace = new("""xmlns:(?<prefix>[\w.-]+)\s*=\s*["']clr-namespace:(?<namespace>[^;"']+)(?=["'])""");

	/// <summary>Visual Studio leaves the assembly out for types in the project of the workflow. Here such
	/// types come from an activity library, and the XAML reader only finds them when it is named.</summary>
	static string NameAssembliesOfLocalTypes(string xaml, IEnumerable<Assembly> activityLibraries) =>
		LocalNamespace.Replace(xaml, match =>
			activityLibraries.FirstOrDefault(library => library.GetTypes().Any(type => type.Namespace == match.Groups["namespace"].Value)) is { } library
				? match.Value + ";assembly=" + library.GetName().Name
				: match.Value);

	static IEnumerable<string> MissingNamedLibraries(string xaml, IEnumerable<Assembly> activityLibraries) =>
		Regex.Matches(xaml, "clr-namespace:[^;\"']*;assembly=([^\"']+)").Select(match => match.Groups[1].Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
			.Where(name => activityLibraries.All(library => !string.Equals(library.GetName().Name, name, StringComparison.OrdinalIgnoreCase)))
			.Where(name => {
				try { Assembly.Load(name); return false; }
				catch (Exception exception) when (exception is IOException or BadImageFormatException) { return true; }
			});

	/// <param name="typeName">The type name of a toolbox item. A generic activity needs its type argument filled in, see <see cref="CloseGenericType"/>.</param>
	/// <param name="index">The position in a list of activities, or -1 for the end.</param>
	/// <param name="slot">One of the parent's <see cref="DesignerElementNode.EmptySlots"/>, or null for the first.</param>
	public DesignerSessionState AddElement(string parentId, string typeName, int index = -1, string? slot = null) =>
		Edit(() => Place(Document.AddChild(parentId, typeName), parentId, index, slot), "This activity cannot be added here.");

	/// <summary>Moves an activity, with everything in it, into another container. The position is that before the move.</summary>
	public DesignerSessionState MoveElement(string elementId, string targetParentId, int index = -1, string? slot = null) =>
		Edit(() => {
			if (targetParentId == elementId || targetParentId.StartsWith(elementId + ".", StringComparison.Ordinal)) return null;
			if (!elements.TryGetValue(targetParentId, out var target) || !Document.Copy(new[] { elementId })) return null;
			var contents = Document.Clipboard.ToList();
			if (ActivityList(target)?.IndexOf(elements[elementId]) is >= 0 and var from && from < index) index--;
			if (!Document.RemoveMany(new[] { elementId })) return null;
			CurrentState();
			var parentId = IdOf(target);
			return Place(Document.Paste(parentId, contents)?.LastOrDefault(), parentId, index, slot);
		}, "The activity cannot be moved there.");

	public DesignerSessionState DeleteElements(params string[] elementIds) =>
		Edit(() => Document.RemoveMany(elementIds), "The selected item cannot be deleted.");

	public bool CopyElements(params string[] elementIds)
	{
		lock (documentGate) {
			if (!Document.Copy(elementIds)) return false;
			lock (clipboardGate) clipboard = Document.Clipboard.ToList();
			return true;
		}
	}

	public DesignerSessionState CutElements(params string[] elementIds)
	{
		lock (documentGate) {
			if (!CopyElements(elementIds)) throw new InvalidOperationException("The selected item cannot be cut.");
			return DeleteElements(elementIds);
		}
	}

	public DesignerSessionState PasteElements(string parentId)
	{
		List<string> contents;
		lock (clipboardGate) contents = clipboard;
		return Edit(() => Document.Paste(parentId, contents)?.LastOrDefault(), "The clipboard contents cannot be pasted here.");
	}

	/// <summary>Moves an activity among its siblings: -1 is one place up, 1 one place down.</summary>
	public DesignerSessionState MoveElement(string elementId, int offset) =>
		Edit(() => {
			if (!elements.TryGetValue(elementId, out var activity) || Document.MoveSibling(elementId, offset) == null) return null;
			CurrentState();
			return IdOf(activity);
		}, "The selected activity cannot move in this container.");

	public DesignerSessionState Undo() => RestoreHistory(undoStack, redoStack, forward: false, "Nothing to undo.");
	public DesignerSessionState Redo() => RestoreHistory(redoStack, undoStack, forward: true, "Nothing to redo.");

	public List<WorkflowArgumentInfo> GetArguments()
	{
		lock (documentGate) return Document.GetArguments().Select(argument => new WorkflowArgumentInfo { Name = argument.Name, TypeName = argument.TypeName, Direction = argument.Direction, DefaultValue = argument.DefaultValue }).ToList();
	}

	public DesignerSessionState AddArgument(string name, string typeName, string defaultValue, string direction = "In") =>
		Edit(() => Document.AddArgument(name, typeName, defaultValue, direction), "The argument was not added. Check its name, direction, type and default value.");

	public DesignerSessionState UpdateArgument(string oldName, string newName, string typeName, string defaultValue, string direction = "In") =>
		Edit(() => Document.UpdateArgument(oldName, newName, typeName, defaultValue, direction), "The argument was not changed. Check its name, direction, type and default value.");

	public DesignerSessionState RemoveArgument(string name) =>
		Edit(() => Document.RemoveArgument(name), "The argument '" + name + "' cannot be removed.");

	public List<WorkflowVariableInfo> GetVariables()
	{
		lock (documentGate) return Document.GetVariables().Select(variable => new WorkflowVariableInfo { Name = variable.Name, TypeName = variable.TypeName, Scope = variable.Scope, ScopeId = variable.ScopeId, DefaultValue = variable.DefaultValue }).ToList();
	}

	/// <summary>The activities that can own variables. Only the scope properties of the results are filled in.</summary>
	public List<WorkflowVariableInfo> GetVariableScopes()
	{
		lock (documentGate) return Document.GetVariableScopes().Select(scope => new WorkflowVariableInfo { Scope = scope.Scope, ScopeId = scope.ScopeId }).ToList();
	}

	public DesignerSessionState AddVariable(string name, string typeName, string defaultValue, string scopeId = "") =>
		Edit(() => Document.AddVariable(name, typeName, defaultValue, scopeId), "The variable was not added. Check its scope, name, type and default value.");

	public DesignerSessionState UpdateVariable(string oldName, string newName, string typeName, string defaultValue, string scopeId = "") =>
		Edit(() => Document.UpdateVariable(oldName, newName, typeName, defaultValue, scopeId), "The variable was not changed. Check its name, type and default value.");

	public DesignerSessionState RemoveVariable(string name, string scopeId = "") =>
		Edit(() => Document.RemoveVariable(name, scopeId), "The variable '" + name + "' cannot be removed.");

	public List<string> GetImports() { lock (documentGate) return Document.GetImports().ToList(); }

	public DesignerSessionState AddImport(string namespaceName) =>
		Edit(() => Document.AddImport(namespaceName), "'" + namespaceName + "' is not a namespace this workflow can import, or it is already imported.");

	public DesignerSessionState RemoveImport(string namespaceName) =>
		Edit(() => Document.RemoveImport(namespaceName), "The workflow does not import '" + namespaceName + "'.");

	public DesignerSessionState ConnectFlow(string sourceId, string targetId) =>
		Edit(() => Document.ConnectFlowSteps(sourceId, targetId), "Steps can be connected within one Flowchart, but not in a circle without a decision.");

	public DesignerSessionState ConnectFlowDecision(string sourceId, string targetId, bool trueBranch) =>
		Edit(() => Document.ConnectFlowDecision(sourceId, targetId, trueBranch), "Select a Flow Decision and a step of the same Flowchart.");

	/// <summary>Adds a transition between two states of the same state machine.</summary>
	public DesignerSessionState ConnectStates(string sourceId, string targetId) =>
		Edit(() => Document.AddChild(sourceId, "Transition") is { } id && Document.SetProperty(id, "$target", targetId) ? id : null, "These states cannot be connected. A final state has no transitions.");

	public DesignerSessionState SetFlowStart(string elementId) =>
		Edit(() => Document.SetFlowStart(elementId), "Select a Flowchart step or Flow Decision to set the start node.");

	/// <param name="branch">"Next", "True" or "False".</param>
	public DesignerSessionState DisconnectFlow(string sourceId, string branch) =>
		Edit(() => Document.DisconnectFlow(sourceId, branch), "This Flowchart connection cannot be removed.");

	/// <summary>Fills in the type argument of a generic toolbox item, for example ForEach&lt;T&gt; with "Int32".
	/// Returns null when the type is unknown or does not fit the activity.</summary>
	public static string? CloseGenericType(string openTypeName, string typeArgument) =>
		Type.GetType(openTypeName) is { } definition && WorkflowDocument.ResolveUserTypeName(typeArgument) is { } argument
			? WorkflowDocument.CloseGenericActivityType(definition, argument)?.AssemblyQualifiedName : null;

	string IdOf(object element) => elements.First(entry => entry.Value.Equals(element)).Key;

	static System.Collections.IList? ActivityList(object owner) =>
		WorkflowDocument.FindActivityCollectionProperty(owner.GetType())?.GetValue(owner) as System.Collections.IList;

	/// <summary>New children go to the end of a list, or into the first empty property. This moves one to
	/// where the user dropped it.</summary>
	string? Place(string? id, string parentId, int index, string? slot)
	{
		if (id == null || (index < 0 && slot == null)) return id;
		CurrentState();
		var (parent, child) = (elements[parentId], elements[id]);
		if (slot != null) {
			var target = ActivitySlots(parent).FirstOrDefault(property => property.Name == slot);
			var landed = ActivitySlots(parent).FirstOrDefault(property => ReferenceEquals(property.GetValue(parent), child));
			if (target == null || landed == null || target.GetValue(parent) != null) return id;
			landed.SetValue(parent, null);
			target.SetValue(parent, child);
		} else {
			if (ActivityList(parent) is not { } list || !list.Contains(child) || index >= list.Count) return id;
			list.Remove(child);
			list.Insert(index, child);
		}
		CurrentState();
		return IdOf(child);
	}

	static IEnumerable<PropertyInfo> ActivitySlots(object owner) =>
		owner.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.CanWrite && property.PropertyType == typeof(Activity));

	DesignerSessionState Edit(Func<bool> change, string rejected) => Edit(() => change() ? "" : null, rejected, reportsElement: false);

	/// <param name="change">Returns the id of the element to select, or null when the change is not possible.</param>
	DesignerSessionState Edit(Func<string?> change, string rejected, bool reportsElement = true)
	{
		lock (documentGate) {
			var before = Document.ToXaml();
			var previous = elements;
			string? elementId;
			try { elementId = change(); }
			catch (Exception exception) {
				Document.Reset(before);
				CurrentState();
				throw new InvalidOperationException(rejected + " " + exception.GetBaseException().Message, exception);
			}
			if (elementId == null) {
				// A change of several steps may have done some of them.
				Document.Reset(before);
				CurrentState();
				throw new InvalidOperationException(rejected);
			}
			version++;
			redoStack.Clear();
			var state = CurrentState(canUndo: true);
			var current = elements.GroupBy(element => element.Value).ToDictionary(group => group.Key, group => group.First().Key);
			var moves = previous.Where(element => current.ContainsKey(element.Value)).ToDictionary(element => element.Key, element => current[element.Value], StringComparer.Ordinal);
			undoStack.Push(new HistoryEntry(before, moves));
			MoveBreakpoints(state, moves);
			if (reportsElement) state.CreatedElementId = elementId;
			return state;
		}
	}

	/// <param name="Moves">The <see cref="DesignerSessionState.MovedIds"/> of the edit that this entry can undo or redo.</param>
	sealed record HistoryEntry(string Xaml, Dictionary<string, string> Moves);

	DesignerSessionState RestoreHistory(Stack<HistoryEntry> source, Stack<HistoryEntry> destination, bool forward, string empty)
	{
		lock (documentGate) {
			if (source.Count == 0) throw new InvalidOperationException(empty);
			var entry = source.Pop();
			destination.Push(entry with { Xaml = Document.ToXaml() });
			Document.Reset(entry.Xaml);
			if (!Document.LastParseSucceeded) throw new InvalidOperationException("The previous state could not be restored: " + Document.Error);
			version++;
			var state = CurrentState();
			MoveBreakpoints(state, forward ? entry.Moves : entry.Moves.ToDictionary(move => move.Value, move => move.Key, StringComparer.Ordinal));
			return state;
		}
	}

	/// <summary>Also records which object each id stands for.</summary>
	DesignerSessionState CurrentState(bool canUndo = false)
	{
		Document.RefreshChildren();
		elements = new Dictionary<string, object>(StringComparer.Ordinal);
		return new DesignerSessionState {
			Version = version, Accepted = Document.LastParseSucceeded, Error = Document.Error,
			CanUndo = canUndo || undoStack.Count > 0, CanRedo = redoStack.Count > 0,
			Tree = Document.Root == null ? null : Node(Document, Document.Root, "")
		};
	}

	void MoveBreakpoints(DesignerSessionState state, Dictionary<string, string> moves)
	{
		state.MovedIds = moves;
		lock (runGate) {
			var moved = breakpoints.Where(moves.ContainsKey).Select(id => moves[id]).Where(CanBreakAt).ToList();
			breakpoints.Clear();
			breakpoints.UnionWith(moved);
		}
	}
}
