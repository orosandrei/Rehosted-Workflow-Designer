using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Reflection;
using Xunit;

namespace RehostedWorkflowDesigner.Engine;

public sealed class WorkflowSessionTests
{
	const string SequenceXaml = """
		<Activity x:Class="Test" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
		  <Sequence>
		    <WriteLine Text="first" />
		    <Sequence>
		      <WriteLine Text="inner one" />
		      <WriteLine Text="inner two" />
		    </Sequence>
		    <WriteLine Text="last" />
		  </Sequence>
		</Activity>
		""";

	static CancellationToken Token => TestContext.Current.CancellationToken;

	static string AppFile(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "AppFiles", name));

	static async Task<string> PausedAt(WorkflowSession session, Task run, string? after = null)
	{
		for (var i = 0; i < 400; i++) {
			var state = session.GetDebugState();
			if (state.IsPaused && state.CurrentElementId != after) return state.CurrentElementId;
			if (run.IsCompleted) return "ended";
			await Task.Delay(25, Token);
		}
		throw new TimeoutException();
	}

	[Theory]
	[InlineData("defaultWorkflow.xaml")]
	[InlineData("defaultWorkflowCSharp.xaml")]
	public void The_new_file_templates_load_save_and_run(string file)
	{
		var session = new WorkflowSession(AppFile(file));
		Assert.True(session.GetState().Accepted, session.GetState().Error);
		var saved = session.ToXaml();
		Assert.Equal(saved, new WorkflowSession(saved).ToXaml());
		var result = new WorkflowSession(saved).Run();
		Assert.True(result.Succeeded, result.Message);
	}

	[Fact]
	public void A_missing_activity_library_is_named_in_the_error()
	{
		var state = new WorkflowSession(SequenceXaml.Replace("<WriteLine Text=\"last\" />", "<t:SendSms xmlns:t=\"clr-namespace:Twilio.Activities;assembly=Twilio.Activities\" />")).GetState();
		Assert.False(state.Accepted);
		Assert.Contains("Twilio.Activities", state.Error);
	}

	[Fact]
	public void A_rejected_edit_leaves_the_workflow_and_its_history_alone()
	{
		var session = new WorkflowSession(SequenceXaml);
		var before = session.ToXaml();
		Assert.Throws<InvalidOperationException>(() => session.AddElement("0", "Delay"));
		Assert.Equal(before, session.ToXaml());
		Assert.False(session.GetState().CanUndo);
	}

	[Fact]
	public void Breakpoints_follow_their_activity_through_edits()
	{
		var session = new WorkflowSession(SequenceXaml);
		session.ToggleBreakpoint("2");
		session.MoveElement("2", -1);
		Assert.Equal(new[] { "1" }, session.GetDebugState().BreakpointElementIds);
		session.DeleteElements("0");
		Assert.Equal(new[] { "0" }, session.GetDebugState().BreakpointElementIds);
		session.DeleteElements("0");
		Assert.Empty(session.GetDebugState().BreakpointElementIds);
	}

	[Fact]
	public void An_activity_can_be_dropped_between_two_others()
	{
		var session = new WorkflowSession(SequenceXaml);
		var state = session.AddElement("", "Delay", index: 1);
		Assert.Equal("1", state.CreatedElementId);
		Assert.Equal(new[] { "WriteLine", "Delay", "Sequence", "WriteLine" }, state.Tree!.Children.Select(node => node.Type));
		state = session.MoveElement("0", "", index: 3);
		Assert.Equal("2", state.CreatedElementId);
		Assert.Equal(new[] { "Delay", "Sequence", "WriteLine", "WriteLine" }, state.Tree!.Children.Select(node => node.Type));
		state = session.MoveElement("0", "1", index: 0);
		Assert.Equal("0.0", state.CreatedElementId);
		Assert.Equal(new[] { "Delay", "WriteLine", "WriteLine" }, state.Tree!.Children[0].Children.Select(node => node.Type));
		Assert.Throws<InvalidOperationException>(() => session.MoveElement("0", "0.0"));
		// Each move is one step in the history.
		session.Undo(); session.Undo(); state = session.Undo();
		Assert.False(state.CanUndo);
		Assert.Equal(new[] { "WriteLine", "Sequence", "WriteLine" }, state.Tree!.Children.Select(node => node.Type));
	}

	[Theory]
	[InlineData("")]
	[InlineData("vb:")]
	public void An_out_argument_of_the_workflow_can_be_assigned(string language)
	{
		var session = new WorkflowSession(SequenceXaml);
		session.AddArgument("result", "Int32", "", "Out");
		var assign = session.AddElement("", WorkflowSession.CloseGenericType(session.GetToolbox().Single(item => item.Name == "Assign").TypeName, "Int32")!).CreatedElementId!;
		session.SetProperty(assign, "To", "=" + language + "result");
		session.SetProperty(assign, "Value", "=" + language + "40 + 2");
		var reopened = new WorkflowSession(session.ToXaml());
		Assert.Equal("=" + language + "result", reopened.GetState().Tree!.Children[^1].Properties.Single(property => property.Name == "To").Value);
		var validation = reopened.ValidateWorkflow();
		Assert.True(validation.IsValid, string.Join("\n", validation.Diagnostics.Select(diagnostic => diagnostic.Message)));
		var result = reopened.Run();
		Assert.True(result.Succeeded, result.Message);
		Assert.Equal("42", result.Outputs["result"]);
	}

	[Fact]
	public void Activities_can_be_added_to_containers_that_are_already_open()
	{
		var session = new WorkflowSession(SequenceXaml);
		Assert.Equal("3", session.AddElement("", "Flowchart").CreatedElementId);
		Assert.Equal("3.0", session.AddElement("3", "Delay").CreatedElementId);
		Assert.Equal("3.$decision-1", session.AddElement("3", "FlowDecision").CreatedElementId);
		var state = session.AddElement("3", "WriteLine");
		var flowchart = state.Tree!.Children[3];
		Assert.Equal("WriteLine", flowchart.Children.Single(node => node.Id == state.CreatedElementId).Type);
		Assert.Equal(new[] { "Delay", "WriteLine", "FlowDecision" }, flowchart.Children.Where(node => !node.IsInternal).Select(node => node.Type));
	}

	static WorkflowSession OpenSample(string name) => new(AppFile("SampleWorkflow/" + name).Replace("FromSeconds(", "FromMilliseconds("), new[] { typeof(MeetupWfIntro.MeetupActivityLibrary.Web.HttpGet).Assembly });

	[Theory]
	[InlineData("GreetingSequence.xaml")]
	[InlineData("GuessNumberFlowchart.xaml")]
	[InlineData("TrafficLightStateMachine.xaml")]
	[InlineData("HttpRequest.xaml")]
	public void Samples_open_valid_and_stay_the_same_when_saved(string name)
	{
		var session = OpenSample(name);
		Assert.True(session.GetState().Accepted, session.GetState().Error);
		Assert.Empty(session.ValidateWorkflow().Diagnostics);
		Assert.Equal(AppFile("SampleWorkflow/" + name).ReplaceLineEndings(), new WorkflowSession(AppFile("SampleWorkflow/" + name)).ToXaml().ReplaceLineEndings());
		// As a file it must be readable for other programs too.
		System.Xml.Linq.XDocument.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(session.ToXaml())));
	}

	// HttpRequest needs the internet, so it is not run here.
	[Theory]
	[InlineData("GreetingSequence.xaml", "1: Hello World!|2: Hello World!|3: Hello World!", "Greeting=Hello World!")]
	[InlineData("GuessNumberFlowchart.xaml", "Guess 1: 50|Guess 2: 25|Guess 3: 37|Guess 4: 43|Guess 5: 40|Guess 6: 41|Guess 7: 42", "Guesses=7")]
	[InlineData("TrafficLightStateMachine.xaml", "Red|Green|Yellow|Red|Green|Yellow|Off", "")]
	public void Samples_run(string name, string expectedOutput, string expectedResult)
	{
		var output = new StringWriter();
		var result = OpenSample(name).Run(extensions: new object[] { output });
		Assert.True(result.Succeeded, result.Message);
		Assert.Equal(expectedOutput, output.ToString().Trim().ReplaceLineEndings("|"));
		Assert.Equal(expectedResult, string.Join(",", result.Outputs.Select(item => item.Key + "=" + item.Value)));
	}

	[Theory]
	[InlineData("GreetingSequence.xaml", "0", "Sequence>Compose the greeting", "1")]
	[InlineData("GuessNumberFlowchart.xaml", "0.2", "Sequence>Find the number (1 to 100)>Show the guess", "0.$decision-3")]
	[InlineData("GuessNumberFlowchart.xaml", "0.$decision-3", "Sequence>Find the number (1 to 100)>Found?", "0.$decision-4")]
	[InlineData("TrafficLightStateMachine.xaml", "0.$state-0.$transition-0.0", "Sequence>Traffic light>Red>2 seconds>Wait", "0.$state-1.0")]
	public async Task Samples_can_be_debugged(string name, string breakpoint, string expectedStack, string next)
	{
		var session = OpenSample(name);
		session.ToggleBreakpoint(breakpoint);
		var run = Task.Run(() => session.Run(extensions: new object[] { new StringWriter() }), TestContext.Current.CancellationToken);
		async Task<WorkflowDebugState> Paused(string id)
		{
			for (var attempt = 0; attempt < 1500 && !run.IsCompleted; attempt++) {
				if (session.GetDebugState() is { IsPaused: true } state && state.CurrentElementId == id) return state;
				await Task.Delay(20, TestContext.Current.CancellationToken);
			}
			throw new Xunit.Sdk.XunitException("Not paused at " + id);
		}
		Assert.Equal(expectedStack, string.Join(">", (await Paused(breakpoint)).CallStack.Select(frame => frame.DisplayName)));
		session.StepRun();
		await Paused(next);
		session.CancelRun();
		Assert.Equal("Workflow cancelled.", (await run).Message);
	}

	[Fact]
	public async Task A_run_pauses_before_the_activity_does_its_work()
	{
		var session = OpenSample("GreetingSequence.xaml");
		session.ToggleBreakpoint("1.$foreach-body.0");
		var output = new StringWriter();
		var run = Task.Run(() => session.Run(extensions: new object[] { output }), TestContext.Current.CancellationToken);
		async Task Pause(string expectedOutput)
		{
			for (var attempt = 0; attempt < 1500 && !run.IsCompleted && !session.GetDebugState().IsPaused; attempt++) await Task.Delay(20, TestContext.Current.CancellationToken);
			Assert.True(session.GetDebugState().IsPaused);
			Assert.Equal(expectedOutput, output.ToString().Trim().ReplaceLineEndings("|"));
		}
		await Pause("");
		session.StepOverRun(); // the next round of the loop
		await Pause("1: Hello World!");
		session.ContinueRun();
		await Pause("1: Hello World!|2: Hello World!");
		session.ContinueRun();
		Assert.True((await run).Succeeded);
	}

	[Theory]
	[InlineData("GreetingSequence.xaml", "=vb:\"Say \"\"hi\"\"\"")]
	[InlineData("HttpRequest.xaml", "=\"Say \\\"hi\\\"\"")]
	public void Plain_text_works_for_an_argument_of_type_Object(string name, string expected)
	{
		var session = OpenSample(name);
		var id = session.AddElement("", typeof(MeetupWfIntro.MeetupActivityLibrary.Misc.ShowMessageBox).AssemblyQualifiedName!).CreatedElementId!;
		var node = session.SetProperty(id, "InputData", "Say \"hi\"").Tree!.Children.Single(child => child.Id == id);
		Assert.Equal(expected, node.Properties.Single(property => property.Name == "InputData").Value);
		Assert.Empty(session.ValidateWorkflow().Diagnostics);
	}

	[Fact]
	public void Missing_libraries_are_named()
	{
		const string xaml = """<Activity xmlns:a="clr-namespace:Twilio;assembly=Twilio.Api" xmlns:b="clr-namespace:System;assembly=mscorlib" xmlns:c="clr-namespace:X;assembly=MeetupActivityLibrary" />""";
		Assert.Equal(new[] { "Twilio.Api" }, WorkflowSession.GetMissingLibraries(xaml, new[] { typeof(MeetupWfIntro.MeetupActivityLibrary.Web.HttpGet).Assembly }));
	}

	// Visual Studio leaves the assembly out for types in the project of the workflow.
	const string ProjectTypesXaml = """
		<Activity x:Class="MiddleOffice.Review" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:local="clr-namespace:MiddleOffice" xmlns:mca="clr-namespace:Microsoft.CSharp.Activities;assembly=System.Activities" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
		  <x:Members><x:Property Name="request" Type="InArgument(local:ReviewRequest)" /></x:Members>
		  <local:Review.request><InArgument x:TypeArguments="local:ReviewRequest"><mca:CSharpValue x:TypeArguments="local:ReviewRequest">new MiddleOffice.ReviewRequest { Action = "Approve" }</mca:CSharpValue></InArgument></local:Review.request>
		  <Sequence><WriteLine><InArgument x:TypeArguments="x:String"><mca:CSharpValue x:TypeArguments="x:String">request.Action</mca:CSharpValue></InArgument></WriteLine></Sequence>
		</Activity>
		""";

	[Fact]
	public void Types_of_the_workflows_own_project_are_found_in_the_activity_libraries()
	{
		var session = new WorkflowSession(ProjectTypesXaml, new[] { typeof(MiddleOffice.ReviewRequest).Assembly });
		Assert.True(session.GetState().Accepted, session.GetState().Error);
		var output = new StringWriter();
		var result = session.Run(extensions: new object[] { output });
		Assert.True(result.Succeeded, result.Message);
		Assert.Equal("Approve", output.ToString().Trim());
	}

	[Fact]
	public void A_missing_library_is_named_by_its_namespace_when_the_workflow_does_not_name_it()
	{
		Assert.Equal(new[] { "the library with the namespace MiddleOffice" }, WorkflowSession.GetMissingLibraries(ProjectTypesXaml, Array.Empty<Assembly>()));
		Assert.Empty(WorkflowSession.GetMissingLibraries(ProjectTypesXaml, new[] { typeof(MiddleOffice.ReviewRequest).Assembly }));
		const string ownClassOnly = """<Activity x:Class="App.Main" xmlns:this="clr-namespace:App" this:Main.name="x" />""";
		Assert.Empty(WorkflowSession.GetMissingLibraries(ownClassOnly, Array.Empty<Assembly>()));
	}

	[Fact]
	public void Errors_point_to_the_right_activity_when_there_are_arguments()
	{
		var session = OpenSample("GreetingSequence.xaml");
		session.SetProperty("1.$foreach-body.0", "Text", "=vb:missing");
		var diagnostic = Assert.Single(session.ValidateWorkflow().Diagnostics);
		Assert.Equal(("1.$foreach-body.0", "Text"), (diagnostic.ElementId, diagnostic.PropertyName));
	}

	[Fact]
	public void The_typed_result_of_an_activity_can_be_set()
	{
		var session = OpenSample("HttpRequest.xaml");
		session.SetProperty("0.0.0", "Result", "");
		Assert.Equal("=page", session.SetProperty("0.0.0", "Result", "=page").Tree!.Children[0].Children[0].Children[0].Properties.Single(property => property.Name == "Result").Value);
	}

	[Theory]
	[InlineData("=")]
	[InlineData("=vb:")]
	public void Validation_and_run_agree_about_Linq(string prefix)
	{
		var session = new WorkflowSession(SequenceXaml);
		var id = session.AddElement("", "WriteLine").CreatedElementId!;
		session.SetProperty(id, "Text", prefix + "Enumerable.Range(1, 3).Sum().ToString()");
		var diagnostic = Assert.Single(session.ValidateWorkflow().Diagnostics);
		Assert.Equal((id, "Text"), (diagnostic.ElementId, diagnostic.PropertyName));
		session.AddImport("System.Linq");
		Assert.True(session.ValidateWorkflow().IsValid);
		var output = new StringWriter();
		var result = session.Run(extensions: new object[] { output });
		Assert.True(result.Succeeded, result.Message);
		Assert.Contains("6", output.ToString());
	}

	[Theory]
	[InlineData("=\"\".")]
	[InlineData("=vb:\"\".")]
	public void Completion_offers_every_member_and_no_activities(string expression)
	{
		var session = new WorkflowSession(SequenceXaml);
		var items = session.CompleteExpression(expression, "");
		Assert.Contains("ToUpper", items);
		Assert.Contains("Zip", items);
		Assert.DoesNotContain("Math", items);
		Assert.DoesNotContain("Write Line", session.CompleteExpression("=W", "W"));
	}

	[Fact]
	public void The_main_property_of_an_activity_is_first() =>
		Assert.Equal("Text", new WorkflowSession(SequenceXaml).AddElement("", "WriteLine").Tree!.Children[^1].Properties.First(property => !property.Name.StartsWith('$')).Name);

	[Fact]
	public void The_toolbox_has_the_activities_that_users_know()
	{
		var toolbox = new WorkflowSession(SequenceXaml).GetToolbox();
		Assert.Contains(toolbox, item => (item.Category, item.DisplayName) == ("Primitives", "Write Line"));
		Assert.Contains(toolbox, item => (item.Category, item.DisplayName) == ("State Machine", "State Machine"));
		Assert.DoesNotContain(toolbox, item => item.Name.StartsWith("Internal", StringComparison.Ordinal) || item.Name.EndsWith("Validator", StringComparison.Ordinal));
		Assert.Equal(toolbox.Count, toolbox.Select(item => item.DisplayName).Distinct().Count());
	}

	[Fact]
	public void A_flowchart_can_loop_through_a_decision()
	{
		var session = new WorkflowSession(SequenceXaml);
		session.AddElement("", "Flowchart");
		session.AddVariable("count", "Int32", "", "3");
		var add = session.AddElement("3", WorkflowSession.CloseGenericType(session.GetToolbox().Single(item => item.Name == "Assign").TypeName, "Int32")!).CreatedElementId!;
		session.SetProperty(add, "To", "=count");
		session.SetProperty(add, "Value", "=count + 1");
		var decision = session.AddElement("3", "FlowDecision").CreatedElementId!;
		session.SetProperty(decision, "Condition", "=count < 3");
		Assert.Equal("More?", session.SetProperty(decision, "$displayName", "More?").Tree!.Children[3].Children.Single(node => node.Id == decision).Name);
		var done = session.AddElement("3", "WriteLine").CreatedElementId!;
		session.SetProperty(done, "Text", "=\"count is \" + count");
		session.ConnectFlowDecision(decision, add, trueBranch: true);
		session.ConnectFlowDecision(decision, done, trueBranch: false);
		Assert.Throws<InvalidOperationException>(() => session.ConnectFlowDecision(decision, "0", trueBranch: true));
		Assert.Throws<InvalidOperationException>(() => session.ConnectFlow(add, add));
		// The step keeps its connection to the decision when more steps are added.
		var step = session.AddElement("3", "Delay").Tree!.Children[3].Children.Single(node => node.Id == add);
		Assert.Equal(decision, step.Properties.Single(property => property.Name == "$flowNext").Value);
		var output = new StringWriter();
		var result = session.Run(extensions: new object[] { output });
		Assert.True(result.Succeeded, result.Message);
		Assert.EndsWith("count is 3", output.ToString().TrimEnd());
	}

	[Fact]
	public void States_are_connected_in_one_step()
	{
		var session = new WorkflowSession(SequenceXaml);
		session.AddElement("", "StateMachine");
		session.AddElement("3", "State");
		session.AddElement("3", "State");
		var state = session.ConnectStates("3.$state-0", "3.$state-1");
		var transition = state.Tree!.Children[3].Children[0].Children.Single();
		Assert.Equal((state.CreatedElementId, "3.$state-1"), (transition.Id, transition.Properties.Single(property => property.Name == "$target").Value));
		Assert.Empty(session.Undo().Tree!.Children[3].Children[0].Children);
	}

	[Fact]
	public void Dropping_and_moving_count_activities_not_variable_defaults()
	{
		var session = new WorkflowSession(SequenceXaml);
		session.AddVariable("total", "Int32", "=1 + 2");
		var state = session.AddElement("", "Delay", index: 1);
		Assert.Equal(new[] { "WriteLine", "Delay", "Sequence", "WriteLine" }, state.Tree!.Children.Where(node => !node.IsInternal).Select(node => node.Type));
		Assert.Equal("Delay", state.Tree.Children.Single(node => node.Id == state.CreatedElementId).Type);
		state = session.MoveElement(state.CreatedElementId!, 1);
		Assert.Equal(new[] { "WriteLine", "Sequence", "Delay", "WriteLine" }, state.Tree!.Children.Where(node => !node.IsInternal).Select(node => node.Type));
		Assert.Equal("Delay", state.Tree.Children.Single(node => node.Id == state.CreatedElementId).Type);
	}

	[Fact]
	public void An_activity_can_be_dropped_into_a_branch_of_choice()
	{
		var session = new WorkflowSession(SequenceXaml);
		var state = session.AddElement("", "If");
		Assert.Equal(new[] { "Then", "Else" }, state.Tree!.Children[3].EmptySlots);
		state = session.AddElement("3", "Delay", slot: "Else");
		var branch = Assert.Single(state.Tree!.Children[3].Children, node => !node.IsInternal);
		Assert.Equal(("Else", "Delay", state.CreatedElementId), (branch.Role, branch.Type, branch.Id));
		state = session.MoveElement("0", "3", slot: "Then");
		Assert.Empty(state.Tree!.Children[2].EmptySlots);
		Assert.Equal("WriteLine", state.Tree.Children[2].Children.Single(node => node.Role == "Then").Type);
	}

	[Fact]
	public void Undo_and_redo_report_where_elements_moved()
	{
		var session = new WorkflowSession(SequenceXaml);
		session.ToggleBreakpoint("2");
		var state = session.DeleteElements("0");
		Assert.False(state.MovedIds.ContainsKey("0"));
		Assert.Equal("0.1", state.MovedIds["1.1"]);
		state = session.Undo();
		Assert.Equal("1.1", state.MovedIds["0.1"]);
		Assert.Equal(new[] { "2" }, session.GetDebugState().BreakpointElementIds);
		state = session.Redo();
		Assert.Equal("0.1", state.MovedIds["1.1"]);
		Assert.Equal(new[] { "1" }, session.GetDebugState().BreakpointElementIds);
	}

	[Fact]
	public async Task Stepping_goes_into_over_and_out_of_containers()
	{
		var session = new WorkflowSession(SequenceXaml);
		session.ToggleBreakpoint("0");
		var run = Task.Run(() => session.Run(), Token);
		Assert.Equal("0", await PausedAt(session, run));
		Assert.True(session.StepRun());
		Assert.Equal("1", await PausedAt(session, run, "0"));
		Assert.True(session.StepRun());
		Assert.Equal("1.0", await PausedAt(session, run, "1"));
		Assert.Equal(new[] { "", "1", "1.0" }, session.GetDebugState().CallStack.Select(frame => frame.ElementId));
		Assert.True(session.StepOutRun());
		Assert.Equal("2", await PausedAt(session, run, "1.0"));
		Assert.True(session.ContinueRun());
		Assert.True((await run).Succeeded);

		run = Task.Run(() => session.Run(), Token);
		Assert.Equal("0", await PausedAt(session, run));
		Assert.True(session.StepRun());
		Assert.Equal("1", await PausedAt(session, run, "0"));
		Assert.True(session.StepOverRun());
		Assert.Equal("2", await PausedAt(session, run, "1"));
		Assert.True(session.ContinueRun());
		Assert.True((await run).Succeeded);
	}

	[Fact]
	public async Task A_breakpoint_set_while_paused_applies_to_the_current_run()
	{
		var session = new WorkflowSession(SequenceXaml);
		session.ToggleBreakpoint("0");
		var run = Task.Run(() => session.Run(), Token);
		Assert.Equal("0", await PausedAt(session, run));
		session.ToggleBreakpoint("2");
		Assert.True(session.ContinueRun());
		Assert.Equal("2", await PausedAt(session, run, "0"));
		Assert.True(session.ContinueRun());
		Assert.True((await run).Succeeded);
	}

	[Fact]
	public async Task Cancelling_a_paused_run_ends_it_even_with_more_breakpoints_ahead()
	{
		for (var i = 0; i < 20; i++) {
			var session = new WorkflowSession(SequenceXaml);
			foreach (var id in new[] { "0", "1", "1.0", "1.1", "2" }) session.ToggleBreakpoint(id);
			var run = Task.Run(() => session.Run(), Token);
			await PausedAt(session, run);
			Assert.True(session.CancelRun());
			var result = await run.WaitAsync(TimeSpan.FromSeconds(10), Token);
			Assert.False(session.GetDebugState().IsRunning);
		}
	}

	[Fact]
	public void Extensions_reach_the_activities_and_receive_tracking()
	{
		var output = new StringWriter();
		var tracking = new Recorder();
		var result = new WorkflowSession(SequenceXaml).Run(extensions: new object[] { output, tracking });
		Assert.True(result.Succeeded, result.Message);
		Assert.Equal(new[] { "first", "inner one", "inner two", "last" }, output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
		Assert.NotEmpty(tracking.Records);
	}

	[Fact]
	public void A_generic_toolbox_item_is_closed_before_it_is_added()
	{
		var session = new WorkflowSession(SequenceXaml);
		var forEach = session.GetToolbox().Single(item => item.Name == "ForEach");
		Assert.Null(WorkflowSession.CloseGenericType(forEach.TypeName, "NoSuchType"));
		var state = session.AddElement("", WorkflowSession.CloseGenericType(forEach.TypeName, "Int32")!);
		Assert.Equal("3", state.CreatedElementId);
	}

	sealed class Recorder : TrackingParticipant
	{
		public List<TrackingRecord> Records { get; } = new();
		protected override void Track(TrackingRecord record, TimeSpan timeout) { lock (Records) Records.Add(record); }
	}
}
