using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows.Forms;
using SharpGen.Runtime;
using Vortice;
using Vortice.DXGI;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using WinRT;
using Windows.Foundation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace WindowsComputerBridge;

internal static class ScreenCapture
{
	private struct POINT
	{
		public int X;

		public int Y;
	}

	[ComImport]
	[Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IGraphicsCaptureItemInterop
	{
		nint CreateForWindow([In] nint window, [In] ref Guid iid);

		nint CreateForMonitor([In] nint monitor, [In] ref Guid iid);
	}

	[ComImport]
	[Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IDirect3DDxgiInterfaceAccess
	{
		nint GetInterface([In] ref Guid iid);
	}

	public const string Auto = "auto";

	public const string CopyFromScreen = "copy_from_screen";

	public const string DxgiDesktopDuplication = "dxgi_desktop_duplication";

	public const string WindowsGraphicsCapture = "windows_graphics_capture";

	public static ScreenCaptureResult Capture(ActiveWindowInfo? activeWindow, bool preferPrintWindow = true)
	{
		Rectangle rectangle = (((object)activeWindow != null && activeWindow.Rect.Width > 0 && activeWindow.Rect.Height > 0) ? new Rectangle(activeWindow.Rect.Left, activeWindow.Rect.Top, activeWindow.Rect.Width, activeWindow.Rect.Height) : VirtualScreenBounds());
		using Bitmap bitmap = new Bitmap(rectangle.Width, rectangle.Height, PixelFormat.Format32bppArgb);
		string text = "copy_from_screen";
		if (preferPrintWindow && (object)activeWindow != null && activeWindow.Handle != IntPtr.Zero)
		{
			using Graphics graphics = Graphics.FromImage(bitmap);
			nint hdc = graphics.GetHdc();
			try
			{
				if (NativeMethods.PrintWindow(activeWindow.Handle, hdc, 2u))
				{
					text = "print_window";
				}
			}
			finally
			{
				graphics.ReleaseHdc(hdc);
			}
		}
		if (text == "copy_from_screen")
		{
			using Graphics graphics2 = Graphics.FromImage(bitmap);
			graphics2.CopyFromScreen(rectangle.Left, rectangle.Top, 0, 0, rectangle.Size, CopyPixelOperation.SourceCopy);
		}
		string text2 = Path.Combine(RuntimePaths.ScreenshotDir, $"observe_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.png");
		bitmap.Save(text2, ImageFormat.Png);
		FileInfo fileInfo = new FileInfo(text2);
		string fileSha = GetFileSha256(text2);
		return new ScreenCaptureResult(text2, fileSha, fileInfo.Length, new JsonObject
		{
			["left"] = rectangle.Left,
			["top"] = rectangle.Top,
			["width"] = rectangle.Width,
			["height"] = rectangle.Height,
			["method"] = text
		});
	}

	public static CapturePngFrame CapturePngBytes(string backend = "auto", bool allowFallback = true)
	{
		backend = NormalizeBackend(backend);
		Stopwatch sw = Stopwatch.StartNew();
		try
		{
			return backend switch
			{
				"auto" => CaptureAuto(sw, allowFallback), 
				"dxgi_desktop_duplication" => CaptureDxgiOrThrow(sw), 
				"windows_graphics_capture" => CaptureWindowsGraphicsOrThrow(sw), 
				"copy_from_screen" => CaptureCopyFromScreen(sw, fallbackUsed: false), 
				_ => throw new InvalidOperationException("Unsupported capture backend '" + backend + "'."), 
			};
		}
		catch (Exception ex) when (allowFallback && !(backend == "copy_from_screen"))
		{
			AuditLog.Write("capture_backend_fallback", new
			{
				requested_backend = backend,
				fallback_backend = "copy_from_screen",
				error = ex.Message
			});
			return CaptureCopyFromScreen(sw, fallbackUsed: true, backend, ex.Message);
		}
	}

	public static string NormalizeBackend(string? backend)
	{
		string text = (backend ?? "auto").Trim().ToLowerInvariant().Replace("-", "_");
		return text switch
		{
			"" => "auto", 
			"default" => "auto", 
			"auto" => "auto", 
			"gdi" => "copy_from_screen", 
			"copy" => "copy_from_screen", 
			"copyfromscreen" => "copy_from_screen", 
			"copy_from_screen" => "copy_from_screen", 
			"dxgi" => "dxgi_desktop_duplication", 
			"desktop_duplication" => "dxgi_desktop_duplication", 
			"dxgi_desktop_duplication" => "dxgi_desktop_duplication", 
			"wgc" => "windows_graphics_capture", 
			"windows_graphics_capture" => "windows_graphics_capture", 
			_ => text, 
		};
	}

	public static JsonObject BackendsJson()
	{
		JsonObject value = ProbeBackend("dxgi_desktop_duplication");
		JsonObject value2 = ProbeBackend("windows_graphics_capture");
		return new JsonObject
		{
			["default_backend"] = "dxgi_desktop_duplication",
			["fallback_backend"] = "copy_from_screen",
			["backends"] = new JsonArray
			{
				new JsonObject
				{
					["name"] = "copy_from_screen",
					["kind"] = "gdi",
					["available"] = true,
					["implemented"] = true,
					["captures_real_frames"] = true
				},
				value,
				value2
			}
		};
	}

	public static JsonObject OutputsJson()
	{
		JsonArray jsonArray = new JsonArray();
		Screen[] allScreens = Screen.AllScreens;
		foreach (Screen screen in allScreens)
		{
			jsonArray.Add(new JsonObject
			{
				["device_name"] = screen.DeviceName,
				["primary"] = screen.Primary,
				["bounds"] = RectangleJson(screen.Bounds),
				["working_area"] = RectangleJson(screen.WorkingArea)
			});
		}
		JsonArray jsonArray2 = new JsonArray();
		try
		{
			foreach (DxgiOutputTarget item in EnumerateDxgiOutputs())
			{
				using (item)
				{
					jsonArray2.Add(new JsonObject
					{
						["adapter_index"] = item.AdapterIndex,
						["output_index"] = item.OutputIndex,
						["adapter_description"] = item.AdapterDescription,
						["device_name"] = item.DeviceName,
						["desktop_coordinates"] = RawRectJson(item.DesktopCoordinates)
					});
				}
			}
		}
		catch (Exception ex)
		{
			jsonArray2.Add(new JsonObject { ["error"] = ex.Message });
		}
		return new JsonObject
		{
			["virtual_screen"] = RectangleJson(VirtualScreenBounds()),
			["forms_screens"] = jsonArray,
			["dxgi_outputs"] = jsonArray2
		};
	}

	private static JsonObject ProbeBackend(string backend)
	{
		JsonObject jsonObject = new JsonObject
		{
			["name"] = backend,
			["available"] = false,
			["implemented"] = backend == "dxgi_desktop_duplication",
			["captures_real_frames"] = false
		};
		try
		{
			if (backend == "dxgi_desktop_duplication")
			{
				int num = 0;
				foreach (DxgiOutputTarget item in EnumerateDxgiOutputs())
				{
					using (item)
					{
						num++;
					}
				}
				jsonObject["available"] = num > 0;
				jsonObject["captures_real_frames"] = num > 0;
				jsonObject["output_count"] = num;
			}
			else if (backend == "windows_graphics_capture")
			{
				jsonObject["implemented"] = false;
				jsonObject["available"] = (object)Type.GetType("Windows.Graphics.Capture.GraphicsCaptureSession, Windows, ContentType=WindowsRuntime", throwOnError: false) != null;
				jsonObject["reason"] = "WinRT API probe only. Frame capture backend is not implemented yet.";
			}
		}
		catch (Exception ex)
		{
			jsonObject["available"] = false;
			jsonObject["error"] = ex.Message;
		}
		return jsonObject;
	}

	private static JsonObject RectangleJson(Rectangle rectangle)
	{
		return new JsonObject
		{
			["left"] = rectangle.Left,
			["top"] = rectangle.Top,
			["right"] = rectangle.Right,
			["bottom"] = rectangle.Bottom,
			["width"] = rectangle.Width,
			["height"] = rectangle.Height
		};
	}

	private static JsonObject RawRectJson(RawRect rect)
	{
		return new JsonObject
		{
			["left"] = rect.Left,
			["top"] = rect.Top,
			["right"] = rect.Right,
			["bottom"] = rect.Bottom,
			["width"] = rect.Right - rect.Left,
			["height"] = rect.Bottom - rect.Top
		};
	}

	private static IEnumerable<DxgiOutputTarget> EnumerateDxgiOutputs()
	{
		using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
		IDXGIAdapter1 adapter;
		for (uint adapterIndex = 0u; adapterIndex < 16 && !factory.EnumAdapters1(adapterIndex, out adapter).Failure; adapterIndex++)
		{
			string adapterDescription = adapter.Description1.Description;
			int outputCount = 0;
			IDXGIOutput outputOut;
			for (uint outputIndex = 0u; outputIndex < 16 && !adapter.EnumOutputs(outputIndex, out outputOut).Failure; outputIndex++)
			{
				outputCount++;
				OutputDescription description = outputOut.Description;
				IDXGIAdapter1 adapter2 = adapter.QueryInterface<IDXGIAdapter1>();
				yield return checked(new DxgiOutputTarget(adapter2, outputOut, (int)adapterIndex, (int)outputIndex, adapterDescription, description.DeviceName, description.DesktopCoordinates));
			}
			adapter.Dispose();
			adapter = null;
		}
	}

	private static CapturePngFrame CaptureAuto(Stopwatch sw, bool allowFallback)
	{
		try
		{
			return CaptureDxgiOrThrow(sw);
		}
		catch when (allowFallback)
		{
			return CaptureCopyFromScreen(sw, fallbackUsed: true, "auto", "dxgi_desktop_duplication_failed");
		}
	}

	private static CapturePngFrame CaptureCopyFromScreen(Stopwatch sw, bool fallbackUsed, string requestedBackend = "copy_from_screen", string fallbackReason = "")
	{
		Rectangle rectangle = VirtualScreenBounds();
		using Bitmap bitmap = new Bitmap(rectangle.Width, rectangle.Height, PixelFormat.Format32bppArgb);
		using (Graphics graphics = Graphics.FromImage(bitmap))
		{
			graphics.CopyFromScreen(rectangle.Left, rectangle.Top, 0, 0, rectangle.Size, CopyPixelOperation.SourceCopy);
		}
		using MemoryStream memoryStream = new MemoryStream();
		bitmap.Save(memoryStream, ImageFormat.Png);
		sw.Stop();
		return new CapturePngFrame(memoryStream.ToArray(), "copy_from_screen", fallbackUsed, sw.ElapsedMilliseconds, new JsonObject
		{
			["left"] = rectangle.Left,
			["top"] = rectangle.Top,
			["width"] = rectangle.Width,
			["height"] = rectangle.Height,
			["method"] = "copy_from_screen",
			["requested_backend"] = requestedBackend,
			["fallback_reason"] = fallbackReason
		});
	}

	[DllImport("user32.dll")]
	private static extern nint MonitorFromPoint(POINT pt, int flags);

	[DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", CallingConvention = CallingConvention.StdCall)]
	private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string sourceString, int length, out nint hstring);

	[DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", CallingConvention = CallingConvention.StdCall)]
	private static extern int WindowsDeleteString(nint hstring);

	[DllImport("combase.dll", PreserveSig = false)]
	private static extern void RoGetActivationFactory(nint activatableClassId, [In] ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object factory);

	[DllImport("d3d11.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
	private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

	private static CapturePngFrame CaptureWindowsGraphicsOrThrow(Stopwatch sw)
	{
		nint monitor = MonitorFromPoint(new POINT
		{
			X = 0,
			Y = 0
		}, 2);
		WindowsCreateString("Windows.Graphics.Capture.GraphicsCaptureItem", "Windows.Graphics.Capture.GraphicsCaptureItem".Length, out var hstring);
		GraphicsCaptureItem graphicsCaptureItem;
		try
		{
			Guid iid = typeof(IGraphicsCaptureItemInterop).GUID;
			RoGetActivationFactory(hstring, ref iid, out object factory);
			IGraphicsCaptureItemInterop obj = (IGraphicsCaptureItemInterop)factory;
			Guid iid2 = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
			graphicsCaptureItem = GraphicsCaptureItem.FromAbi(obj.CreateForMonitor(monitor, ref iid2));
		}
		finally
		{
			WindowsDeleteString(hstring);
		}
		FeatureLevel[] featureLevels = new FeatureLevel[2]
		{
			FeatureLevel.Level_11_1,
			FeatureLevel.Level_11_0
		};
		D3D11.D3D11CreateDevice((IDXGIAdapter?)null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, featureLevels, out ID3D11Device device, out ID3D11DeviceContext immediateContext).CheckError();
		using IDXGIDevice iDXGIDevice = device.QueryInterface<IDXGIDevice>();
		nint graphicsDevice;
		int num = CreateDirect3D11DeviceFromDXGIDevice(iDXGIDevice.NativePointer, out graphicsDevice);
		if (num != 0)
		{
			throw new COMException("CreateDirect3D11DeviceFromDXGIDevice failed", num);
		}
		IDirect3DDevice device2 = MarshalInterface<IDirect3DDevice>.FromAbi(graphicsDevice);
		Marshal.Release(graphicsDevice);
		using Direct3D11CaptureFramePool direct3D11CaptureFramePool = Direct3D11CaptureFramePool.CreateFreeThreaded(device2, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, graphicsCaptureItem.Size);
		using GraphicsCaptureSession graphicsCaptureSession = direct3D11CaptureFramePool.CreateCaptureSession(graphicsCaptureItem);
		graphicsCaptureSession.IsCursorCaptureEnabled = true;
		TaskCompletionSource<Direct3D11CaptureFrame> tcs = new TaskCompletionSource<Direct3D11CaptureFrame>();
		TypedEventHandler<Direct3D11CaptureFramePool, object> value = delegate(Direct3D11CaptureFramePool s, object e)
		{
			Direct3D11CaptureFrame direct3D11CaptureFrame = s.TryGetNextFrame();
			if (direct3D11CaptureFrame != null)
			{
				tcs.TrySetResult(direct3D11CaptureFrame);
			}
		};
		direct3D11CaptureFramePool.FrameArrived += value;
		graphicsCaptureSession.StartCapture();
		try
		{
			if (!tcs.Task.Wait(1000))
			{
				throw new TimeoutException("WGC FrameArrived timeout.");
			}
			Direct3D11CaptureFrame result = tcs.Task.Result;
			try
			{
				IDirect3DDxgiInterfaceAccess obj2 = (Marshal.GetObjectForIUnknown(((IWinRTObject)result.Surface).NativeObject.ThisPtr) as IDirect3DDxgiInterfaceAccess) ?? throw new InvalidCastException("Failed to cast surface to IDirect3DDxgiInterfaceAccess");
				Guid iid3 = typeof(ID3D11Texture2D).GUID;
				using ID3D11Texture2D iD3D11Texture2D = new ID3D11Texture2D(obj2.GetInterface(ref iid3));
				Texture2DDescription description = iD3D11Texture2D.Description;
				Texture2DDescription description2 = description;
				description2.BindFlags = BindFlags.None;
				description2.CPUAccessFlags = CpuAccessFlags.Read;
				description2.Usage = ResourceUsage.Staging;
				description2.MiscFlags = ResourceOptionFlags.None;
				using ID3D11Texture2D iD3D11Texture2D2 = device.CreateTexture2D(in description2);
				immediateContext.CopyResource(iD3D11Texture2D2, iD3D11Texture2D);
				MappedSubresource mappedSubresource = immediateContext.Map(iD3D11Texture2D2, 0u);
				try
				{
					int num2;
					int num3;
					checked
					{
						num2 = (int)description.Width;
						num3 = (int)description.Height;
					}
					using Bitmap bitmap = new Bitmap(num2, num3, PixelFormat.Format32bppArgb);
					Rectangle rect = new Rectangle(0, 0, num2, num3);
					BitmapData bitmapData = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
					try
					{
						int num4 = num2 * 4;
						byte[] array = new byte[num4];
						for (int num5 = 0; num5 < num3; num5++)
						{
							Marshal.Copy(IntPtr.Add(mappedSubresource.DataPointer, (int)(num5 * mappedSubresource.RowPitch)), array, 0, num4);
							Marshal.Copy(array, 0, IntPtr.Add(bitmapData.Scan0, num5 * bitmapData.Stride), num4);
						}
					}
					finally
					{
						bitmap.UnlockBits(bitmapData);
					}
					using MemoryStream memoryStream = new MemoryStream();
					bitmap.Save(memoryStream, ImageFormat.Png);
					return new CapturePngFrame(memoryStream.ToArray(), BoundsJson: new JsonObject
					{
						["left"] = 0,
						["top"] = 0,
						["width"] = num2,
						["height"] = num3,
						["right"] = num2,
						["bottom"] = num3
					}, Backend: "windows_graphics_capture", FallbackUsed: false, LatencyMs: sw.ElapsedMilliseconds);
				}
				finally
				{
					immediateContext.Unmap(iD3D11Texture2D2, 0u);
				}
			}
			finally
			{
				result.Dispose();
			}
		}
		finally
		{
			direct3D11CaptureFramePool.FrameArrived -= value;
			graphicsCaptureSession.Dispose();
			direct3D11CaptureFramePool.Dispose();
			device.Dispose();
			immediateContext.Dispose();
		}
	}

	private static CapturePngFrame CaptureDxgiOrThrow(Stopwatch sw)
	{
		Exception ex = null;
		CapturePngFrame capturePngFrame = null;
		int num = 0;
		bool value = default(bool);
		foreach (DxgiOutputTarget item in EnumerateDxgiOutputs())
		{
			using (item)
			{
				num++;
				ID3D11Device device = null;
				ID3D11DeviceContext immediateContext = null;
				try
				{
					FeatureLevel[] featureLevels = new FeatureLevel[4]
					{
						FeatureLevel.Level_11_1,
						FeatureLevel.Level_11_0,
						FeatureLevel.Level_10_1,
						FeatureLevel.Level_10_0
					};
					D3D11.D3D11CreateDevice((IDXGIAdapter?)item.Adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, featureLevels, out device, out immediateContext).CheckError();
					CapturePngFrame capturePngFrame2 = CaptureDxgiOutputOrThrow(device, immediateContext, item, sw);
					if (capturePngFrame2.BoundsJson.TryGetPropertyValue("non_blank", out JsonNode jsonNode) && jsonNode is JsonValue jsonValue && jsonValue.TryGetValue<bool>(out value) && value)
					{
						return capturePngFrame2;
					}
					if ((object)capturePngFrame == null)
					{
						capturePngFrame = capturePngFrame2;
					}
				}
				catch (Exception ex2)
				{
					ex = ex2;
				}
				finally
				{
					immediateContext?.Dispose();
					device?.Dispose();
				}
			}
		}
		if ((object)capturePngFrame != null)
		{
			throw new InvalidOperationException($"DXGI captured only blank frames across {num} enumerated outputs. First blank metadata: {capturePngFrame.BoundsJson.ToJsonString(ProgramJson.Options)}");
		}
		throw new InvalidOperationException($"DXGI could not capture any output. Attempted={num}. Last error: {ex?.Message ?? "none"}");
	}

	private static CapturePngFrame CaptureDxgiOutputOrThrow(ID3D11Device device, ID3D11DeviceContext context, DxgiOutputTarget target, Stopwatch sw)
	{
		IDXGIOutput1 iDXGIOutput = null;
		IDXGIOutputDuplication iDXGIOutputDuplication = null;
		try
		{
			IDXGIOutput output = target.Output;
			iDXGIOutput = output.QueryInterface<IDXGIOutput1>();
			RawRect desktopCoordinates = output.Description.DesktopCoordinates;
			iDXGIOutputDuplication = iDXGIOutput.DuplicateOutput(device);
			CapturePngFrame capturePngFrame = null;
			for (int i = 0; i < 10; i++)
			{
				IDXGIResource desktopResource = null;
				try
				{
					OutduplFrameInfo frameInfo;
					Result result = iDXGIOutputDuplication.AcquireNextFrame(250u, out frameInfo, out desktopResource);
					if (!result.Failure)
					{
						goto IL_006a;
					}
					if (result.Code == Vortice.DXGI.ResultCode.WaitTimeout.Code)
					{
						continue;
					}
					result.CheckError();
					goto IL_006a;
					IL_006a:
					using ID3D11Texture2D iD3D11Texture2D = desktopResource.QueryInterface<ID3D11Texture2D>();
					Texture2DDescription description = iD3D11Texture2D.Description;
					int width = desktopCoordinates.Right - desktopCoordinates.Left;
					int height = desktopCoordinates.Bottom - desktopCoordinates.Top;
					string mapDesktopSurfaceError = null;
					checked
					{
						try
						{
							DataRectangle dataRectangle = iDXGIOutputDuplication.MapDesktopSurface();
							try
							{
								CapturePngFrame capturePngFrame2 = BuildDxgiFrameFromBgraPointer(dataRectangle.DataPointer, (int)dataRectangle.Pitch, width, height, description.Format, desktopCoordinates, target, sw, "map_desktop_surface", mapDesktopSurfaceError);
								if (IsNonBlank(capturePngFrame2))
								{
									return capturePngFrame2;
								}
								capturePngFrame = capturePngFrame2;
							}
							finally
							{
								iDXGIOutputDuplication.UnMapDesktopSurface().CheckError();
							}
						}
						catch (Exception ex)
						{
							mapDesktopSurfaceError = ex.Message;
						}
						Texture2DDescription description2 = description;
						description2.BindFlags = BindFlags.None;
						description2.CPUAccessFlags = CpuAccessFlags.Read;
						description2.Usage = ResourceUsage.Staging;
						description2.MiscFlags = ResourceOptionFlags.None;
						using ID3D11Texture2D iD3D11Texture2D2 = device.CreateTexture2D(in description2);
						context.CopyResource(iD3D11Texture2D2, iD3D11Texture2D);
						MappedSubresource mappedSubresource = context.Map(iD3D11Texture2D2, 0u);
						try
						{
							int width2 = (int)description.Width;
							int height2 = (int)description.Height;
							CapturePngFrame capturePngFrame3 = BuildDxgiFrameFromBgraPointer(mappedSubresource.DataPointer, (int)mappedSubresource.RowPitch, width2, height2, description.Format, desktopCoordinates, target, sw, "copy_resource_staging", mapDesktopSurfaceError);
							if (IsNonBlank(capturePngFrame3))
							{
								return capturePngFrame3;
							}
							capturePngFrame = capturePngFrame3;
						}
						finally
						{
							context.Unmap(iD3D11Texture2D2, 0u);
						}
					}
				}
				finally
				{
					desktopResource?.Dispose();
					try
					{
						iDXGIOutputDuplication.ReleaseFrame();
					}
					catch
					{
					}
				}
			}
			return capturePngFrame ?? throw new InvalidOperationException("DXGI acquired 0 frames.");
		}
		finally
		{
			iDXGIOutputDuplication?.Dispose();
			iDXGIOutput?.Dispose();
		}
	}

	private static bool IsNonBlank(CapturePngFrame frame)
	{
		JsonNode jsonNode;
		bool value = default(bool);
		return frame.BoundsJson.TryGetPropertyValue("non_blank", out jsonNode) && jsonNode is JsonValue jsonValue && jsonValue.TryGetValue<bool>(out value) && value;
	}

	private static CapturePngFrame BuildDxgiFrameFromBgraPointer(nint sourcePointer, int sourcePitch, int width, int height, Format format, RawRect outputRect, DxgiOutputTarget target, Stopwatch sw, string capturePath, string? mapDesktopSurfaceError)
	{
		using Bitmap bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
		Rectangle rect = new Rectangle(0, 0, width, height);
		BitmapData bitmapData = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
		DxgiFrameStats dxgiFrameStats;
		try
		{
			int num = DxgiBytesPerPixel(format);
			int num2 = width * num;
			byte[] array = new byte[num2];
			byte[] array2 = new byte[width * 4];
			long num3 = 0L;
			byte b = byte.MaxValue;
			byte b2 = 0;
			for (int i = 0; i < height; i++)
			{
				Marshal.Copy(IntPtr.Add(sourcePointer, i * sourcePitch), array, 0, num2);
				for (int j = 0; j < width; j++)
				{
					int offset = j * num;
					int num4 = j * 4;
					(byte R, byte G, byte B) tuple = DecodeDxgiPixel(array, offset, format);
					byte item = tuple.R;
					byte item2 = tuple.G;
					byte item3 = tuple.B;
					num3 += item3 + item2 + item;
					b = Math.Min(b, Math.Min(item3, Math.Min(item2, item)));
					b2 = Math.Max(b2, Math.Max(item3, Math.Max(item2, item)));
					array2[num4] = item3;
					array2[num4 + 1] = item2;
					array2[num4 + 2] = item;
					array2[num4 + 3] = byte.MaxValue;
				}
				Marshal.Copy(array2, 0, IntPtr.Add(bitmapData.Scan0, i * bitmapData.Stride), array2.Length);
			}
			double num5 = (double)num3 / (double)(width * height * 3);
			int num6 = b2 - b;
			dxgiFrameStats = new DxgiFrameStats(num6 > 8 && num5 > 5.0, num5, b, b2, num6);
		}
		finally
		{
			bitmap.UnlockBits(bitmapData);
		}
		using MemoryStream memoryStream = new MemoryStream();
		bitmap.Save(memoryStream, ImageFormat.Png);
		sw.Stop();
		return new CapturePngFrame(memoryStream.ToArray(), "dxgi_desktop_duplication", FallbackUsed: false, sw.ElapsedMilliseconds, new JsonObject
		{
			["left"] = outputRect.Left,
			["top"] = outputRect.Top,
			["width"] = width,
			["height"] = height,
			["right"] = outputRect.Right,
			["bottom"] = outputRect.Bottom,
			["method"] = "dxgi_desktop_duplication",
			["capture_path"] = capturePath,
			["dxgi_format"] = format.ToString(),
			["adapter_index"] = target.AdapterIndex,
			["output_index"] = target.OutputIndex,
			["adapter_description"] = target.AdapterDescription,
			["device_name"] = target.DeviceName,
			["desktop_duplication"] = true,
			["non_blank"] = dxgiFrameStats.NonBlank,
			["mean_rgb"] = dxgiFrameStats.MeanRgb,
			["min_rgb"] = dxgiFrameStats.MinRgb,
			["max_rgb"] = dxgiFrameStats.MaxRgb,
			["color_delta"] = dxgiFrameStats.ColorDelta,
			["map_desktop_surface_error"] = mapDesktopSurfaceError
		});
	}

	private static int DxgiBytesPerPixel(Format format)
	{
		return format switch
		{
			Format.R16G16B16A16_Float => 8, 
			Format.R16G16B16A16_UNorm => 8, 
			_ => 4, 
		};
	}

	private static (byte R, byte G, byte B) DecodeDxgiPixel(byte[] row, int offset, Format format)
	{
		switch (format)
		{
		case Format.R8G8B8A8_UNorm:
		case Format.R8G8B8A8_UNorm_SRgb:
			return (R: row[offset], G: row[offset + 1], B: row[offset + 2]);
		case Format.R10G10B10A2_UNorm:
		{
			uint num = BitConverter.ToUInt32(row, offset);
			byte item7 = (byte)((num & 0x3FF) * 255 / 1023);
			byte item8 = (byte)(((num >> 10) & 0x3FF) * 255 / 1023);
			byte item9 = (byte)(((num >> 20) & 0x3FF) * 255 / 1023);
			return (R: item7, G: item8, B: item9);
		}
		case Format.R16G16B16A16_UNorm:
		{
			byte item4 = (byte)(BitConverter.ToUInt16(row, offset) / 257);
			byte item5 = (byte)(BitConverter.ToUInt16(row, offset + 2) / 257);
			byte item6 = (byte)(BitConverter.ToUInt16(row, offset + 4) / 257);
			return (R: item4, G: item5, B: item6);
		}
		case Format.R16G16B16A16_Float:
		{
			byte item = Float16ToByte(BitConverter.ToUInt16(row, offset));
			byte item2 = Float16ToByte(BitConverter.ToUInt16(row, offset + 2));
			byte item3 = Float16ToByte(BitConverter.ToUInt16(row, offset + 4));
			return (R: item, G: item2, B: item3);
		}
		default:
			return (R: row[offset + 2], G: row[offset + 1], B: row[offset]);
		}
	}

	private static byte Float16ToByte(ushort value)
	{
		return (byte)Math.Round(Math.Clamp((float)BitConverter.UInt16BitsToHalf(value), 0f, 1f) * 255f);
	}

	private static Rectangle VirtualScreenBounds()
	{
		int left = SystemInformation.VirtualScreen.Left;
		int top = SystemInformation.VirtualScreen.Top;
		int width = SystemInformation.VirtualScreen.Width;
		int height = SystemInformation.VirtualScreen.Height;
		return new Rectangle(left, top, width, height);
	}

	private static string GetFileSha256(string path)
	{
		using FileStream source = File.OpenRead(path);
		return Convert.ToHexString(SHA256.HashData(source));
	}
}
