namespace WindowsComputerBridge;

internal sealed record ActiveWindowInfo(string Title, string ProcessName, int ProcessId, nint Handle, string ClassName, NativeMethods.Rect Rect);
