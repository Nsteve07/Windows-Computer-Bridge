using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace WindowsComputerBridge;

internal static class ApplicationResolver
{
	private static readonly Dictionary<string, string> AppPathAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
	{
		["word"] = "Winword.exe",
		["winword"] = "Winword.exe",
		["microsoft word"] = "Winword.exe",
		["powerpoint"] = "Powerpnt.exe",
		["powerpnt"] = "Powerpnt.exe",
		["microsoft powerpoint"] = "Powerpnt.exe",
		["excel"] = "Excel.exe",
		["microsoft excel"] = "Excel.exe",
		["edge"] = "msedge.exe",
		["microsoft edge"] = "msedge.exe",
		["chrome"] = "chrome.exe",
		["google chrome"] = "chrome.exe",
		["notepad"] = "notepad.exe"
	};

	public static ApplicationResolution Resolve(WindowTarget target)
	{
		string text = FirstNonEmpty(target.Path, target.Name, target.ProcessName);
		JsonObject jsonObject = new JsonObject
		{
			["requested"] = text,
			["target"] = new JsonObject
			{
				["name"] = target.Name,
				["processName"] = target.ProcessName,
				["titleContains"] = target.TitleContains,
				["pathProvided"] = !string.IsNullOrWhiteSpace(target.Path)
			}
		};
		if (!string.IsNullOrWhiteSpace(target.Path))
		{
			string text2 = Environment.ExpandEnvironmentVariables(target.Path.Trim());
			jsonObject["expandedPath"] = text2;
			if (!File.Exists(text2))
			{
				return new ApplicationResolution(Resolved: false, text2, Path.GetFileNameWithoutExtension(text2), "explicit_path_missing", jsonObject);
			}
			return Build(text2, "explicit_path", jsonObject);
		}
		if (string.IsNullOrWhiteSpace(text))
		{
			return new ApplicationResolution(Resolved: false, "", "", "no_name_or_process", jsonObject);
		}
		string text3 = NormalizeAppPathName(text);
		jsonObject["appPathName"] = text3;
		if (TryResolveAppPath(text3, out string executable, out string hive))
		{
			jsonObject["registryHive"] = hive;
			jsonObject["registryAppPath"] = executable;
			return Build(executable, "registry_app_paths", jsonObject);
		}
		if (TryResolveOnPath(text3, out string executable2))
		{
			jsonObject["pathResolved"] = executable2;
			return Build(executable2, "path_environment", jsonObject);
		}
		string text4 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), text3);
		if (File.Exists(text4))
		{
			jsonObject["systemCandidate"] = text4;
			return Build(text4, "system32", jsonObject);
		}
		jsonObject["failure"] = "No registry App Paths entry, PATH executable, or System32 executable was found.";
		return new ApplicationResolution(Resolved: false, "", Path.GetFileNameWithoutExtension(text3), "unresolved", jsonObject);
	}

	private static ApplicationResolution Build(string executable, string source, JsonObject evidence)
	{
		return new ApplicationResolution(Resolved: true, executable, Path.GetFileNameWithoutExtension(executable), source, evidence);
	}

	private static string NormalizeAppPathName(string requested)
	{
		string text = requested.Trim().Trim('"');
		if (text.Contains('\\') || text.Contains('/'))
		{
			return text;
		}
		if (AppPathAliases.TryGetValue(text, out string value))
		{
			return value;
		}
		if (!text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
		{
			return text + ".exe";
		}
		return text;
	}

	private static bool TryResolveAppPath(string exeName, out string executable, out string hive)
	{
		foreach (var item in RegistryCandidates(exeName))
		{
			try
			{
				using RegistryKey registryKey = RegistryKey.OpenBaseKey(item.Hive, item.View);
				using RegistryKey registryKey2 = registryKey.OpenSubKey(item.SubKey);
				string text = registryKey2?.GetValue(null) as string;
				if (!string.IsNullOrWhiteSpace(text))
				{
					string text2 = Environment.ExpandEnvironmentVariables(text.Trim('"'));
					if (File.Exists(text2))
					{
						executable = text2;
						hive = $"{item.Hive}/{item.View}/{item.SubKey}";
						return true;
					}
				}
			}
			catch
			{
			}
		}
		executable = "";
		hive = "";
		return false;
	}

	private static IEnumerable<(RegistryHive Hive, RegistryView View, string SubKey)> RegistryCandidates(string exeName)
	{
		yield return (Hive: RegistryHive.CurrentUser, View: RegistryView.Registry64, SubKey: "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\App Paths\\" + exeName);
		yield return (Hive: RegistryHive.LocalMachine, View: RegistryView.Registry64, SubKey: "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\App Paths\\" + exeName);
		yield return (Hive: RegistryHive.CurrentUser, View: RegistryView.Registry32, SubKey: "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\App Paths\\" + exeName);
		yield return (Hive: RegistryHive.LocalMachine, View: RegistryView.Registry32, SubKey: "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\App Paths\\" + exeName);
	}

	private static bool TryResolveOnPath(string exeName, out string executable)
	{
		string[] array = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
		foreach (string text in array)
		{
			try
			{
				string text2 = Path.Combine(text.Trim('"'), exeName);
				if (File.Exists(text2))
				{
					executable = text2;
					return true;
				}
			}
			catch
			{
			}
		}
		executable = "";
		return false;
	}

	private static string FirstNonEmpty(params string[] values)
	{
		return values.FirstOrDefault((string x) => !string.IsNullOrWhiteSpace(x)) ?? "";
	}
}
