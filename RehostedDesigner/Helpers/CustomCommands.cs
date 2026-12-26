using System.Windows.Input;

namespace RehostedWorkflowDesigner.Helpers
{
    /// <summary>
    /// Custom Commands
    /// </summary>
    public static class CustomCommands
    {
        public static RoutedCommand CmdWfNewCSharp = new RoutedCommand("CmdWfNewCSharp", typeof(CustomCommands));
        public static RoutedCommand CmdWfNewVB = new RoutedCommand("CmdWfNewVB", typeof(CustomCommands));
        public static RoutedCommand CmdWfRun = Create("CmdWfRun", Key.F5);
        public static RoutedCommand CmdWfStop = Create("CmdWfStop", Key.F5, ModifierKeys.Shift);
        public static RoutedCommand CmdWfValidate = Create("CmdWfValidate", Key.F6);
        public static RoutedCommand CmdWfBreakpoint = Create("CmdWfBreakpoint", Key.F9);
        public static RoutedCommand CmdWfContinue = new RoutedCommand("CmdWfContinue", typeof(CustomCommands));
        public static RoutedCommand CmdWfStepOver = Create("CmdWfStepOver", Key.F10);
        public static RoutedCommand CmdWfStepInto = Create("CmdWfStepInto", Key.F11);
        public static RoutedCommand CmdWfStepOut = Create("CmdWfStepOut", Key.F11, ModifierKeys.Shift);

        static RoutedCommand Create(string name, Key key, ModifierKeys modifiers = ModifierKeys.None)
        {
            return new RoutedCommand(name, typeof(CustomCommands), new InputGestureCollection { new KeyGesture(key, modifiers) });
        }
    }
}
