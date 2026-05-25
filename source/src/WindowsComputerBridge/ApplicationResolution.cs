using System.Text.Json.Nodes;

namespace WindowsComputerBridge;

internal sealed record ApplicationResolution(bool Resolved, string Executable, string ProcessName, string Source, JsonObject Evidence);
