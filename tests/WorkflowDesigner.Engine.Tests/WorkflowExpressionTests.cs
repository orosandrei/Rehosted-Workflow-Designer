// Adapted from WorkflowDesigner.Host.Tests in lextudio/opendevelop-addins (MIT). See THIRD-PARTY-NOTICES.md.
using System.Activities;
using System.Activities.Statements;
using System.Activities.Validation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CSharp.Activities;
using Microsoft.VisualBasic.Activities;
using Xunit;

namespace RehostedWorkflowDesigner.Engine;

/// <summary>Text expressions: what the editor accepts, what validation reports and what a run computes.</summary>
public sealed class WorkflowExpressionTests
{
	static WorkflowDocument Workflow(Activity root)
	{
		var document = new WorkflowDocument();
		using var writer = new StringWriter();
		using (var xml = System.Xml.XmlWriter.Create(writer))
			System.Xaml.XamlServices.Save(System.Activities.XamlIntegration.ActivityXamlServices.CreateBuilderWriter(new System.Xaml.XamlXmlWriter(xml, new System.Xaml.XamlSchemaContext())), new ActivityBuilder { Name = "TestWorkflow", Implementation = root });
		document.Reset(writer.ToString());
		Assert.True(document.LastParseSucceeded, document.Error);
		return document;
	}

	static WorkflowSession Open(WorkflowDocument workflow) => new(workflow.ToXaml(), new[] { typeof(WorkflowExpressionTests).Assembly });

	[Theory]
	[InlineData("=left + right.Length", "10")]
	[InlineData("=vb:left + right.Length", "10")]
	[InlineData("=left > 5 ? left : 0", "7")]
	public void Run_computes_csharp_and_visual_basic_expressions(string expression, string expected)
	{
		var workflow = Workflow(new Sequence { Activities = { new Assign<int>() } });
		Assert.True(workflow.AddArgument("left", "Int32", ""));
		Assert.True(workflow.AddArgument("result", "Int32", "", "Out"));
		var assign = (Assign<int>)workflow.Find("0")!;
		assign.To = new OutArgument<int>(new System.Activities.Expressions.ArgumentReference<int>("result"));
		Assert.True(workflow.SetProperty("0", "Value", expression));
		Assert.True(workflow.AddVariable("right", "String", "=" + (expression.StartsWith("=vb:") ? "vb:" : "") + "\"abc\""));
		var service = Open(workflow);
		Assert.DoesNotContain(service.ValidateWorkflow().Diagnostics, diagnostic => diagnostic.PropertyName == "Value");
		// A second run compiles again and must not see anything left over from the first.
		for (var run = 0; run < 2; run++) {
			var result = service.Run(new Dictionary<string, string> { ["left"] = "7" });
			Assert.True(result.Succeeded, result.Message);
			Assert.Equal(expected, result.Outputs["result"]);
		}
	}

	[Fact]
	public void Run_uses_imports_and_types_of_the_project()
	{
		var workflow = Workflow(new If());
		Assert.True(workflow.AddImport("System.Text"));
		Assert.True(workflow.AddImport("RehostedWorkflowDesigner.Engine"));
		Assert.True(workflow.SetProperty("", "Condition", "=new StringBuilder(\"a\").Length + RunProjectType.Value == 43"));
		var result = Open(workflow).Run();
		Assert.True(result.Succeeded, result.Message);
	}

	[Fact]
	public async Task Validating_during_a_paused_run_does_not_disturb_it()
	{
		var workflow = Workflow(new Sequence { Activities = { new WriteLine(), new If { Then = new Sequence() } } });
		Assert.True(workflow.SetProperty("1", "Condition", "=1 < 2"));
		var service = Open(workflow);
		service.ToggleBreakpoint("0");
		var run = Task.Run(() => service.Run());
		for (var i = 0; i < 300 && !service.GetDebugState().IsPaused; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
		Assert.True(service.GetDebugState().IsPaused);
		Assert.True(service.ValidateWorkflow().IsValid);
		Assert.True(service.ContinueRun());
		var result = await run.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
		Assert.True(result.Succeeded, result.Message);
	}

	[Fact]
	public void Run_reports_an_expression_that_does_not_compile()
	{
		var workflow = Workflow(new If());
		Assert.True(workflow.SetProperty("", "Condition", "=missing"));
		var result = Open(workflow).Run();
		Assert.False(result.Succeeded);
		Assert.Contains("missing", result.Message);
	}

	[Theory]
	[InlineData("number + 1")]
	[InlineData("text?.Length ?? 0")]
	[InlineData("number switch { 1 => 2, _ => 3 }")]
	[InlineData("int.TryParse(text, out var n) ? n : 0")]
	[InlineData("text")]
	[InlineData("number = 5")]
	[InlineData("missing")]
	[InlineData("(number, 1).Item1")]
	[InlineData("text.Length > 1 ? 1 : 0")]
	[InlineData("vb:number + 1")]
	[InlineData("vb:text")]
	[InlineData("vb:text.Lenth")]
	[InlineData("vb:If(number > 1, 2, 3)")]
	public void The_editor_agrees_with_corewf(string expression)
	{
		var visualBasic = expression.StartsWith("vb:");
		var text = visualBasic ? expression[3..] : expression;
		var number = new Variable<int>("number"); var target = new Variable<int>("target");
		var expected = ActivityValidationServices.Validate(
			new Sequence { Variables = { number, new Variable<string>("text"), target }, Activities = { new Assign<int> { To = target, Value = new InArgument<int>(visualBasic ? new VisualBasicValue<int>(text) : new CSharpValue<int>(text)) } } },
			new ValidationSettings { ForceExpressionCache = false });

		var workflow = Workflow(new Sequence { Activities = { new Assign<int>() } });
		Assert.True(workflow.AddVariable("number", "Int32", "")); Assert.True(workflow.AddVariable("text", "String", ""));
		var actual = Open(workflow).ValidateExpression("=" + expression, "0", "Value");
		Assert.True(expected.Errors.Count == 0 == actual.IsValid, "CoreWF: " + string.Join(" | ", expected.Errors.Select(error => error.Message)) + "\nEditor: " + string.Join(" | ", actual.Diagnostics));
	}

	[Fact]
	public void An_activity_with_missing_expressions_can_be_filled_in()
	{
		var service = Open(Workflow(new Sequence { Variables = { new Variable<int>("total") }, Activities = { new Assign<int>() } }));
		var state = service.SetProperty("0", "Value", "=total + 1");
		Assert.Equal("=total + 1", Assert.Single(state.Tree!.Children).Properties.Single(property => property.Name == "Value").Value);
	}

	[Fact]
	public void The_editor_knows_generic_variable_types()
	{
		var workflow = Workflow(new Sequence());
		Assert.True(workflow.AddVariable("values", typeof(List<int>).AssemblyQualifiedName!, ""));
		var service = Open(workflow);
		Assert.True(service.ValidateExpression("=values.Count + values[0]").IsValid);
		Assert.True(service.ValidateExpression("=vb:values.Count + values(0)").IsValid);
	}

	[Theory]
	[InlineData("=text?.Length > 1")]
	[InlineData("=text")]
	[InlineData("=vb:text.Lenth > 1")]
	public void Workflow_validation_names_the_activity_and_property_of_a_wrong_expression(string expression)
	{
		var workflow = Workflow(new Sequence { Activities = { new WriteLine(), new If { Then = new Sequence() } } });
		Assert.True(workflow.AddArgument("text", "String", ""));
		Assert.True(workflow.SetProperty("1", "Condition", expression));
		var service = Open(workflow);
		var result = service.ValidateWorkflow();
		Assert.False(result.IsValid);
		Assert.All(result.Diagnostics, diagnostic => Assert.Equal(("1", "Condition"), (diagnostic.ElementId, diagnostic.PropertyName)));
	}

	[Fact]
	public void Workflow_validation_reports_two_expression_languages()
	{
		var workflow = Workflow(new Sequence { Activities = { new If { Then = new Sequence() }, new If { Then = new Sequence() } } });
		Assert.True(workflow.SetProperty("0", "Condition", "=1 < 2"));
		Assert.True(workflow.SetProperty("1", "Condition", "=vb:1 < 2"));
		var service = Open(workflow);
		Assert.False(service.ValidateWorkflow().IsValid);
		Assert.False(service.Run().Succeeded);
	}
}

public static class RunProjectType { public static int Value => 42; }
