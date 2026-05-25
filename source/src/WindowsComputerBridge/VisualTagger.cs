using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal static class VisualTagger
{
	public static ScreenCaptureResult CaptureWithTags(ActiveWindowInfo? window)
	{
		ScreenCaptureResult screenCaptureResult = ScreenCapture.Capture(window);
		TagStore.Clear();
		List<JsonNode> source = AccessibilityReader.ReadWindow(window, 5, 200);
		using Bitmap bitmap = new Bitmap(screenCaptureResult.Path);
		using Graphics g = Graphics.FromImage(bitmap);
		int num = 1;
		List<Rectangle> list = new List<Rectangle>();
		foreach (JsonObject item in source.OfType<JsonObject>())
		{
			if (IsInteractive(item["controlType"]?.GetValue<string>() ?? "") && item["bounds"] is JsonObject obj)
			{
				Rectangle rect = new Rectangle(NodeInt(obj, "left"), NodeInt(obj, "top"), NodeInt(obj, "width"), NodeInt(obj, "height"));
				JsonObject boundsJson = screenCaptureResult.BoundsJson;
				int num2 = boundsJson["left"]?.GetValue<int>() ?? 0;
				int num3 = boundsJson["top"]?.GetValue<int>() ?? 0;
				int num4 = rect.Left - num2;
				int num5 = rect.Top - num3;
				if (num4 >= 0 && num5 >= 0 && num4 < bitmap.Width && num5 < bitmap.Height && !list.Any((Rectangle r) => r.Contains(rect.Location) || rect.Contains(r.Location)))
				{
					list.Add(rect);
					DrawTag(g, num4, num5, num);
					TagStore.AddTag(num, rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
					num++;
				}
			}
		}
		string text = Path.Combine(RuntimePaths.ScreenshotDir, $"som_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.png");
		bitmap.Save(text, ImageFormat.Png);
		return screenCaptureResult with
		{
			Path = text,
			Sha256 = HashFile(text)
		};
	}

	private static bool IsInteractive(string controlType)
	{
		if (!controlType.Contains("Button") && !controlType.Contains("MenuItem") && !controlType.Contains("ListItem") && !controlType.Contains("Edit"))
		{
			return controlType.Contains("Hyperlink");
		}
		return true;
	}

	private static void DrawTag(Graphics g, int x, int y, int index)
	{
		string text = $"[{index}]";
		Font font = new Font("Arial", 10f, FontStyle.Bold);
		SizeF sizeF = g.MeasureString(text, font);
		Rectangle rect = new Rectangle(x, y, (int)sizeF.Width + 4, (int)sizeF.Height + 2);
		g.FillRectangle(Brushes.Red, rect);
		g.DrawRectangle(Pens.White, rect);
		g.DrawString(text, font, Brushes.White, x + 2, y + 1);
	}

	private static int NodeInt(JsonObject obj, string property)
	{
		if (obj[property] is JsonValue jsonValue && jsonValue.TryGetValue<int>(out var value))
		{
			return value;
		}
		return 0;
	}

	private static string HashFile(string path)
	{
		using FileStream source = File.OpenRead(path);
		return Convert.ToHexString(SHA256.HashData(source));
	}
}
