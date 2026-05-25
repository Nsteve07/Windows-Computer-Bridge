namespace WindowsComputerBridge;

internal sealed record DxgiFrameStats(bool NonBlank, double MeanRgb, byte MinRgb, byte MaxRgb, int ColorDelta);
