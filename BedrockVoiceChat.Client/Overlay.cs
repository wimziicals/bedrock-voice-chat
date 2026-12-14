using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    static delegate* unmanaged[Stdcall]<nint, uint, uint, int> _originalPresent;
    static volatile bool _logged;
    static int _renderer;

    public static void Start()
    {
        try
        {
            EnsurePayload();
            try { StartNet(); } catch (Exception nex) { Log.Write("StartNet failed: " + nex); }
            try { StartLoopback(); } catch (Exception lex) { Log.Write("StartLoopback failed: " + lex); }
            SmokeTestImGui();
            Install();
        }
        catch (Exception ex) {
            Log.Write("Overlay.Start failed: " + ex);
        }
    }

    static void Install()
    {
        nint hwnd = CreateWindowExW(0, "STATIC", "vm_dummy", 0, 0, 0, 100, 100, 0, 0, 0, 0);

        if (hwnd == 0) { Log.Write("CreateWindow failed"); return; }

        var desc = new DXGI_SWAP_CHAIN_DESC
        {
            BufferDesc = new DXGI_MODE_DESC { Width = 100, Height = 100, Format = 28},
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            BufferUsage = 0x20,
            BufferCount = 1,
            OutputWindow = hwnd,
            Windowed = 1,
            SwapEffect = 0,
        };

        int hr = D3D11CreateDeviceAndSwapChain(0, 1, 0, 0, null, 0, 7, ref desc, out nint swapChain, out nint device, out _, out nint ctx);

        if (hr != 0 || swapChain == 0)
        {
            Log.Write($"D3D11CreateDeviceAndSwapChain failed hr=0x{hr:X8}");

            DestroyWindow(hwnd);
            return;
        }

        nint vtable = *(nint*)swapChain;
        nint presentSlot = vtable + 8 * nint.Size;

        _originalPresent = (delegate* unmanaged[Stdcall]<nint, uint, uint, int>)(*(nint*)presentSlot);

        nint detour = (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, int>)&PresentHook;

        if (Patch(presentSlot, detour))
        {
            Log.Write($"Present hooked (original=0x{(nint)_originalPresent:X})");
        }
        else
        {
            Log.Write("VirtualProtect failed");
        }

        nint resizeSlot = vtable + 13 * nint.Size;
        _originalResize = (delegate* unmanaged[Stdcall]<nint, uint, uint, uint, int, uint, int>)(*(nint*)resizeSlot);
        nint resizeDetour = (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, uint, int, uint, int>)&ResizeBuffersHook;
        if (Patch(resizeSlot, resizeDetour))
        {
            Log.Write("ResizeBuffers hooked");
        }

        Guid iidSc3 = new("94D99BDB-F1F8-4AB0-B236-7DA0170EDAB1");
        var qiFn = (delegate* unmanaged[Stdcall]<nint, nint, nint, int>)(*(nint*)vtable);
        nint sc3;
        if (qiFn(swapChain, (nint)(&iidSc3), (nint)(&sc3)) == 0 && sc3 != 0)
        {
            Release(sc3);
            nint resize1Slot = vtable + 39 * nint.Size;
            _originalResize1 = (delegate* unmanaged[Stdcall]<nint, uint, uint, uint, int, uint, nint, nint, int>)(*(nint*)resize1Slot);
            nint resize1Detour = (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, uint, int, uint, nint, nint, int>)&ResizeBuffers1Hook;
            if (Patch(resize1Slot, resize1Detour))
            {
                Log.Write("ResizeBuffers1 hooked");
            }
        }
        else
        {
            Log.Write("swapchain3 QI failed; ResizeBuffers1 not hooked");
        }

        HookCommandQueue();

        Release(swapChain);
        Release(device);

        if (ctx != 0) Release(ctx);

        DestroyWindow(hwnd);
    }

    static bool Patch(nint slot, nint value)
    {
        if (!VirtualProtect(slot, (nuint)nint.Size, 0x40, out uint old))
        {
            return false;
        }

        *(nint*)slot = value;

        VirtualProtect(slot, (nuint)nint.Size, old, out _);
        return true;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int PresentHook(nint swapChain, uint syncInterval, uint flags)
    {
        if (!_logged)
        {
            _logged = true;
            try
            {
                string r = DetectRenderer(swapChain);
                _renderer = r == "D3D11" ? 11 : (r == "D3D12" ? 12 : 0);
                Log.Write("Present fired. renderer=" + r);
            }
            catch (Exception ex) { Log.Write("present-log error: " + ex); }
        }

        long pt0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_renderer == 11)
        {
            if (!_rtFailed)
            {
                try
                {
                    RenderOverlay11(swapChain);
                }
                catch (Exception ex)
                {
                    Log.Write("render11 error: " + ex);
                    _rtFailed = true;
                }
            }
        }
        else if (CommandQueue != 0 && !_rtFailed)
        {
            try {
                RenderOverlay(swapChain);
            }
            catch (Exception ex) {
                Log.Write("render error: " + ex);

                _rtFailed = true;
            }
        }

        long pt1 = System.Diagnostics.Stopwatch.GetTimestamp();
        SampleSelfReport();
        PerfFrame(pt0, pt1, System.Diagnostics.Stopwatch.GetTimestamp());

        return _originalPresent(swapChain, syncInterval, flags);
    }

    static string DetectRenderer(nint swapChain)
    {
        nint vtable = *(nint*)swapChain;
        var getDevice = (delegate* unmanaged[Stdcall]<nint, nint, nint, int>)(*(nint*)(vtable + 7 * nint.Size));
        Guid d3d12 = new("189819F1-1DB6-4B57-BE54-1821339B85F7");
        nint dev;

        if (getDevice(swapChain, (nint)(&d3d12), (nint)(&dev)) == 0 && dev != 0) {
            Release(dev); return "D3D12";
        }

        Guid d3d11 = new("db6f6ddb-ac77-4e88-8253-819df9bbf140");

        if (getDevice(swapChain, (nint)(&d3d11), (nint)(&dev)) == 0 && dev != 0) {
            Release(dev); return "D3D11";
        }

        return "unknown";
    }

    static void Release(nint com)
    {
        nint vtable = *(nint*)com;

        ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint*)(vtable + 2 * nint.Size)))(com);
    }

    [StructLayout(LayoutKind.Sequential)] struct DXGI_RATIONAL { public uint Numerator, Denominator; }
    [StructLayout(LayoutKind.Sequential)] struct DXGI_SAMPLE_DESC { public uint Count, Quality; }
    [StructLayout(LayoutKind.Sequential)]
    struct DXGI_MODE_DESC { public uint Width, Height; public DXGI_RATIONAL RefreshRate; public int Format, ScanlineOrdering, Scaling; }
    [StructLayout(LayoutKind.Sequential)]
    struct DXGI_SWAP_CHAIN_DESC
    {
        public DXGI_MODE_DESC BufferDesc;
        public DXGI_SAMPLE_DESC SampleDesc;
        public uint BufferUsage, BufferCount;
        public nint OutputWindow;
        public int Windowed, SwapEffect;
        public uint Flags;
    }

    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDeviceAndSwapChain(nint adapter, int driverType, nint software, uint flags, int* featureLevels, uint numFeatureLevels, uint sdkVersion, ref DXGI_SWAP_CHAIN_DESC desc, out nint swapChain, out nint device, out int featureLevel, out nint context);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool VirtualProtect(nint address, nuint size, uint newProtect, out uint oldProtect);
}