using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal sealed record PopupClassification(bool IsUnexpected, bool IsFatal, string Reason, ActiveWindowInfo? Window, JsonArray ExtractedText, JsonObject Evidence);
