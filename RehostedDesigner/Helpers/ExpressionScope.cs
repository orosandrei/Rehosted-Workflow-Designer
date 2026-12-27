using System;
using System.Activities;
using System.Activities.Presentation.Model;
using System.Activities.Presentation.Services;
using System.Collections.Generic;
using System.Linq;

namespace RehostedWorkflowDesigner.Helpers
{
    static class ExpressionScope
    {
        /// <summary>
        /// Gets the variables and arguments that an expression can use. The designer passes the variables, from the innermost scope outwards, but not the arguments of the workflow.
        /// </summary>
        public static IDictionary<string, Type> GetSymbols(IEnumerable<ModelItem> variables, StringComparer nameComparer)
        {
            var symbols = new Dictionary<string, Type>(nameComparer);

            // Variable and DelegateArgument are both location references
            foreach (var variable in (variables ?? new ModelItem[0]).Select(item => item.GetCurrentValue()).OfType<LocationReference>())
                Add(symbols, variable.Name, variable.Type);

            var model = CustomWfDesigner.Instance.Context.Services.GetService<ModelService>();
            var workflow = model == null || model.Root == null ? null : model.Root.GetCurrentValue() as ActivityBuilder;
            if (workflow != null)
                foreach (var argument in workflow.Properties)
                    Add(symbols, argument.Name, ValueType(argument.Type));

            return symbols;
        }

        private static void Add(IDictionary<string, Type> symbols, string name, Type type)
        {
            if (!string.IsNullOrWhiteSpace(name) && type != null && !symbols.ContainsKey(name))
                symbols.Add(name, type);
        }

        // InArgument<string> holds a string
        private static Type ValueType(Type type)
        {
            return typeof(Argument).IsAssignableFrom(type) && type.IsGenericType ? type.GetGenericArguments()[0] : type;
        }
    }
}
