namespace MeetupWfIntro.MeetupActivityLibrary
{
    /// <summary>
    /// Workflow extension that shows a message to the user. The host adds its implementation to the
    /// workflow's extensions, so this library works with any user interface, or with none.
    /// </summary>
    public interface IUserNotifier
    {
        void Show(string message);
    }
}
