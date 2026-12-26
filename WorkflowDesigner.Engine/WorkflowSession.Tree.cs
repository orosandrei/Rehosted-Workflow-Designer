// Adapted from WorkflowDesigner.Host in lextudio/opendevelop-addins (MIT). See THIRD-PARTY-NOTICES.md.
using System.Activities;
using System.Activities.Statements;
using System.Reflection;

namespace RehostedWorkflowDesigner.Engine;

public sealed partial class WorkflowSession
{
	DesignerElementNode Node(WorkflowDocument document, Activity activity, string path, string role)
	{
		var node = Node(document, activity, path);
		node.Role = role;
		return node;
	}

	static List<string> EmptySlots(object owner) => ActivitySlots(owner).Where(property => property.GetValue(owner) == null).Select(property => property.Name).ToList();

	static bool IsInActivityList(Activity parent, Activity child) => parent.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
		.Any(property => typeof(IEnumerable<Activity>).IsAssignableFrom(property.PropertyType) && (property.GetValue(parent) as IEnumerable<Activity>)?.Contains(child) == true)
		|| (parent as Flowchart)?.Nodes.OfType<FlowStep>().Any(step => ReferenceEquals(step.Action, child)) == true;

	/// <summary>The property of the parent that holds the child, if it is not in a list.</summary>
	static PropertyInfo? FindHolder(Activity parent, Activity child) => parent.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
		.FirstOrDefault(property => property.GetIndexParameters().Length == 0 && typeof(Activity).IsAssignableFrom(property.PropertyType) && ReferenceEquals(property.GetValue(parent), child));

	/// <summary>Whether the child is an expression in a property of the parent, and not an activity that the user placed.</summary>
	static bool IsPartOfParent(Activity parent, Activity child, PropertyInfo? holder) =>
		child is ActivityWithResult && !IsInActivityList(parent, child) && holder?.PropertyType != typeof(Activity);

	DesignerElementNode Node(WorkflowDocument document, Activity activity, string path)
	{
		elements[path] = activity;
		var children = InspectChildren(activity);
		// CoreWF wraps the branches in activities of its own. The branches themselves are added below.
		if (activity is Pick) children = Array.Empty<Activity>();
		if (GenericActivityShapes.ForEachShape.For(activity) is { } loopForChildren)
			children = children.Where(child => !ReferenceEquals(loopForChildren.Handler, child) && !ReferenceEquals(loopForChildren.ValuesExpression, child)).ToArray();
		if (GenericActivityShapes.SwitchShape.For(activity) is { } switchForChildren)
			children = children.Where(child => !switchForChildren.Branches.Any(branch => ReferenceEquals(branch, child)) && !ReferenceEquals(switchForChildren.Default, child)).ToArray();
		if (activity is TryCatch tryCatchForChildren)
			children = children.Where(child => !tryCatchForChildren.Catches.Any(@catch => ReferenceEquals((@catch.GetType().GetProperty("Action")?.GetValue(@catch) as ActivityDelegate)?.Handler, child))).ToArray();
		if (activity is StateMachine) children = Array.Empty<Activity>();
		var properties = document.GetProperties(activity)
			.Where(p => IsBrowsableProperty(activity, p.Name))
			.Select(p => ToPropertyInfo(activity, p.Name, p.Value, p.TypeName, p.IsReadOnly))
			.Prepend(new DesignerPropertyInfo { Name = "$displayName", DisplayName = "DisplayName", Value = activity.DisplayName, Category = "Identity" })
			.ToList();
		var childNodes = children.Select((child, index) => Node(document, child, path.Length == 0 ? index.ToString() : path + "." + index)).ToList();
		if (activity is StateMachine stateMachine) {
			for (var index = 0; index < stateMachine.States.Count; index++) {
				var state = stateMachine.States[index];
				var id = (path.Length == 0 ? "" : path + ".") + "$state-" + index;
				elements[id] = state;
				childNodes.Add(new DesignerElementNode {
					Id = id, EmptySlots = state.IsFinal ? EmptySlots(state).Where(slot => slot == nameof(State.Entry)).ToList() : EmptySlots(state), Name = state.DisplayName, Type = "State",
					Properties = new List<DesignerPropertyInfo> {
						new() { Name = "$displayName", DisplayName = "DisplayName", Value = state.DisplayName, TypeName = "String", IsReadOnly = false, Category = "State" },
						new() { Name = "IsFinal", DisplayName = "Is final", Value = state.IsFinal.ToString(), TypeName = "Boolean", IsReadOnly = false, Category = "State" },
						new() { Name = "$initial", DisplayName = "Initial", Value = ReferenceEquals(stateMachine.InitialState, state).ToString(), TypeName = "Boolean", IsReadOnly = false, Category = "State" },
						new() { Name = "$entry", DisplayName = "Entry", Value = state.Entry?.DisplayName ?? "(empty)", TypeName = "Activity", IsReadOnly = true, Category = "State" },
						new() { Name = "$exit", DisplayName = "Exit", Value = state.Exit?.DisplayName ?? "(empty)", TypeName = "Activity", IsReadOnly = true, Category = "State" }
					},
					Children = new[] { state.Entry == null ? null : Node(document, state.Entry, id + ".0", nameof(State.Entry)), state.Exit == null ? null : Node(document, state.Exit, id + ".1", nameof(State.Exit)) }.Where(node => node != null).Cast<DesignerElementNode>().ToList()
				});
				var stateNode = childNodes[^1];
				for (var transitionIndex = 0; transitionIndex < state.Transitions.Count; transitionIndex++) {
					var transition = state.Transitions[transitionIndex];
					var transitionId = id + ".$transition-" + transitionIndex;
					elements[transitionId] = transition;
					var targetIndex = transition.To == null ? -1 : stateMachine.States.IndexOf(transition.To);
					stateNode.Children.Add(new DesignerElementNode {
						Id = transitionId, EmptySlots = EmptySlots(transition).OrderByDescending(slot => slot == nameof(Transition.Trigger)).ToList(), Name = transition.DisplayName, Type = "Transition",
						Properties = new List<DesignerPropertyInfo> {
							new() { Name = "$displayName", DisplayName = "DisplayName", Value = transition.DisplayName, TypeName = "String", IsReadOnly = false, Category = "Transition" },
							new() { Name = "$target", DisplayName = "Target state", Value = targetIndex < 0 ? "" : (path.Length == 0 ? "" : path + ".") + "$state-" + targetIndex, TypeName = "State", IsReadOnly = false, Category = "Transition" },
							new() { Name = nameof(Transition.Condition), DisplayName = "Condition", Value = document.GetBooleanExpressionValue(transition.Condition).Value, TypeName = "Boolean", IsReadOnly = !document.GetBooleanExpressionValue(transition.Condition).IsEditable, Category = "Transition" }
						},
						Children = new[] { transition.Trigger == null ? null : Node(document, transition.Trigger, transitionId + ".0", nameof(Transition.Trigger)), transition.Action == null ? null : Node(document, transition.Action, transitionId + ".1", nameof(Transition.Action)) }.Where(node => node != null).Cast<DesignerElementNode>().ToList()
					});
				}
			}
		}
		if (activity is Flowchart flowchart) {
			string? FlowNodeId(FlowNode? flowNode)
			{
				if (flowNode is FlowStep step) {
					var index = Array.FindIndex(children, child => ReferenceEquals(child, step.Action));
					return index < 0 ? null : (path.Length == 0 ? index.ToString() : path + "." + index);
				}
				if (flowNode is FlowDecision decision) {
					var index = flowchart.Nodes.IndexOf(decision);
					return index < 0 ? null : (path.Length == 0 ? "" : path + ".") + "$decision-" + index;
				}
				return null;
			}
			foreach (var step in flowchart.Nodes.OfType<FlowStep>()) {
				var id = FlowNodeId(step);
				if (id == null || childNodes.FirstOrDefault(node => node.Id == id) is not { } childNode) continue;
				childNode.Properties.Add(new DesignerPropertyInfo { Name = "$flowNext", DisplayName = "Next", Value = FlowNodeId(step.Next) ?? "", IsReadOnly = true, Category = "Flowchart" });
			}
			// Which node the flowchart actually starts at. The designer already had a "Set Start"
			// command (SetFlowStartAsync), but nothing published the CURRENT start back, so the
			// canvas had no way to draw WF's green Start node or its arrow into the entry step.
			properties.Add(new DesignerPropertyInfo {
				Name = "$flowStartNode", DisplayName = "Start node",
				Value = FlowNodeId(flowchart.StartNode) ?? "", IsReadOnly = true, Category = "Flowchart"
			});
			for (var index = 0; index < flowchart.Nodes.Count; index++) {
				if (flowchart.Nodes[index] is not FlowDecision decision) continue;
				elements[(path.Length == 0 ? "" : path + ".") + "$decision-" + index] = decision;
				childNodes.Add(new DesignerElementNode {
					Id = (path.Length == 0 ? "" : path + ".") + "$decision-" + index,
					Name = decision.DisplayName, Type = "FlowDecision",
					Properties = document.GetProperties(decision).Select(property => new DesignerPropertyInfo { Name = property.Name, DisplayName = property.Name, Value = property.Value, TypeName = property.TypeName, IsReadOnly = property.IsReadOnly, Category = "Workflow" })
						.Prepend(new DesignerPropertyInfo { Name = "$displayName", DisplayName = "DisplayName", Value = decision.DisplayName, TypeName = "String", Category = "Identity" })
						.Append(new DesignerPropertyInfo { Name = "$flowTrue", DisplayName = "True", Value = FlowNodeId(decision.True) ?? "", IsReadOnly = true, Category = "Flowchart" })
						.Append(new DesignerPropertyInfo { Name = "$flowFalse", DisplayName = "False", Value = FlowNodeId(decision.False) ?? "", IsReadOnly = true, Category = "Flowchart" }).ToList()
				});
			}
		}
		if (activity is TryCatch tryCatch) {
			for (var index = 0; index < tryCatch.Catches.Count; index++) {
				var @catch = tryCatch.Catches[index];
				elements[(path.Length == 0 ? "" : path + ".") + "$catch-" + index] = @catch;
				var action = @catch.GetType().GetProperty("Action")?.GetValue(@catch) as ActivityDelegate;
				var exceptionName = (action?.GetType().GetProperty("Argument")?.GetValue(action) as DelegateArgument)?.Name ?? "exception";
				childNodes.Add(new DesignerElementNode {
					Id = (path.Length == 0 ? "" : path + ".") + "$catch-" + index, Name = "Catch (" + @catch.ExceptionType.Name + ")", Type = "Catch",
					Properties = new List<DesignerPropertyInfo> {
						new() { Name = "$exceptionType", DisplayName = "Exception type", Value = (@catch.ExceptionType.Assembly == typeof(Exception).Assembly ? @catch.ExceptionType.FullName : @catch.ExceptionType.AssemblyQualifiedName) ?? @catch.ExceptionType.Name, TypeName = "Type", IsReadOnly = false, Category = "Catch" },
						new() { Name = "$exceptionName", DisplayName = "Exception name", Value = exceptionName, TypeName = "String", IsReadOnly = false, Category = "Catch" }
					},
					Children = action?.Handler == null ? new List<DesignerElementNode>() : new List<DesignerElementNode> { Node(document, action.Handler, (path.Length == 0 ? "" : path + ".") + "$catch-" + index + ".0") }
				});
			}
		}
		if (activity is Pick pick) {
			for (var index = 0; index < pick.Branches.Count; index++) {
				var branch = pick.Branches[index];
				var id = (path.Length == 0 ? "" : path + ".") + "$pick-" + index;
				elements[id] = branch;
				childNodes.Add(new DesignerElementNode {
					Id = id, EmptySlots = EmptySlots(branch), Name = "Pick Branch " + (index + 1), Type = "PickBranch",
					Properties = new List<DesignerPropertyInfo> {
						new() { Name = "$pickTrigger", DisplayName = "Trigger", Value = branch.Trigger?.DisplayName ?? "(empty)", TypeName = "Activity", IsReadOnly = true, Category = "Pick" },
						new() { Name = "$pickAction", DisplayName = "Action", Value = branch.Action?.DisplayName ?? "(empty)", TypeName = "Activity", IsReadOnly = true, Category = "Pick" }
					},
					Children = new[] { branch.Trigger == null ? null : Node(document, branch.Trigger, id + ".0", nameof(PickBranch.Trigger)), branch.Action == null ? null : Node(document, branch.Action, id + ".1", nameof(PickBranch.Action)) }.Where(node => node != null).Cast<DesignerElementNode>().ToList()
				});
			}
		}
		if (GenericActivityShapes.ForEachShape.For(activity) is { } loop) {
			var marker = loop.IsParallel ? "$parallelforeach-body" : "$foreach-body";
			var id = (path.Length == 0 ? "" : path + ".") + marker;
			elements[id] = (activity, marker);
			var category = loop.IsParallel ? "Parallel For Each" : "For Each";
			childNodes.Add(new DesignerElementNode {
				Id = id, Name = "Body", Type = loop.IsParallel ? "ParallelForEachBody" : "ForEachBody",
				Properties = new List<DesignerPropertyInfo> {
					new() { Name = "$itemName", DisplayName = "Item name", Value = loop.Argument?.Name ?? "item", TypeName = "String", IsReadOnly = false, Category = category },
					new() { Name = "$itemType", DisplayName = "Item type", Value = loop.ItemType.Name, TypeName = "Type", IsReadOnly = true, Category = category }
				},
				Children = loop.Handler == null ? new List<DesignerElementNode>() : new List<DesignerElementNode> { Node(document, loop.Handler, id + ".0") }
			});
		}
		if (GenericActivityShapes.SwitchShape.For(activity) is { } @switch) {
			// Cases are addressed by their ordinal position (a key of an arbitrary T cannot be put
			// into a dotted element id), so the enumeration order here defines those ids and must
			// match the runtime-id walk.
			var caseKeys = @switch.Keys;
			for (var index = 0; index < caseKeys.Count; index++) {
				var key = caseKeys[index];
				var keyText = GenericActivityShapes.FormatValue(key);
				var id = (path.Length == 0 ? "" : path + ".") + "$case-" + index;
				elements[id] = (activity, keyText);
				var branch = @switch.ActivityAt(index);
				childNodes.Add(new DesignerElementNode {
					Id = id, Name = "Case " + keyText, Type = "SwitchCase",
					Properties = new List<DesignerPropertyInfo> { new() { Name = "$caseValue", DisplayName = "Case value", Value = keyText, TypeName = @switch.KeyType.Name, IsReadOnly = false, Category = "Switch" } },
					Children = branch == null ? new List<DesignerElementNode>() : new List<DesignerElementNode> { Node(document, branch, id + ".0") }
				});
			}
			if (@switch.Default != null) {
				var id = (path.Length == 0 ? "" : path + ".") + "$default";
				elements[id] = (activity, "$default");
				childNodes.Add(new DesignerElementNode { Id = id, Name = "Default", Type = "SwitchDefault", Properties = new List<DesignerPropertyInfo>(), Children = new List<DesignerElementNode> { Node(document, @switch.Default, id + ".0") } });
			}
		}
		foreach (var (child, node) in children.Zip(childNodes)) {
			var holder = FindHolder(activity, child);
			node.Role = holder?.Name ?? "";
			node.IsInternal = IsPartOfParent(activity, child, holder);
		}
		return new DesignerElementNode {
			Id = path, EmptySlots = EmptySlots(activity), Name = activity.DisplayName, Type = activity.GetType().Name,
			Properties = properties,
			Children = childNodes
		};
	}

	static DesignerPropertyInfo ToPropertyInfo(Activity activity, string name, string value, string typeName, bool isReadOnly)
	{
		// Several CoreWF generic activities hide a base Result property. GetProperty(name)
		// throws AmbiguousMatchException for them, so select the same public instance surface
		// the document projection uses instead of asking reflection for a unique match.
		var property = FindDesignProperty(activity, name);
		// The pad edits the *value* of a property, so a property held as InArgument<T> or
		// Activity<T> must be described by its T: otherwise an enum argument looks like a plain
		// string and loses its list of values, which is most of CoreWF's enum surface.
		var type = EffectiveValueType(property?.PropertyType);
		var isEnum = type?.IsEnum == true;
		return new DesignerPropertyInfo {
			Name = name,
			DisplayName = property?.GetCustomAttribute<System.ComponentModel.DisplayNameAttribute>()?.DisplayName ?? name,
			Description = property?.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description ?? "",
			Value = value, TypeName = typeName,
			IsReadOnly = isReadOnly || property?.GetCustomAttribute<System.ComponentModel.ReadOnlyAttribute>()?.IsReadOnly == true,
			Category = property?.GetCustomAttribute<System.ComponentModel.CategoryAttribute>()?.Category ?? "Workflow",
			Kind = PropertyKind(type),
			AllowedValues = isEnum ? Enum.GetNames(type!).ToList() : new List<string>()
		};
	}

	/// <summary>Unwraps the argument/expression wrappers CoreWF holds designable values in, so the
	/// property pad sees the type the user actually edits.</summary>
	static Type? EffectiveValueType(Type? propertyType)
	{
		for (var type = propertyType; type != null; type = type.BaseType) {
			if (!type.IsGenericType) continue;
			var definition = type.GetGenericTypeDefinition();
			if (definition == typeof(InArgument<>) || definition == typeof(OutArgument<>) || definition == typeof(InOutArgument<>) || definition == typeof(Activity<>))
				return Nullable.GetUnderlyingType(type.GetGenericArguments()[0]) ?? type.GetGenericArguments()[0];
		}
		return propertyType == null ? null : Nullable.GetUnderlyingType(propertyType) ?? propertyType;
	}

	static string PropertyKind(Type? type) =>
		type == null ? "String"
		: type.IsEnum ? "Enum"
		: type == typeof(bool) ? "Boolean"
		: type == typeof(Uri) ? "Uri"
		: IsNumericType(type) ? "Number"
		: "String";

	static bool IsNumericType(Type type) =>
		type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort)
		|| type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong)
		|| type == typeof(float) || type == typeof(double) || type == typeof(decimal);

	static bool IsBrowsableProperty(Activity activity, string name) => FindDesignProperty(activity, name)?.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>()?.Browsable != false;

	static PropertyInfo? FindDesignProperty(Activity activity, string name) => activity.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
		.FirstOrDefault(property => string.Equals(property.Name, name, StringComparison.Ordinal));

	static Activity[] InspectChildren(Activity activity) => WorkflowDocument.GetChildren(activity);
}
