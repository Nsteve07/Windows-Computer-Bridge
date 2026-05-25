using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal static class AuditLog
{
	public static void Write(string action, object payload)
	{
		try
		{
			RuntimePaths.Ensure();
			string path = Path.Combine(RuntimePaths.LogDir, $"bridge-{DateTime.UtcNow:yyyyMMdd}.jsonl");
			JsonObject jsonObject = new JsonObject
			{
				["utc"] = DateTime.UtcNow.ToString("o"),
				["action"] = action,
				["payload"] = JsonSerializer.SerializeToNode(payload, ProgramJson.Options)
			};
			File.AppendAllText(path, jsonObject.ToJsonString(ProgramJson.Options) + Environment.NewLine, Encoding.UTF8);
		}
		catch
		{
		}
	}
}
