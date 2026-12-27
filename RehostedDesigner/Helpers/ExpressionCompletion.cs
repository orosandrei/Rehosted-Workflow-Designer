using Microsoft.CodeAnalysis;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CS = Microsoft.CodeAnalysis.CSharp;
using VB = Microsoft.CodeAnalysis.VisualBasic;

namespace RehostedWorkflowDesigner.Helpers
{
    /// <summary>
    /// Finds what can follow a dot in a C# or Visual Basic expression
    /// </summary>
    public class ExpressionCompletion
    {
        private static readonly ConcurrentDictionary<string, MetadataReference> References = new ConcurrentDictionary<string, MetadataReference>();

        private readonly bool _isVisualBasic;
        private readonly string _codeBefore;
        private readonly string _codeAfter;

        /// <param name="namespaces">The imports of the workflow</param>
        /// <param name="symbols">The variables and arguments that the expression can use</param>
        public ExpressionCompletion(bool isVisualBasic, IEnumerable<string> namespaces, IEnumerable<KeyValuePair<string, Type>> symbols)
        {
            _isVisualBasic = isVisualBasic;
            var imports = new[] { "System", "System.Collections.Generic", "System.Linq", "System.Text" }.Union(namespaces);

            if (isVisualBasic)
            {
                _codeBefore = string.Concat(imports.Select(name => "Imports " + name + "\n"))
                    + "Class WorkflowExpression\nFunction Value() As Object\n"
                    + string.Concat(symbols.Select(symbol => "Dim [" + symbol.Key + "] As " + TypeName(symbol.Value) + " = Nothing\n"))
                    + "Return ";
                _codeAfter = "\nEnd Function\nEnd Class";
            }
            else
            {
                _codeBefore = string.Concat(imports.Select(name => "using " + name + ";\n"))
                    + "class WorkflowExpression { object Value() {\n"
                    + string.Concat(symbols.Select(symbol => TypeName(symbol.Value) + " @" + symbol.Key + " = default(" + TypeName(symbol.Value) + ");\n"))
                    + "return ";
                _codeAfter = "; } }";
            }
        }

        /// <param name="text">The expression up to and including the dot</param>
        public IList<ISymbol> GetMembers(string text)
        {
            // The parsers need a name after the dot to recognize a member access.
            var code = _codeBefore + text + "Member" + _codeAfter;
            var dot = _codeBefore.Length + text.Length - 1;

            SyntaxTree tree;
            Compilation compilation;
            if (_isVisualBasic)
            {
                tree = VB.VisualBasicSyntaxTree.ParseText(code);
                compilation = VB.VisualBasicCompilation.Create("WorkflowExpression", new[] { tree }, LoadedAssemblies());
            }
            else
            {
                tree = CS.CSharpSyntaxTree.ParseText(code);
                compilation = CS.CSharpCompilation.Create("WorkflowExpression", new[] { tree }, LoadedAssemblies());
            }

            var owner = OwnerOf(tree.GetRoot().FindToken(dot).Parent);
            if (owner == null) return new ISymbol[0];

            var model = compilation.GetSemanticModel(tree);
            var named = ModelExtensions.GetSymbolInfo(model, owner).Symbol as INamespaceOrTypeSymbol;
            var container = named ?? ModelExtensions.GetTypeInfo(model, owner).Type;
            if (container == null || container.Kind == SymbolKind.ErrorType) return new ISymbol[0];

            // Behind a type or a namespace there are types and static members, behind a value there are instance members.
            return model.LookupSymbols(dot, container, includeReducedExtensionMethods: named == null)
                .Where(symbol => symbol.CanBeReferencedByName && (symbol is INamespaceOrTypeSymbol || symbol.IsStatic) == (named != null))
                .ToList();
        }

        private static SyntaxNode OwnerOf(SyntaxNode node)
        {
            var csharp = node as CS.Syntax.MemberAccessExpressionSyntax;
            if (csharp != null) return csharp.Expression;
            var visualBasic = node as VB.Syntax.MemberAccessExpressionSyntax;
            return visualBasic != null ? visualBasic.Expression : null;
        }

        /// <summary>
        /// The type of every variable in the designer comes from a loaded assembly
        /// </summary>
        private static IEnumerable<MetadataReference> LoadedAssemblies()
        {
            return AppDomain.CurrentDomain.GetAssemblies()
                .Where(assembly => !assembly.IsDynamic && File.Exists(assembly.Location))
                .Select(assembly => References.GetOrAdd(assembly.Location, path => MetadataReference.CreateFromFile(path)))
                .ToList();
        }

        private string TypeName(Type type)
        {
            if (type.IsArray)
            {
                var commas = new string(',', type.GetArrayRank() - 1);
                return TypeName(type.GetElementType()) + (_isVisualBasic ? "(" + commas + ")" : "[" + commas + "]");
            }

            // The arguments of a nested type include those of the types around it, as in Dictionary`2+KeyCollection.
            var arguments = new Queue<string>(type.GetGenericArguments().Select(TypeName));
            var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
            var parts = definition.FullName.Split('+').Select(part =>
            {
                var tick = part.IndexOf('`');
                if (tick < 0) return part;
                var own = string.Join(", ", Enumerable.Range(0, int.Parse(part.Substring(tick + 1))).Select(_ => arguments.Dequeue()).ToArray());
                return part.Substring(0, tick) + (_isVisualBasic ? "(Of " + own + ")" : "<" + own + ">");
            });
            return (_isVisualBasic ? "Global." : "global::") + string.Join(".", parts.ToArray());
        }
    }
}
