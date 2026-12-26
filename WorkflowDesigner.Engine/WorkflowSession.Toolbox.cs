// Adapted from WorkflowDesigner.Host in lextudio/opendevelop-addins (MIT). See THIRD-PARTY-NOTICES.md.
using System.Activities;
using System.Activities.Statements;
using System.Reflection;

namespace RehostedWorkflowDesigner.Engine;

public sealed partial class WorkflowSession
{
	public List<DesignerToolboxItemInfo> GetToolbox() =>
		StandardActivities().Concat(VirtualToolboxItems())
			.Concat(activityLibraries.SelectMany(library => ActivityTypes(library).Select(type => ToolboxItem(type, library.GetName().Name ?? ""))))
			.OrderBy(item => item.Category, StringComparer.Ordinal).ThenBy(item => item.DisplayName, StringComparer.Ordinal)
			.ToList();

	static readonly Dictionary<string, string> StandardCategories = new[] {
		("Control Flow", "DoWhile ForEach If Parallel ParallelForEach Pick PickBranch Sequence Switch SwitchCase SwitchDefault While"),
		("Flowchart", "Flowchart FlowDecision"),
		("State Machine", "StateMachine State Transition"),
		("Primitives", "Assign Delay InvokeMethod WriteLine"),
		("Collections", "AddToCollection ClearCollection ExistsInCollection RemoveFromCollection"),
		("Error Handling", "TryCatch Catch Throw Rethrow")
	}.SelectMany(category => category.Item2.Split(' ').Select(name => (Name: name, Category: category.Item1))).ToDictionary(entry => entry.Name, entry => entry.Category);

	static string StandardCategory(string name) => StandardCategories.GetValueOrDefault(name, "Runtime");

	static IEnumerable<DesignerToolboxItemInfo> StandardActivities() => ActivityTypes(typeof(Sequence).Assembly)
		// Assign without a type has nothing to edit until both of its arguments exist. Assign<T> does the same job.
		.Where(type => type.Namespace == typeof(Sequence).Namespace && type != typeof(Assign))
		.Select(type => ToolboxItem(type, StandardCategory(BareName(type))));

	/// <summary>Toolbox entries that are not CLR activity types of their own: the structural child
	/// shapes a container owns (a State, a Catch, a Switch case) which the designer creates through
	/// its parent rather than by constructing a type.</summary>
	static IEnumerable<DesignerToolboxItemInfo> VirtualToolboxItems() =>
		new[] {
			("State", "State"), ("Transition", "Transition"), ("FlowDecision", "Flow Decision"),
			("Catch", "Catch (Exception)"), ("PickBranch", "Pick Branch"),
			("SwitchCase", "Switch Case"), ("SwitchDefault", "Switch Default")
		}.Select(entry => new DesignerToolboxItemInfo { Name = entry.Item1, DisplayName = entry.Item2, TypeName = entry.Item1, Category = StandardCategory(entry.Item1) });

	static string BareName(Type type) => type.Name.IndexOf('`') is var tick and >= 0 ? type.Name[..tick] : type.Name;

	static IEnumerable<Type> ActivityTypes(Assembly assembly)
	{
		IEnumerable<Type> types;
		try { types = assembly.GetTypes(); } catch (ReflectionTypeLoadException exception) { types = exception.Types.Where(type => type != null)!; }
		// A single-parameter generic activity (ForEach<T>, Switch<T>, ...) belongs in the toolbox as
		// an open definition: the designer asks for the type argument when it is dropped. Wider
		// generic shapes have no such prompt and stay out.
		return types.Where(type => type.IsVisible && !type.IsAbstract && typeof(Activity).IsAssignableFrom(type)
			&& (type.IsGenericTypeDefinition
				? type.GetGenericArguments().Length == 1
				: !type.ContainsGenericParameters && type.GetConstructor(Type.EmptyTypes) != null));
	}

	static DesignerToolboxItemInfo ToolboxItem(Type type, string category)
	{
		// Activity authors should be able to make their toolbox entry useful without
		// implementing an interface of this designer. These standard component-model
		// attributes also work for activities shared with other WF hosts.
		var displayName = type.GetCustomAttribute<System.ComponentModel.DisplayNameAttribute>()?.DisplayName;
		var declaredCategory = type.GetCustomAttribute<System.ComponentModel.CategoryAttribute>()?.Category;
		var description = type.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description;
		var isOpenGeneric = type.IsGenericTypeDefinition;
		var bareName = BareName(type);
		var readableName = string.IsNullOrWhiteSpace(displayName) ? HumanizeTypeName(bareName) : displayName;
		return new DesignerToolboxItemInfo {
			Name = bareName,
			// The trailing <T> is the designer's signal - and the user's - that dropping this item
			// asks for a type argument first.
			DisplayName = isOpenGeneric ? readableName + " <T>" : readableName,
			TypeName = type.AssemblyQualifiedName ?? type.FullName ?? type.Name,
			Category = string.IsNullOrWhiteSpace(declaredCategory) ? category : declaredCategory,
			Description = description ?? ""
		};
	}

	static string HumanizeTypeName(string name) => System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z]{2})", " ");
}
