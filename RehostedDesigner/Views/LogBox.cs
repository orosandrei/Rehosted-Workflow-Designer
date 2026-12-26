using System;
using System.Text;
using System.Windows.Controls;

namespace RehostedWorkflowDesigner.Views
{
    /// <summary>
    /// A read-only text box that any thread can write to. Text that arrives quickly is added in one go.
    /// </summary>
    public sealed class LogBox : TextBox
    {
        const int MaximumLength = 200_000;

        readonly StringBuilder _pending = new StringBuilder();
        bool _isScheduled;

        public LogBox()
        {
            IsReadOnly = true;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        }

        public void Append(string text)
        {
            lock (_pending)
            {
                _pending.Append(text);
                // A workflow that writes in a loop must not fill the memory. The end is what matters.
                if (_pending.Length > MaximumLength * 2) _pending.Remove(0, _pending.Length - MaximumLength);
                if (_isScheduled) return;
                _isScheduled = true;
            }
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(Flush));
        }

        public void Reset()
        {
            lock (_pending) _pending.Clear();
            Clear();
        }

        void Flush()
        {
            string text;
            lock (_pending)
            {
                text = _pending.ToString();
                _pending.Clear();
                _isScheduled = false;
            }
            if (Text.Length + text.Length > MaximumLength)
            {
                var all = Text + text;
                Text = all.Substring(all.Length - MaximumLength / 2);
            }
            else AppendText(text);
            ScrollToEnd();
        }
    }
}
