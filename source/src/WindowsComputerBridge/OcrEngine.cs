using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace WindowsComputerBridge;

internal static class OcrEngine
{
	public static async Task<JsonObject> ReadScreenAsync(ActiveWindowInfo? targetWindow, string language, bool includeWords, int pageSegMode = 6)
	{
		ScreenCaptureResult capture = ScreenCapture.Capture(targetWindow, preferPrintWindow: false);
		
		OcrResult ocrResult = await RunWinRtOcrAsync(capture.Path, language);
		string text = ocrResult?.Text ?? "";
		
		JsonObject payload = new JsonObject
		{
			["text"] = text.Trim(),
			["textLength"] = text.Trim().Length,
			["language"] = language,
			["pageSegMode"] = pageSegMode,
			["targetWindow"] = DesktopState.ActiveWindowJson(targetWindow),
			["captureBounds"] = capture.BoundsJson.DeepClone(),
			["screenshotPath"] = capture.Path,
			["screenshotSha256"] = capture.Sha256,
			["screenshotBytes"] = capture.Bytes
		};
		if (includeWords && ocrResult != null)
		{
			JsonArray wordsArray = new JsonArray();
			JsonArray linesArray = new JsonArray();
			foreach (var line in ocrResult.Lines)
			{
				JsonArray lineWordsArray = new JsonArray();
				foreach (var word in line.Words)
				{
					JsonObject wordObject = new JsonObject
					{
						["text"] = word.Text,
						["confidence"] = 100.0, // WinRT OCR does not expose confidence natively
						["source"] = "word",
						["bounds"] = new JsonObject
						{
							["left"] = (int)word.BoundingRect.Left,
							["top"] = (int)word.BoundingRect.Top,
							["width"] = (int)word.BoundingRect.Width,
							["height"] = (int)word.BoundingRect.Height
						}
					};
					wordsArray.Add(wordObject.DeepClone());
					lineWordsArray.Add(wordObject);
				}
				if (line.Words.Count > 0)
				{
					double left = line.Words.Min(w => w.BoundingRect.Left);
					double top = line.Words.Min(w => w.BoundingRect.Top);
					double right = line.Words.Max(w => w.BoundingRect.Right);
					double bottom = line.Words.Max(w => w.BoundingRect.Bottom);
					linesArray.Add(new JsonObject
					{
						["text"] = line.Text,
						["confidence"] = 100.0,
						["source"] = "line",
						["bounds"] = new JsonObject
						{
							["left"] = (int)Math.Floor(left),
							["top"] = (int)Math.Floor(top),
							["width"] = Math.Max(1, (int)Math.Ceiling(right - left)),
							["height"] = Math.Max(1, (int)Math.Ceiling(bottom - top))
						},
						["words"] = lineWordsArray
					});
				}
			}
			payload["words"] = wordsArray;
			payload["lines"] = linesArray;
		}
		return payload;
	}

	public static async Task<JsonObject> FindTextAsync(string query, ActiveWindowInfo? targetWindow, string language)
	{
		JsonObject jsonObject = await ReadScreenAsync(targetWindow, language, includeWords: true);
		string text = jsonObject["text"]?.GetValue<string>() ?? "";
		JsonArray jsonArray = new JsonArray();
		string value = query.Trim();
		if (jsonObject["words"] is JsonArray jsonArray2)
		{
			foreach (JsonNode item in jsonArray2)
			{
				string text2 = item?["text"]?.GetValue<string>() ?? "";
				if (!string.IsNullOrWhiteSpace(text2) && TextMatches(text2, value))
				{
					JsonObject match = (item.DeepClone() as JsonObject) ?? new JsonObject();
					match["matchedText"] = text2;
					match["matchKind"] = "word";
					jsonArray.Add(match);
				}
			}
		}
		if (jsonObject["lines"] is JsonArray jsonArray3)
		{
			foreach (JsonNode item in jsonArray3)
			{
				string text2 = item?["text"]?.GetValue<string>() ?? "";
				if (!string.IsNullOrWhiteSpace(text2) && TextMatches(text2, value))
				{
					JsonObject match = (item.DeepClone() as JsonObject) ?? new JsonObject();
					match["matchedText"] = text2;
					match["matchKind"] = "line";
					jsonArray.Add(match);
				}
			}
		}
		return new JsonObject
		{
			["found"] = TextMatches(text, query) || jsonArray.Count > 0,
			["query"] = query,
			["text"] = text,
			["matchCount"] = jsonArray.Count,
			["matches"] = jsonArray,
			["targetWindow"] = jsonObject["targetWindow"]?.DeepClone(),
			["captureBounds"] = jsonObject["captureBounds"]?.DeepClone(),
			["screenshotPath"] = jsonObject["screenshotPath"]?.DeepClone(),
			["screenshotSha256"] = jsonObject["screenshotSha256"]?.DeepClone()
		};
	}

	private static bool TextMatches(string haystack, string needle)
	{
		if (string.IsNullOrWhiteSpace(haystack) || string.IsNullOrWhiteSpace(needle))
		{
			return false;
		}
		if (haystack.Contains(needle, StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		string compactHaystack = CompactSearchText(haystack);
		string compactNeedle = CompactSearchText(needle);
		return compactNeedle.Length > 0 && compactHaystack.Contains(compactNeedle, StringComparison.OrdinalIgnoreCase);
	}

	private static string CompactSearchText(string value)
	{
		return new string(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
	}

	private static async Task<OcrResult> RunWinRtOcrAsync(string imagePath, string languageCode)
	{
		if (!File.Exists(imagePath))
		{
			throw new McpException(-32200, $"Image not found at {imagePath}");
		}
		
		Windows.Media.Ocr.OcrEngine engine;
		if (string.IsNullOrWhiteSpace(languageCode) || languageCode.StartsWith("eng"))
		{
			engine = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
		}
		else
		{
			Language lang = new Language(languageCode);
			if (Windows.Media.Ocr.OcrEngine.IsLanguageSupported(lang))
			{
				engine = Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(lang);
			}
			else
			{
				engine = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
			}
		}
		
		if (engine == null)
		{
			throw new McpException(-32201, "Failed to initialize Windows OCR Engine. Language may not be supported or OCR pack is missing.");
		}

		StorageFile file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(imagePath));
		using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
		BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
		using SoftwareBitmap softwareBitmap = await decoder.GetSoftwareBitmapAsync();
		
		return await engine.RecognizeAsync(softwareBitmap);
	}

	public static async Task<OcrResult> RunWinRtOcrFromBytesAsync(byte[] pngBytes, string languageCode)
	{
		Windows.Media.Ocr.OcrEngine engine;
		if (string.IsNullOrWhiteSpace(languageCode) || languageCode.StartsWith("eng"))
		{
			engine = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
		}
		else
		{
			Language lang = new Language(languageCode);
			if (Windows.Media.Ocr.OcrEngine.IsLanguageSupported(lang))
			{
				engine = Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(lang);
			}
			else
			{
				engine = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
			}
		}
		
		if (engine == null)
		{
			throw new McpException(-32201, "Failed to initialize Windows OCR Engine.");
		}

		using InMemoryRandomAccessStream stream = new InMemoryRandomAccessStream();
		using (DataWriter writer = new DataWriter(stream.GetOutputStreamAt(0)))
		{
			writer.WriteBytes(pngBytes);
			await writer.StoreAsync();
		}

		BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
		using SoftwareBitmap softwareBitmap = await decoder.GetSoftwareBitmapAsync();
		
		return await engine.RecognizeAsync(softwareBitmap);
	}
}
