using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WindowsComputerBridge;

public static class VisualStateCache
{
	private static ulong _lastScreenHash = 0uL;

	private static int _changedRegionsCount = 0;

	private static DateTime _lastCaptureTime = DateTime.MinValue;

	public static (bool HasChanged, int ChangedRegions) CheckDirtyState()
	{
		if ((DateTime.UtcNow - _lastCaptureTime).TotalMilliseconds < 100.0)
		{
			return (HasChanged: _changedRegionsCount > 0, ChangedRegions: _changedRegionsCount);
		}
		using Bitmap bitmap = ScreenCapture();
		if (bitmap == null)
		{
			return (HasChanged: true, ChangedRegions: 1);
		}
		ulong num = ComputeImageHash(bitmap);
		_lastCaptureTime = DateTime.UtcNow;
		if (num != _lastScreenHash)
		{
			_lastScreenHash = num;
			_changedRegionsCount = 1;
			return (HasChanged: true, ChangedRegions: 1);
		}
		_changedRegionsCount = 0;
		return (HasChanged: false, ChangedRegions: 0);
	}

	private static Bitmap? ScreenCapture()
	{
		try
		{
			Rectangle virtualScreen = SystemInformation.VirtualScreen;
			Bitmap bitmap = new Bitmap(virtualScreen.Width, virtualScreen.Height, PixelFormat.Format32bppArgb);
			using Graphics graphics = Graphics.FromImage(bitmap);
			graphics.CopyFromScreen(virtualScreen.Left, virtualScreen.Top, 0, 0, virtualScreen.Size, CopyPixelOperation.SourceCopy);
			return bitmap;
		}
		catch
		{
			return null;
		}
	}

	private static ulong ComputeImageHash(Bitmap bmp)
	{
		Rectangle rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
		BitmapData bitmapData = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
		try
		{
			int num = Math.Abs(bitmapData.Stride) * bmp.Height;
			byte[] array = new byte[num];
			Marshal.Copy(bitmapData.Scan0, array, 0, num);
			ulong num2 = 14695981039346656037uL;
			for (int i = 0; i + 2 < array.Length; i += 64)
			{
				num2 ^= array[i];
				num2 *= 1099511628211L;
				num2 ^= array[i + 1];
				num2 *= 1099511628211L;
				num2 ^= array[i + 2];
				num2 *= 1099511628211L;
			}
			return num2;
		}
		finally
		{
			bmp.UnlockBits(bitmapData);
		}
	}
}
