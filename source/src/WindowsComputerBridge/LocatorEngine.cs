using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace WindowsComputerBridge;

public static class LocatorEngine
{
	public static async Task<JsonObject> LocateAsync(JsonObject locator, JsonObject? targetWindow = null)
	{
		string text = locator["type"]?.GetValue<string>();
		if (text == "uia")
		{
			string text2 = locator["name"]?.GetValue<string>();
			string value = locator["controlType"]?.GetValue<string>();
			string json = $"{{\n    \"name\": \"{text2}\",\n    \"controlType\": \"{value}\"\n}}";
			if (targetWindow != null)
			{
				string value2 = targetWindow["processName"]?.GetValue<string>();
				if (!string.IsNullOrEmpty(value2))
				{
					json = $"{{\n    \"name\": \"{text2}\",\n    \"controlType\": \"{value}\",\n    \"processName\": \"{value2}\"\n}}";
				}
			}
			JsonObject jsonObject = BridgeTools.UiFindControl(JsonDocument.Parse(json).RootElement);
			if (!jsonObject.ContainsKey("bounds"))
			{
				throw new Exception("LocatorEngine: UIA element '" + text2 + "' not found.");
			}
			JsonObject jsonObject2 = jsonObject["bounds"].AsObject();
			return new JsonObject
			{
				["x"] = jsonObject2["x"].GetValue<double>() + jsonObject2["width"].GetValue<double>() / 2.0,
				["y"] = jsonObject2["y"].GetValue<double>() + jsonObject2["height"].GetValue<double>() / 2.0,
				["width"] = jsonObject2["width"].GetValue<double>(),
				["height"] = jsonObject2["height"].GetValue<double>()
			};
		}
		if (text == "ocr")
		{
			string ocrText = locator["text"]?.GetValue<string>();
			if (string.IsNullOrEmpty(ocrText))
			{
				throw new Exception("OCR locator requires 'text' property.");
			}
			
			string json = $"{{\n    \"text\": \"{ocrText}\",\n    \"activeWindowOnly\": false\n}}";
			
			if (targetWindow != null)
			{
				string processName = targetWindow["processName"]?.GetValue<string>();
				if (!string.IsNullOrEmpty(processName))
				{
					json = $"{{\n    \"text\": \"{ocrText}\",\n    \"activeWindowOnly\": false,\n    \"targetWindow\": {{\n        \"processName\": \"{processName}\"\n    }}\n}}";
				}
			}

			JsonObject result = await BridgeTools.FindTextAsync(JsonDocument.Parse(json).RootElement);
			
			if (result["matches"] is not JsonArray matches || matches.Count == 0)
			{
				throw new Exception($"LocatorEngine: OCR text '{ocrText}' not found.");
			}
			
			JsonObject firstMatch = matches[0] as JsonObject;
			JsonObject bounds = firstMatch?["bounds"] as JsonObject;
			if (bounds == null)
			{
				throw new Exception("LocatorEngine: OCR match did not contain bounds.");
			}
			
			var offset = BridgeTools.TargetWindowOffset(result["targetWindow"] as JsonObject, result["captureBounds"] as JsonObject);
			
			double left = bounds["left"].GetValue<double>();
			double top = bounds["top"].GetValue<double>();
			double width = bounds["width"].GetValue<double>();
			double height = bounds["height"].GetValue<double>();

			return new JsonObject
			{
				["x"] = offset.x + left + (width / 2.0),
				["y"] = offset.y + top + (height / 2.0),
				["width"] = width,
				["height"] = height
			};
		}
		throw new Exception("Unknown locator type: " + text);
	}
}
