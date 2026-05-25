using System;
using System.IO;

namespace WindowsComputerBridge;

internal static class RuntimePaths
{
	public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowsComputerBridge");

	public static readonly string ConfigDir = Path.Combine(Root, "config");

	public static readonly string LogDir = Path.Combine(Root, "logs");

	public static readonly string ScreenshotDir = Path.Combine(Root, "screenshots");

	public static readonly string BaselineDir = Path.Combine(Root, "baselines");

	public static readonly string PolicyPath = Path.Combine(ConfigDir, "policy.json");

	public static void Ensure()
	{
		Directory.CreateDirectory(ConfigDir);
		Directory.CreateDirectory(LogDir);
		Directory.CreateDirectory(ScreenshotDir);
		Directory.CreateDirectory(BaselineDir);
	}
}
