using RehostedWorkflowDesigner.Helpers;
using System;
using System.Activities.Presentation.Hosting;
using System.Activities.Presentation.Model;
using System.Activities.Presentation.View;
using System.Collections.Generic;

namespace RehostedWorkflowDesigner.VbExpressionEditor
{
    public class VbExpressionEditorService : IExpressionEditorService
    {
        public void CloseExpressionEditors()
        {

        }
        public IExpressionEditorInstance CreateExpressionEditor(AssemblyContextControlItem assemblies, ImportedNamespaceContextItem importedNamespaces, List<ModelItem> variables, string text)
        {
            return CreateExpressionEditor(importedNamespaces, variables, text);
        }
        public IExpressionEditorInstance CreateExpressionEditor(AssemblyContextControlItem assemblies, ImportedNamespaceContextItem importedNamespaces, List<ModelItem> variables, string text, System.Windows.Size initialSize)
        {
            return CreateExpressionEditor(importedNamespaces, variables, text);
        }
        public IExpressionEditorInstance CreateExpressionEditor(AssemblyContextControlItem assemblies, ImportedNamespaceContextItem importedNamespaces, List<ModelItem> variables, string text, Type expressionType)
        {
            return CreateExpressionEditor(importedNamespaces, variables, text);
        }
        public IExpressionEditorInstance CreateExpressionEditor(AssemblyContextControlItem assemblies, ImportedNamespaceContextItem importedNamespaces, List<ModelItem> variables, string text, Type expressionType, System.Windows.Size initialSize)
        {
            return CreateExpressionEditor(importedNamespaces, variables, text);
        }

        private static IExpressionEditorInstance CreateExpressionEditor(ImportedNamespaceContextItem importedNamespaces, List<ModelItem> variables, string text)
        {
            var symbols = ExpressionScope.GetSymbols(variables, StringComparer.OrdinalIgnoreCase);
            return new VbExpressionEditorInstance(new ExpressionCompletion(true, importedNamespaces.ImportedNamespaces, symbols), text);
        }

        public void UpdateContext(AssemblyContextControlItem assemblies, ImportedNamespaceContextItem importedNamespaces)
        {

        }
    }
}