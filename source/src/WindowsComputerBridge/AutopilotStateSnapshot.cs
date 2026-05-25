using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal sealed record AutopilotStateSnapshot(string CapturedUtc, ActiveWindowInfo? ActiveWindow, ActiveWindowInfo? TargetWindow, string ScreenshotPath, string ScreenshotSha256, JsonObject Evidence);
