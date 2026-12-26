using System;
using System.Windows;

namespace RehostedWorkflowDesigner
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        /// <summary>
        /// OpenAvalon 12.0.0-preview.225 draws stray lines after parts of the window changed, unless this is off.
        /// It reads the setting when the first window is created.
        /// </summary>
        [System.Runtime.CompilerServices.ModuleInitializer]
        internal static void AvoidStrayLines()
        {
            const string name = "PROGPU_WPF_INCREMENTAL_SCENE_PAGES";
            if (Environment.GetEnvironmentVariable(name) == null) Environment.SetEnvironmentVariable(name, "0");
        }

    }
}
