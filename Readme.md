# .NET Rehosted Workflow Designer #

[![Build](https://github.com/orosandrei/Rehosted-Workflow-Designer/actions/workflows/build.yml/badge.svg)](https://github.com/orosandrei/Rehosted-Workflow-Designer/actions/workflows/build.yml)

A Windows Workflow Foundation designer that runs on Linux, macOS and Windows, on .NET 10.

> The original app for .NET Framework and Windows is on the [master-windows](https://github.com/orosandrei/Rehosted-Workflow-Designer/tree/master-windows) branch. See [what changed](#differences-from-master-windows).

![The designer, paused at a breakpoint in a flowchart](rehosted-workflow-designer-crossplatform.png)

## Getting started ##

You need [git](https://git-scm.com/) and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```sh
git clone --recurse-submodules -b master-crossplatform https://github.com/orosandrei/Rehosted-Workflow-Designer
cd Rehosted-Workflow-Designer
eng/pack-corewf.sh        # once; on Windows: eng\pack-corewf.ps1
dotnet run --project RehostedDesigner
```

The script builds the workflow runtime, [CoreWF](https://github.com/UiPath/CoreWF), into a local NuGet folder, because its current version is not on nuget.org. Run it again only when the `external/CoreWF` submodule changes.

To open a workflow directly, add its path: `dotnet run --project RehostedDesigner -- path/to/workflow.xaml`

On Linux, the Open and Save dialogs need a desktop portal (GNOME, KDE and most other desktops have one), `zenity` or `kdialog`.

**Tested so far:** the app on Linux (Wayland). The app has not been tried on Windows or macOS yet; reports are welcome.

## What it does ##

* **Designer:** sequences, flowcharts, state machines and the other CoreWF activities, with drag and drop, copy and paste, undo and redo
* **Toolbox:** loads activities from assemblies
* **Expressions:** C# and VB, with code completion and validation
* **Variables, arguments and imports**
* **Execution:** run and stop workflows, with a live execution log and output
* **Debugging:** breakpoints, stepping, call stack and input arguments

### Expressions ###

You can type a value straight into a property, or press **…** for the editor with code completion (Ctrl+Space).

| You type | Meaning |
|---|---|
| `Hello` | The text or value itself, without quotes |
| `@name` | The variable or argument `name` |
| `="Hello " + name` | A C# expression |
| `=vb:"Hello " & name` | A VB expression |

A workflow uses one language: choose it with **New**.

### Shortcuts ###

| Keys | Action |
|---|---|
| F5 / Shift+F5 | Run or continue / stop |
| F6 | Validate |
| F9 | Set or remove a breakpoint on the selected activity |
| F10 / F11 / Shift+F11 | Step over / into / out, while paused |
| Enter / F2 | Edit the expression / rename the selected activity |
| Ctrl+D | Duplicate |
| Alt+Up / Alt+Down | Move the activity within its sequence |

## Sample workflows ##

They are in [RehostedDesigner/SampleWorkflow](RehostedDesigner/SampleWorkflow).

| File | Shows |
|---|---|
| GreetingSequence.xaml | A sequence with input and output arguments and a loop, in VB |
| GuessNumberFlowchart.xaml | A flowchart that finds a number between 1 and 100, in C# |
| TrafficLightStateMachine.xaml | A state machine with timed transitions |
| HttpRequest.xaml | A web request with error handling, using the custom activity HttpGet |

## Custom activities ##

[MeetupActivityLibrary](ActivityLibraries/MeetupActivityLibrary) shows how to write your own:

* **HttpGet** downloads the text at a URL
* **ShowMessageBox** shows a value in a message box
* **GetGroupMembers** and **GetRSVPmembers** read member names from Meetup.com. They use an old version of its API and are kept as examples.

An activity library should not depend on the user interface. ShowMessageBox therefore calls the `IUserNotifier` interface, which the app implements.

## Projects ##

| Folder | Content |
|---|---|
| `RehostedDesigner` | The WPF app |
| `WorkflowDesigner.Engine` | Editing, validating, running and debugging workflows, without any user interface |
| `ActivityLibraries` | Custom activities |
| `tests` | Tests of the engine: `dotnet run --project tests/WorkflowDesigner.Engine.Tests` |
| `AvalonEdit` | Builds the text editor from `external/AvalonEdit` |
| `external` | Git submodules, used unmodified |

## Differences from master-windows ##

| | master-windows | This branch |
|---|---|---|
| Platform | .NET Framework 4.5.2 | .NET 10 |
| Workflow runtime | Windows Workflow Foundation | [CoreWF](https://github.com/UiPath/CoreWF) |
| User interface | WPF | [OpenAvalon](https://github.com/lextudio/openavalon), a cross-platform WPF |
| Designer | Microsoft's `System.Activities.Presentation` | Based on the one in [OpenDevelop Addins](https://github.com/lextudio/opendevelop-addins), as Microsoft's was never ported |
| Debugging | No | Yes |

Good to know:

* Workflows that use PowerShell, ServiceModel or Twilio activities do not open. A message names the missing libraries.
* The position of flowchart steps and states is kept in a `.workflowdesigner.layout.json` file beside the workflow. Positions saved by the old designer are not read, and are lost when you save the file here. The app asks first.
* `FlowSwitch` steps in a flowchart are not shown.
* While paused, you can see input arguments, but not the values of variables.
* OpenAvalon is a preview, so expect small drawing glitches.

## Credits ##

Built on [CoreWF](https://github.com/UiPath/CoreWF), and on [OpenAvalon](https://github.com/lextudio/openavalon), [OpenDevelop](https://github.com/lextudio/opendevelop) and the [AvalonEdit fork](https://github.com/lextudio/AvalonEdit) by LeXtudio. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

***

## Links ##

* [Windows Workflow Foundation and .Net Core](https://andreioros.com/blog/windows-workflow-foundation-net-core/)
* [Windows Workflow Foundation in 2017 (overview)](https://andreioros.com/blog/windows-workflow-foundation-2017/)
* blog post about the WF Designer demo - [Windows Workflow Foundation Rehosted Designer](http://andreioros.com/blog/windows-workflow-foundation-rehosted-designer/)
* my WF presentation at Microsoft Summit 2015 [Introduction to Windows Workflow Foundation](http://www.slideshare.net/orosandrei/windows-workflow-foundation-54773529)
* project showcased at [Microsoft Summit 2015](http://andreioros.com/blog/workflow-foundation-microsoft-summit/#more-92) & [Timisoara .NET Meetup 2](http://www.meetup.com/Timisoara-NET-Meetup/events/186254642/)
* Twitter [@orosandrei](http://twitter.com/orosandrei)

***

* MSDN [Windows Workflow Foundation](http://msdn.microsoft.com/en-us/library/dd489441(v=vs.110).aspx)
* MSDN [What's new in WF 4.5](https://msdn.microsoft.com/en-us/library/hh305677.aspx)
* [Roslyn C# Expression Editor](https://github.com/dmetzgar/wf-rehost-roslyn)
* [Custom Expression Editor](https://blogs.msdn.microsoft.com/cathyk/2009/11/05/implementing-a-custom-expression-editor/)
* [Expression Editing Mechanics](https://blogs.msdn.microsoft.com/cathyk/2009/11/09/expression-editing-mechanics/)
* [Avalon Edit](https://github.com/icsharpcode/AvalonEdit)
* [Core Workflow (.net core runtime)](https://github.com/UiPath/corewf)
