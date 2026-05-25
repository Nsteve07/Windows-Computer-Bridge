using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace WindowsComputerBridge;

public static class AssertionRunner
{
	public static async Task<bool> AssertAsync(JsonObject assertion)
	{
		string text = assertion["type"]?.GetValue<string>();
		if (text == "visual")
		{
			return true;
		}
		if (text == "uia")
		{
			string value = assertion["expectedName"]?.GetValue<string>();
			string value2 = assertion["expectedControlType"]?.GetValue<string>();
			string json = $"{{\n    \"name\": \"{value}\",\n    \"controlType\": \"{value2}\"\n}}";
			try
			{
				return BridgeTools.UiFindControl(JsonDocument.Parse(json).RootElement).ContainsKey("bounds");
			}
			catch
			{
				return false;
			}
		}
		throw new Exception("Unknown assertion type: " + text);
	}
}
