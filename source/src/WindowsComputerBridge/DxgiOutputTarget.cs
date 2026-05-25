using System;
using Vortice;
using Vortice.DXGI;

namespace WindowsComputerBridge;

internal sealed record DxgiOutputTarget(IDXGIAdapter1 Adapter, IDXGIOutput Output, int AdapterIndex, int OutputIndex, string AdapterDescription, string DeviceName, RawRect DesktopCoordinates) : IDisposable
{
	public void Dispose()
	{
		Output.Dispose();
		Adapter.Dispose();
	}
}
