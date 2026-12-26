namespace RehostedWorkflowDesigner.Helpers
{
	using System;
	using System.IO;
	using System.Text;

	/// <summary>
	/// Passes on everything written to it. Raised on the thread that writes.
	/// </summary>
	public sealed class ConsoleWriter : TextWriter
	{
		public override Encoding Encoding => Encoding.UTF8;

		public event Action<string> WriteEvent;

		// All other overloads of TextWriter end up in these.
		public override void Write(char value) => WriteEvent?.Invoke(value.ToString());

		public override void Write(char[] buffer, int index, int count) => WriteEvent?.Invoke(new string(buffer, index, count));

		public override void Write(string value) => WriteEvent?.Invoke(value);

		public override void WriteLine(string value) => WriteEvent?.Invoke(value + CoreNewLineText);

		string CoreNewLineText => new string(CoreNewLine);
	}
}
