using System;
using System.Activities;
using System.ComponentModel;

namespace MeetupWfIntro.MeetupActivityLibrary.Misc
{
    /// <summary>
    /// Custom Activity that displays in a MessageBox the Value of the InputData argument
    /// </summary>
    [Description("Shows a value in a message box.")]
    public sealed class ShowMessageBox : CodeActivity
    {
        public InArgument<Object> InputData { get; set; }

        public ShowMessageBox()
        {
            DisplayName = "Message";
        }

        /// <summary>
        /// Uses the host's <see cref="IUserNotifier"/>; without one the message goes to the console.
        /// </summary>
        protected override void Execute(CodeActivityContext context)
        {
            string message = InputData.Get(context)?.ToString() ?? String.Empty;
            IUserNotifier notifier = context.GetExtension<IUserNotifier>();

            if (notifier != null)
                notifier.Show(message);
            else
                Console.WriteLine(message);
        }
    }
}
