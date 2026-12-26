// The data the engine hands to the user interface. Adapted from OpenDevelop's designer protocol (MIT),
// reduced to what this app uses. See THIRD-PARTY-NOTICES.md.

namespace RehostedWorkflowDesigner.Engine;

/// <summary>The workflow as it is after an edit.</summary>
public sealed class DesignerSessionState
{
	/// <summary>Goes up by one with every edit, undo and redo.</summary>
	public long Version { get; init; }
	/// <summary>False when the XAML could not be loaded; <see cref="Error"/> says why.</summary>
	public bool Accepted { get; init; }
	public string Error { get; init; } = "";
	public DesignerElementNode? Tree { get; init; }
	public bool CanUndo { get; init; }
	public bool CanRedo { get; init; }
	/// <summary>The element that the edit added or moved.</summary>
	public string? CreatedElementId { get; set; }
	/// <summary>Where the elements from before the edit are now, by their old id. Ids are paths, so
	/// removing an activity changes the ids of those after it. Removed elements are not listed.</summary>
	public IReadOnlyDictionary<string, string> MovedIds { get; set; } = new Dictionary<string, string>();
}

/// <summary>An activity, or a part of one that is no activity itself, such as a State or a Catch.
/// The id is the path from the root ("" is the root, "0.1" the second child of its first child).</summary>
public sealed class DesignerElementNode
{
	public string Id { get; set; } = "";
	public string? Name { get; set; }
	public string Type { get; set; } = "";
	/// <summary>The property of the parent that holds this element, for example "Then". Empty for list items.</summary>
	public string Role { get; set; } = "";
	/// <summary>True for expressions and other parts that the user edits through the properties of the parent.</summary>
	public bool IsInternal { get; set; }
	/// <summary>The properties that can hold an activity but are empty, for example "Then" and "Else".</summary>
	public List<string> EmptySlots { get; set; } = new();
	public List<DesignerPropertyInfo> Properties { get; set; } = new();
	public List<DesignerElementNode> Children { get; set; } = new();
}

public sealed class DesignerPropertyInfo
{
	public string Name { get; set; } = "";
	public string DisplayName { get; set; } = "";
	public string Description { get; set; } = "";
	public string Category { get; set; } = "";
	public string TypeName { get; set; } = "";
	/// <summary>A literal, "@variable", "=C# expression" or "=vb:Visual Basic expression".
	/// The target of an Out argument is written the same way, for example "=result".</summary>
	public string Value { get; set; } = "";
	/// <summary>String, Enum, Boolean, Uri or Number.</summary>
	public string Kind { get; set; } = "String";
	public List<string> AllowedValues { get; set; } = new();
	public bool IsReadOnly { get; set; }
}

public sealed class DesignerToolboxItemInfo
{
	public string Name { get; set; } = "";
	public string DisplayName { get; set; } = "";
	public string Category { get; set; } = "";
	public string Description { get; set; } = "";
	public string TypeName { get; set; } = "";
}

public sealed class WorkflowArgumentInfo
{
	public string Name { get; set; } = "";
	public string TypeName { get; set; } = "Object";
	public string Direction { get; set; } = "In";
	public string DefaultValue { get; set; } = "";
}

public sealed class WorkflowVariableInfo
{
	public string Name { get; set; } = "";
	public string TypeName { get; set; } = "Object";
	public string Scope { get; set; } = "Root activity";
	public string ScopeId { get; set; } = "";
	public string DefaultValue { get; set; } = "";
}

public sealed class WorkflowRunResult
{
	public bool Succeeded { get; set; }
	public bool WasCancelled { get; set; }
	public string Message { get; set; } = "";
	public Dictionary<string, string> Outputs { get; set; } = new();
	public List<string> Trace { get; set; } = new();
}

public sealed class WorkflowDebugState
{
	public bool IsRunning { get; set; }
	public bool IsPaused { get; set; }
	public bool IsIdle { get; set; }
	public string CurrentElementId { get; set; } = "";
	public List<string> BreakpointElementIds { get; set; } = new();
	public Dictionary<string, string> Inputs { get; set; } = new();
	public List<WorkflowBookmarkInfo> Bookmarks { get; set; } = new();
	public List<string> Trace { get; set; } = new();
	public List<WorkflowDebugFrame> CallStack { get; set; } = new();
}

public sealed class WorkflowDebugFrame
{
	public string ElementId { get; set; } = "";
	public string DisplayName { get; set; } = "";
	public string TypeName { get; set; } = "";
}

public sealed class WorkflowBookmarkInfo
{
	public string Name { get; set; } = "";
	public string OwnerDisplayName { get; set; } = "";
}

public sealed class WorkflowExpressionValidation
{
	public bool IsValid { get; set; }
	public List<string> Diagnostics { get; set; } = new();
	public List<WorkflowExpressionDiagnostic> Details { get; set; } = new();
}

public sealed class WorkflowExpressionDiagnostic
{
	public string Code { get; set; } = "";
	public string Message { get; set; } = "";
	public int Line { get; set; }
	public int Column { get; set; }
	public int Length { get; set; }
}

public sealed class WorkflowValidationResult
{
	public bool IsValid { get; set; }
	public List<WorkflowValidationDiagnostic> Diagnostics { get; set; } = new();
}

public sealed class WorkflowValidationDiagnostic
{
	public string Message { get; set; } = "";
	public string ElementId { get; set; } = "";
	public string PropertyName { get; set; } = "";
	public bool IsWarning { get; set; }
}
