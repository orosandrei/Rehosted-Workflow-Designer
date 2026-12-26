// Adapted from WorkflowDesigner.Host in lextudio/opendevelop-addins (MIT). See THIRD-PARTY-NOTICES.md.
using System.Activities;
using System.Activities.Expressions;
using System.Activities.Validation;
using System.Activities.XamlIntegration;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.VisualBasic;

namespace RehostedWorkflowDesigner.Engine;

public sealed partial class WorkflowSession
{
	string[]? completionTypeNames;

	/// <param name="expression">In the syntax of <see cref="DesignerPropertyInfo.Value"/>.</param>
	/// <param name="elementId">The activity that the expression belongs to. It decides which variables are visible.</param>
	public WorkflowExpressionValidation ValidateExpression(string expression, string? elementId = null, string? propertyName = null)
	{
		lock (documentGate) return CheckExpression(Document, expression, elementId, propertyName);
	}

	WorkflowExpressionValidation CheckExpression(WorkflowDocument document, string expression, string? elementId, string? propertyName)
	{
		var isVisualBasic = expression.StartsWith("=vb:", StringComparison.OrdinalIgnoreCase);
		var text = expression.StartsWith("=", StringComparison.Ordinal) ? expression[(isVisualBasic ? 4 : 1)..] : expression;
		if (string.IsNullOrWhiteSpace(text)) return new WorkflowExpressionValidation { Diagnostics = { "Expression cannot be empty." } };
		var variables = document.GetExpressionSymbolsVisibleAt(elementId).Where(variable => System.Text.RegularExpressions.Regex.IsMatch(variable.Name, "^[A-Za-z_][A-Za-z0-9_]*$")).GroupBy(variable => variable.Name, StringComparer.Ordinal).Select(group => group.First()).ToArray();
		// The document's imports are what CoreWF compiles the expression against at run time, so
		// validating without them rejected every expression that is not fully qualified.
		var imports = ResolvableImports(document);
		var usings = isVisualBasic
			? string.Concat(imports.Select(name => "Imports " + name + "\n"))
			: string.Concat(imports.Select(name => "using " + name + "; "));
		// CoreWF compiles an expression into an expression tree of the property's type, with strict
		// conversions in Visual Basic. Checking it in the same shape reports what CoreWF would refuse,
		// for example a null-conditional operator or a string where a number is needed.
		System.Activities.CompilerHelper names = isVisualBasic ? new System.Activities.VBCompilerHelper() : new System.Activities.CSharpCompilerHelper();
		var resultType = names.GetTypeName(document.GetExpressionType(elementId, propertyName) ?? typeof(object));
		string TypeName((string Name, string TypeName, string Scope, string ScopeId, string DefaultValue) variable) =>
			document.GetVariableRuntimeTypeVisibleAt(variable.Name, elementId) is { } type ? names.GetTypeName(type) : ExpressionVariableTypeName(variable.TypeName);
		// Visual Basic requires Option statements to precede any Imports, so the two languages
		// place the import block differently.
		var prefix = isVisualBasic
			? "Option Strict On\n" + usings + "Module WorkflowExpression\nFunction Value() As System.Linq.Expressions.Expression(Of System.Func(Of " + resultType + "))\n" + string.Join("\n", variables.Select(variable => "Dim " + variable.Name + " As " + TypeName(variable) + " = Nothing")) + "\nReturn Function() ("
			: usings + "class WorkflowExpression { System.Linq.Expressions.Expression<System.Func<" + resultType + ">> Value() { " + string.Join(" ", variables.Select(variable => TypeName(variable) + " " + variable.Name + " = default;")) + " return () => (";
		var suffix = isVisualBasic ? ")\nEnd Function\nEnd Module" : "); } }";
		var source = prefix + text + suffix;
		Compilation compilation = isVisualBasic ? VisualBasicCompilation.Create("WorkflowExpression", new[] { VisualBasicSyntaxTree.ParseText(source) }, MetadataReferences(), new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary)) : CSharpCompilation.Create("WorkflowExpression", new[] { CSharpSyntaxTree.ParseText(source) }, MetadataReferences(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
		var errors = compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
		var details = errors.Select(diagnostic => ToExpressionDiagnostic(diagnostic, prefix.Length, text)).Where(detail => detail != null).Cast<WorkflowExpressionDiagnostic>().ToList();
		var diagnostics = errors.Select(diagnostic => diagnostic.GetMessage()).Distinct(StringComparer.Ordinal).ToList();
		return new WorkflowExpressionValidation { IsValid = errors.Length == 0, Diagnostics = diagnostics, Details = details };
	}

	public WorkflowValidationResult ValidateWorkflow()
	{
		// On a copy, so that a slow first compilation does not hold up editing.
		var document = new WorkflowDocument();
		document.Reset(ToXaml());
		return CheckWorkflow(document);
	}

	WorkflowValidationResult CheckWorkflow(WorkflowDocument document)
	{
		var rootActivity = document.Root;
		if (rootActivity == null) return new WorkflowValidationResult { Diagnostics = { new WorkflowValidationDiagnostic { Message = "No workflow implementation is loaded." } } };
		try {
			// Validate the visual root directly. The DynamicActivity wrapper used by Run is
			// necessary for workflow arguments, but CoreWF reports inner violations against
			// that synthetic wrapper instead of the design node that the user can select.
			// Text expressions are left to the second pass, which knows the workflow's arguments.
			var paths = BuildRuntimeIds(rootActivity);
			var results = ActivityValidationServices.Validate(rootActivity);
			var diagnostics = results.Errors.Concat(results.Warnings).Where(error => error.Source is not ITextExpression)
				.Select(error => new WorkflowValidationDiagnostic {
					Message = error.Message,
					ElementId = ValidationElementPath(error, paths),
					PropertyName = error.PropertyName ?? "",
					IsWarning = error.IsWarning
				}).ToList();
			diagnostics.AddRange(ValidateExpressions(document));
			return new WorkflowValidationResult { IsValid = diagnostics.All(diagnostic => diagnostic.IsWarning), Diagnostics = diagnostics };
		} catch (Exception exception) {
			return new WorkflowValidationResult { Diagnostics = { new WorkflowValidationDiagnostic { Message = exception.GetBaseException().Message } } };
		}
	}

	/// <summary>Has CoreWF check every text expression of the workflow, with its arguments and imports in
	/// scope, against the app's references. CoreWF's defaults skip this check.</summary>
	List<WorkflowValidationDiagnostic> ValidateExpressions(WorkflowDocument document)
	{
		var workflow = document.CreateRuntimeActivity();
		if (workflow == null || !TextExpressions(document.Root!).Any()) return new List<WorkflowValidationDiagnostic>();
		MetadataReferences();
		var results = ActivityValidationServices.Validate(workflow, new ValidationSettings { ForceExpressionCache = false });
		var paths = BuildRuntimeIds(workflow);
		var errors = results.Errors.Where(error => error.Source is ITextExpression).Select(error => (error.Source, error.Message, error.IsWarning)).ToList();
		// CoreWF reports a second expression language against the synthetic wrapper; name the activity.
		var expressions = TextExpressions(document.Root!).ToArray();
		var language = ((ITextExpression)expressions[0]).Language;
		errors.AddRange(expressions.Where(expression => ((ITextExpression)expression).Language != language)
			.Select(expression => (expression, "A workflow can use one expression language only: this expression is " + ((ITextExpression)expression).Language + ", others are " + language + ".", false)));
		// CoreWF's validation always assumes that System.Linq is imported, but its compiler does not.
		if (errors.Count == 0 && !document.GetImports().Contains("System.Linq"))
			foreach (var expression in expressions.Where(expression => linqNames.Value.Any(((ITextExpression)expression).ExpressionText.Contains))) {
				var (elementId, property) = Locate(expression);
				var result = CheckExpression(document, (language == "VB" ? "=vb:" : "=") + ((ITextExpression)expression).ExpressionText, elementId, property);
				if (!result.IsValid) errors.Add((expression, result.Diagnostics[0] + " The workflow does not import System.Linq.", false));
			}
		return errors.Select(error => {
			var (elementId, property) = Locate(error.Source);
			return new WorkflowValidationDiagnostic { Message = error.Message, ElementId = elementId, PropertyName = property ?? "", IsWarning = error.IsWarning };
		}).ToList();

		// The activity that the user edits, not the expression inside its property.
		(string ElementId, string? Property) Locate(Activity source)
		{
			var path = paths.GetValueOrDefault(source.Id ?? "", "");
			var ownerPath = path.Contains('.') ? path[..path.LastIndexOf('.')] : "";
			var property = path.Length == 0 ? null : document.FindExpressionProperty(ownerPath, source);
			return (property == null ? path : ownerPath, property);
		}
	}

	static readonly Lazy<string[]> linqNames = new(() => typeof(Enumerable).GetMethods(BindingFlags.Public | BindingFlags.Static).Select(method => "." + method.Name)
		.Append(nameof(Enumerable)).Distinct().ToArray());

	static IEnumerable<Activity> TextExpressions(Activity activity) =>
		(activity is ITextExpression ? new[] { activity } : Array.Empty<Activity>()).Concat(InspectChildren(activity).SelectMany(TextExpressions));

	static string ValidationElementPath(ValidationError error, IReadOnlyDictionary<string, string> paths)
	{
		foreach (var activity in new[] { error.Source, error.SourceDetail as Activity })
			if (activity != null && !string.IsNullOrEmpty(activity.Id) && paths.TryGetValue(activity.Id, out var path)) return path;
		return "";
	}

	static WorkflowExpressionDiagnostic? ToExpressionDiagnostic(Diagnostic diagnostic, int expressionStart, string expression)
	{
		if (!diagnostic.Location.IsInSource) return null;
		var relativeStart = diagnostic.Location.SourceSpan.Start - expressionStart;
		if (relativeStart < 0 || relativeStart > expression.Length) return null;
		var before = expression[..relativeStart];
		var lastNewLine = before.LastIndexOf('\n');
		return new WorkflowExpressionDiagnostic {
			Code = diagnostic.Id,
			Message = diagnostic.GetMessage(),
			Line = before.Count(character => character == '\n') + 1,
			Column = relativeStart - lastNewLine,
			Length = Math.Min(diagnostic.Location.SourceSpan.Length, expression.Length - relativeStart)
		};
	}

	string ExpressionVariableTypeName(string? typeName)
	{
		var type = ResolveVariableCompletionType(typeName);
		if (type != null) return type.FullName ?? "object";
		if (!System.Text.RegularExpressions.Regex.IsMatch(typeName ?? "", "^[A-Za-z_][A-Za-z0-9_.]*$")) return "object";
		if (typeName!.Contains('.', StringComparison.Ordinal)) return typeName;
		var compilation = CSharpCompilation.Create("WorkflowExpressionVariableTypes", references: MetadataReferences());
		return DescendantTypes(compilation.GlobalNamespace).FirstOrDefault(candidate => string.Equals(candidate.Name, typeName, StringComparison.Ordinal))?
			.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", "", StringComparison.Ordinal) ?? "object";
	}


	public List<string> CompleteExpression(string expression, string prefix, string? elementId = null)
	{
		lock (documentGate) return Complete(expression, prefix, elementId);
	}

	// Editors narrow the list down while the user types, so what is cut off here could never be chosen.
	const int MaximumCompletions = 5000;

	List<string> Complete(string expression, string prefix, string? elementId)
	{
		var roslyn = CompleteWithRoslyn(expression, prefix, elementId);
		var visualBasic = expression.StartsWith("=vb:", StringComparison.OrdinalIgnoreCase);
		var terms = visualBasic ? new[] { "True", "False", "Nothing", "If", "AndAlso", "OrElse", "Not", "String", "Math" } : new[] { "true", "false", "null", "this", "new", "nameof", "string", "Math" };
		var owner = System.Text.RegularExpressions.Regex.Match(expression[..Math.Max(0, expression.Length - prefix.Length)], @"([A-Za-z_][A-Za-z0-9_.]*)\.$").Groups[1].Value;
		if (ResolveCompletionType(owner, visualBasic) is { } staticType) return staticType.GetMembers(BindingFlags.Public | BindingFlags.Static).Where(member => member.MemberType is MemberTypes.Method or MemberTypes.Property or MemberTypes.Field).Select(member => member.Name).Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Concat(roslyn).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaximumCompletions).ToList();
		var variables = Document.GetExpressionSymbolsVisibleAt(elementId).ToArray();
		var typeName = variables.FirstOrDefault(variable => string.Equals(variable.Name, owner, StringComparison.OrdinalIgnoreCase)).TypeName;
		var instanceType = Document.GetVariableRuntimeTypeVisibleAt(owner, elementId) ?? ResolveVariableCompletionType(typeName);
		if (instanceType != null) return CompleteRuntimeInstanceMembers(instanceType, prefix).Concat(roslyn).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaximumCompletions).ToList();
		var members = CompletionInstanceMembers(typeName, prefix); if (members.Count != 0) return members.Concat(roslyn).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaximumCompletions).ToList();
		members = CompletionStaticMembers(owner, prefix); if (members.Count != 0) return members.Concat(roslyn).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaximumCompletions).ToList();
		// Behind a dot there are only members, and Roslyn knows them best.
		if (roslyn.Count != 0 && expression[..Math.Max(0, expression.Length - prefix.Length)].EndsWith('.')) return roslyn;
		return terms.Concat(variables.Select(variable => variable.Name)).Concat(roslyn).Concat(CompletionTypeNames()).Where(item => item.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaximumCompletions).ToList();
	}

	List<string> CompleteWithRoslyn(string expression, string prefix, string? elementId)
	{
		try {
			var visualBasic = expression.StartsWith("=vb:", StringComparison.OrdinalIgnoreCase);
			var text = expression.StartsWith("=", StringComparison.Ordinal) ? expression[(visualBasic ? 4 : 1)..] : expression;
			var variables = Document.GetExpressionSymbolsVisibleAt(elementId)
				.Where(variable => System.Text.RegularExpressions.Regex.IsMatch(variable.Name, "^[A-Za-z_][A-Za-z0-9_]*$"))
				.GroupBy(variable => variable.Name, StringComparer.Ordinal).Select(group => group.First()).ToArray();
			// Completion must see the same imports validation does, or a member access on an
			// unqualified imported type offers nothing.
			var imports = ResolvableImports(Document);
			var usings = visualBasic
				? string.Concat(imports.Select(name => "Imports " + name + "\n"))
				: string.Concat(imports.Select(name => "using " + name + "; "));
			var before = visualBasic
				? "Option Strict Off\n" + usings + "Module WorkflowExpression\nFunction Value() As Object\n" + string.Join("\n", variables.Select(variable => "Dim " + variable.Name + " As " + ExpressionVariableTypeName(variable.TypeName) + " = Nothing")) + "\nReturn ("
				: usings + "class WorkflowExpression { object Value() { " + string.Join(" ", variables.Select(variable => ExpressionVariableTypeName(variable.TypeName) + " " + variable.Name + " = default;")) + " return (";
			var after = visualBasic ? ")\nEnd Function\nEnd Module" : "); } }";
			using var workspace = new AdhocWorkspace(MefHostServices.DefaultHost);
			var projectId = ProjectId.CreateNewId();
			var documentId = DocumentId.CreateNewId(projectId);
			var solution = workspace.CurrentSolution.AddProject(ProjectInfo.Create(projectId, VersionStamp.Create(), "WorkflowExpression", "WorkflowExpression", visualBasic ? LanguageNames.VisualBasic : LanguageNames.CSharp,
				metadataReferences: MetadataReferences().ToArray()))
				.AddDocument(documentId, "WorkflowExpression." + (visualBasic ? "vb" : "cs"), before + text + after);
			if (!workspace.TryApplyChanges(solution)) return new List<string>();
			var document = workspace.CurrentSolution.GetDocument(documentId);
			if (document == null) return new List<string>();
			var completion = CompletionService.GetService(document);
			if (completion == null) return new List<string>();
			var result = completion.GetCompletionsAsync(document, before.Length + text.Length).GetAwaiter().GetResult();
			if (result == null) return new List<string>();
			return result.ItemsList.Select(item => item.DisplayText)
				.Where(item => string.IsNullOrEmpty(prefix) || item.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
				.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(item => item, StringComparer.OrdinalIgnoreCase).Take(MaximumCompletions).ToList();
		} catch {
			// Roslyn features are intentionally optional at runtime: fall back to the lightweight,
			// metadata-only completion path if a deployment is missing a feature assembly.
			return new List<string>();
		}
	}

	static List<string> CompleteRuntimeInstanceMembers(Type type, string prefix)
	{
		var members = type.GetMembers(BindingFlags.Public | BindingFlags.Instance)
			.Where(member => member.MemberType is MemberTypes.Method or MemberTypes.Property)
			.Select(member => member.Name);

		// Workflow expressions commonly operate on collection variables.  Extension
		// methods are not reflected as instance members, but they are valid C# calls
		// and therefore must appear in the designer completion list.
		if (typeof(System.Collections.IEnumerable).IsAssignableFrom(type)) {
			members = members.Concat(typeof(Enumerable).GetMethods(BindingFlags.Public | BindingFlags.Static)
				.Where(method => method.IsDefined(typeof(System.Runtime.CompilerServices.ExtensionAttribute), inherit: false))
				.Select(method => method.Name));
		}

		return members.Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
			.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).Take(MaximumCompletions).ToList();
	}

	List<string> CompletionInstanceMembers(string? typeName, string prefix)
	{
		if (string.IsNullOrWhiteSpace(typeName)) return new List<string>();
		var compilation = CSharpCompilation.Create("WorkflowExpressionInstanceCompletion", references: MetadataReferences());
		return DescendantTypes(compilation.GlobalNamespace)
			.Where(type => string.Equals(type.Name, typeName, StringComparison.Ordinal))
			.SelectMany(type => type.GetMembers())
			.Where(member => member.DeclaredAccessibility == Accessibility.Public && !member.IsStatic && member.Kind is SymbolKind.Method or SymbolKind.Property or SymbolKind.Field)
			.Select(member => member.Name).Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
			.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).Take(MaximumCompletions).ToList();
	}

	List<string> CompletionStaticMembers(string typeName, string prefix)
	{
		if (string.IsNullOrEmpty(typeName)) return new List<string>();
		var compilation = CSharpCompilation.Create("WorkflowExpressionMemberCompletion", references: MetadataReferences());
		var type = compilation.GetTypeByMetadataName(typeName);
		if (type == null) return new List<string>();
		return type.GetMembers().Where(member => member.DeclaredAccessibility == Accessibility.Public && member.IsStatic && member.Kind is SymbolKind.Method or SymbolKind.Property or SymbolKind.Field)
			.Select(member => member.Name).Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
			.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).Take(MaximumCompletions).ToList();
	}

	/// <summary>
	/// Gets types from the same metadata graph used by expression validation.  In particular this
	/// does not use <see cref="Assembly.LoadFrom(string)"/>: completion must not run user code just
	/// because a workflow refers to a project or a package assembly.
	/// </summary>
	IEnumerable<string> CompletionTypeNames()
	{
		if (completionTypeNames != null) return completionTypeNames;
		var compilation = CSharpCompilation.Create("List<string>", references: MetadataReferences());
		return completionTypeNames = DescendantTypes(compilation.GlobalNamespace)
			.Where(type => type.DeclaredAccessibility == Accessibility.Public && !type.IsImplicitlyDeclared && !type.IsGenericType)
			.Select(type => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", "", StringComparison.Ordinal))
			.Where(name => name.IndexOf('.') >= 0)
			.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
	}

	static IEnumerable<INamedTypeSymbol> DescendantTypes(INamespaceSymbol @namespace)
	{
		foreach (var type in @namespace.GetTypeMembers()) {
			yield return type;
			foreach (var nested in DescendantTypes(type)) yield return nested;
		}
		foreach (var child in @namespace.GetNamespaceMembers())
			foreach (var type in DescendantTypes(child)) yield return type;
	}

	static IEnumerable<INamedTypeSymbol> DescendantTypes(INamedTypeSymbol type)
	{
		foreach (var nested in type.GetTypeMembers()) {
			yield return nested;
			foreach (var descendant in DescendantTypes(nested)) yield return descendant;
		}
	}

	static Type? ResolveCompletionType(string name, bool visualBasic) => name switch {
		"Math" => typeof(Math), "DateTime" => typeof(DateTime), "String" when visualBasic => typeof(string),
		"string" when !visualBasic => typeof(string), _ => null
	};

	static Type? ResolveVariableCompletionType(string? name) => name?.Trim().ToLowerInvariant() switch {
		"string" => typeof(string), "int" or "int32" => typeof(int), "bool" or "boolean" => typeof(bool),
		"double" => typeof(double), "decimal" => typeof(decimal), "datetime" => typeof(DateTime), _ => null
	};

	/// <summary>The document's imports, minus any namespace the expression compilation cannot see.
	/// The metadata references available here are the trusted platform assemblies plus the
	/// project's own, which need not cover every namespace a workflow declares; emitting a using
	/// for a namespace that is not there would fail every expression with an unrelated error.</summary>
	IReadOnlyList<string> ResolvableImports(WorkflowDocument document)
	{
		var imports = document.GetImports();
		var probe = CSharpCompilation.Create("WorkflowImports", Array.Empty<SyntaxTree>(), MetadataReferences());
		return imports.Where(name => Resolves(probe.GlobalNamespace, name)).ToList();

		static bool Resolves(INamespaceSymbol root, string name)
		{
			var current = root;
			foreach (var part in name.Split('.')) {
				current = current.GetNamespaceMembers().FirstOrDefault(member => string.Equals(member.Name, part, StringComparison.Ordinal))!;
				if (current == null) return false;
			}
			return true;
		}
	}

	IEnumerable<MetadataReference> MetadataReferences() => ExpressionReferences.For(activityLibraries);
}
