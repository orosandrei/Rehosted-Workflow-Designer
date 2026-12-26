// Adapted from WorkflowDesigner.Host in lextudio/opendevelop-addins (MIT). See THIRD-PARTY-NOTICES.md.
using System.Activities;
using System.Reflection;
using Microsoft.CodeAnalysis;

namespace RehostedWorkflowDesigner.Engine;

/// <summary>The assemblies that expressions are checked against: everything this app ships with, plus the
/// activity libraries. A run happens in this process, so it sees the same assemblies.</summary>
static class ExpressionReferences
{
	static readonly Lazy<Dictionary<string, (AssemblyName Name, MetadataReference Reference)>> platform = new(() => {
		var result = new Dictionary<string, (AssemblyName, MetadataReference)>(StringComparer.OrdinalIgnoreCase);
		foreach (var path in (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string)?.Split(Path.PathSeparator) ?? Array.Empty<string>())
			if (Read(path) is { } entry) result.TryAdd(entry.Name.Name!, entry);
		return result;
	});
	static readonly Dictionary<string, (AssemblyName Name, MetadataReference Reference)> libraries = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>Makes CoreWF's own validation use the same assemblies.</summary>
	static ExpressionReferences() => DesignTimeMetadataReferences.HostReferences = () => new DesignTimeReferenceSet(
		All().Select(entry => entry.Name).ToArray(),
		name => All().FirstOrDefault(entry => string.Equals(entry.Name.Name, name.Name, StringComparison.OrdinalIgnoreCase)).Reference);

	public static IReadOnlyList<MetadataReference> For(IEnumerable<Assembly> activityLibraries)
	{
		lock (libraries)
			foreach (var assembly in activityLibraries) {
				var name = assembly.GetName().Name!;
				if (!platform.Value.ContainsKey(name) && !libraries.ContainsKey(name) && Read(assembly.Location) is { } entry) libraries.Add(name, entry);
			}
		return All().Select(entry => entry.Reference).ToList();
	}

	/// <summary>The same assemblies, for the compilation of a workflow that is about to run.</summary>
	public static List<System.Activities.Expressions.AssemblyReference> ForRun(IEnumerable<Assembly> activityLibraries)
	{
		var references = activityLibraries.Select(assembly => new System.Activities.Expressions.AssemblyReference { Assembly = assembly }).ToList();
		var libraryNames = references.Select(reference => reference.Assembly.GetName().Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
		foreach (var (name, _) in platform.Value.Values.Where(entry => !libraryNames.Contains(entry.Name.Name)))
			try { references.Add(new() { Assembly = Assembly.Load(name) }); }
			catch (Exception exception) when (exception is IOException or BadImageFormatException) { } // not for this system
		return references;
	}

	static List<(AssemblyName Name, MetadataReference Reference)> All()
	{
		lock (libraries) return platform.Value.Values.Concat(libraries.Values).ToList();
	}

	static (AssemblyName Name, MetadataReference Reference)? Read(string path)
	{
		if (!File.Exists(path)) return null;
		try { return (AssemblyName.GetAssemblyName(path), MetadataReference.CreateFromFile(path)); }
		catch (BadImageFormatException) { return null; } // a native library
	}
}
