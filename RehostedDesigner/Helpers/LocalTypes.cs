using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace RehostedWorkflowDesigner.Helpers
{
    /// <summary>
    /// Visual Studio leaves the assembly out for types in the project of the workflow. Here such types come from
    /// an activity library, and the designer only finds them when it is named.
    /// </summary>
    public static class LocalTypes
    {
        private static readonly Regex LocalNamespace = new Regex(@"xmlns:(?<prefix>[\w.-]+)\s*=\s*[""']clr-namespace:(?<namespace>[^;""']+)(?=[""'])");

        public static string NameAssemblies(string xaml, IEnumerable<Assembly> libraries)
        {
            return LocalNamespace.Replace(xaml, match =>
            {
                var library = libraries.FirstOrDefault(assembly => HasNamespace(assembly, match.Groups["namespace"].Value));
                return library == null ? match.Value : match.Value + ";assembly=" + library.GetName().Name;
            });
        }

        /// <summary>
        /// Gets the namespaces that the workflow uses and that are in none of the libraries
        /// </summary>
        public static IList<string> GetMissingNamespaces(string xaml, IEnumerable<Assembly> libraries)
        {
            // Visual Studio also declares the namespace of the workflow's own class, which needs no library
            var ownClass = Regex.Match(xaml, @"x:Class=[""'](?:[^""']*\.)?([^""'.]+)[""']").Groups[1].Value;
            return LocalNamespace.Matches(NameAssemblies(xaml, libraries)).Cast<Match>()
                .Where(match => Regex.Matches(xaml, @"\b" + Regex.Escape(match.Groups["prefix"].Value) + @":(\w+)").Cast<Match>().Any(use => use.Groups[1].Value != ownClass))
                .Select(match => match.Groups["namespace"].Value)
                .Distinct().ToList();
        }

        private static bool HasNamespace(Assembly assembly, string name)
        {
            if (assembly.IsDynamic) return false;
            try
            {
                return assembly.GetExportedTypes().Any(type => type.Namespace == name);
            }
            catch (IOException)
            {
                return false; // it depends on a library that is not here
            }
            catch (TypeLoadException)
            {
                return false;
            }
        }
    }
}
