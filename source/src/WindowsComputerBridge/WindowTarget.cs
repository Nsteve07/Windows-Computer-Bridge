namespace WindowsComputerBridge;

internal sealed record WindowTarget(long? Handle, string ProcessName, string TitleContains, string Name, string Path, string Arguments);
