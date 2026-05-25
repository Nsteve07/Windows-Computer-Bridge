using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace WindowsComputerBridge;

internal static class InputSink
{
	public static void Run(string outputPath, string initialText = "")
	{
		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath)));
		Application.EnableVisualStyles();
		Application.SetCompatibleTextRenderingDefault(defaultValue: false);
		Form form = new Form
		{
			Text = "WCB Input Sink - " + Path.GetFileName(outputPath),
			Width = 820,
			Height = 360,
			StartPosition = FormStartPosition.CenterScreen,
			TopMost = true
		};
		try
		{
			TextBox textBox = new TextBox
			{
				Multiline = true,
				AcceptsReturn = true,
				AcceptsTab = true,
				Dock = DockStyle.Fill,
				Font = new Font("Consolas", 14f),
				ScrollBars = ScrollBars.Vertical,
				Text = initialText
			};
			try
			{
				textBox.TextChanged += delegate
				{
					File.WriteAllText(outputPath, textBox.Text, Encoding.UTF8);
				};
				form.Controls.Add(textBox);
				form.Shown += delegate
				{
					form.Activate();
					textBox.SelectionStart = textBox.TextLength;
					textBox.SelectionLength = 0;
					textBox.Focus();
				};
				File.WriteAllText(outputPath, initialText, Encoding.UTF8);
				Application.Run(form);
			}
			finally
			{
				if (textBox != null)
				{
					((IDisposable)textBox).Dispose();
				}
			}
		}
		finally
		{
			if (form != null)
			{
				((IDisposable)form).Dispose();
			}
		}
	}
}
