using Hexa.NET.ImGui;
using Hexa.NET.ImGui.Backends.D3D11;
using Hexa.NET.ImGui.Backends.Win32;
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    static nint _d11Device;
    static nint _d11Context;
    static nint _d11Rtv;
    static bool _d11RenderLogged;

    static readonly Guid Iid_ID3D11Device = new("db6f6ddb-ac77-4e88-8253-819df9bbf140");
    static readonly Guid Iid_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    static bool InitD3D11(nint swapChain)
    {
        Guid iid = Iid_ID3D11Device;
        nint dev;
        int hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)Vtbl(swapChain, 7))(swapChain, (nint)(&iid), (nint)(&dev));
        if (hr != 0 || dev == 0)
        {
            Log.Write($"d3d11 GetDevice failed hr=0x{hr:X8}");
            return false;
        }
        _d11Device = dev;
        nint ctx;
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)Vtbl(_d11Device, 40))(_d11Device, (nint)(&ctx));
        if (ctx == 0)
        {
            Log.Write("d3d11 GetImmediateContext null");
            return false;
        }
        _d11Context = ctx;
        return true;
    }

    static bool EnsureD11Rtv(nint swapChain)
    {
        if (_d11Rtv != 0)
        {
            return true;
        }
        Guid iid = Iid_ID3D11Texture2D;
        nint backbuf;
        int hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Vtbl(swapChain, 9))(swapChain, 0, (nint)(&iid), (nint)(&backbuf));
        if (hr != 0 || backbuf == 0)
        {
            Log.Write($"d3d11 GetBuffer failed hr=0x{hr:X8}");
            return false;
        }
        nint rtv;
        hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint, nint, int>)Vtbl(_d11Device, 9))(_d11Device, backbuf, 0, (nint)(&rtv));
        Release(backbuf);
        if (hr != 0 || rtv == 0)
        {
            Log.Write($"d3d11 CreateRenderTargetView failed hr=0x{hr:X8}");
            return false;
        }
        _d11Rtv = rtv;
        return true;
    }

    static void ReleaseD11Rtv()
    {
        if (_d11Rtv != 0)
        {
            Release(_d11Rtv);
            _d11Rtv = 0;
        }
    }

    static void InitImGui11(nint swapChain)
    {
        Log.Write("d3d11: init begin");
        DXGI_SWAP_CHAIN_DESC scd;
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(swapChain, 12))(swapChain, (nint)(&scd));
        _hwnd = scd.OutputWindow;
        Log.Write($"d3d11: hwnd=0x{_hwnd:X}");

        if (!InitD3D11(swapChain))
        {
            _imguiFailed = true;
            return;
        }
        Log.Write($"d3d11: device=0x{_d11Device:X} ctx=0x{_d11Context:X}");

        if (!SrReadable(_d11Device, 8) || !SrReadable(*(nint*)_d11Device, 8) || !SrReadable(_d11Context, 8) || !SrReadable(*(nint*)_d11Context, 8))
        {
            Log.Write("d3d11: device/ctx vtable not readable, aborting");
            _imguiFailed = true;
            return;
        }

        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);
        _ctxReady = true;

        var io = ImGui.GetIO();
        io.ConfigFlags |= ImGuiConfigFlags.NoMouseCursorChange;

        LoadImGuiFonts(io);
        Log.Write("d3d11: fonts loaded, win32 init");

        ImGuiImplWin32.SetCurrentContext(ctx);
        ImGuiImplWin32.Init((void*)_hwnd);
        Log.Write("d3d11: win32 ok, backend init");

        ImGuiImplD3D11.SetCurrentContext(ctx);
        if (!ImGuiImplD3D11.Init((ID3D11Device*)_d11Device, (ID3D11DeviceContext*)_d11Context))
        {
            Log.Write("ImGuiImplD3D11.Init returned false");
            _imguiFailed = true;
            return;
        }
        Log.Write("d3d11: backend ok, hooking wndproc");

        _originalWndProc = SetWindowLongPtrW(_hwnd, -4, (nint)(delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint>)&WndProcHook);

        LoadSettings();
        StartMicWatch();
        StartCapture();
        StartNet();

        Log.Write("imgui backends initialized (d3d11)");
    }

    static void RenderOverlay11(nint swapChain)
    {
        if (!_imguiInit)
        {
            _imguiInit = true;
            try
            {
                InitImGui11(swapChain);
            }
            catch (Exception ex)
            {
                Log.Write("imgui11 init error: " + ex);
                _imguiFailed = true;
            }
        }
        if (_imguiFailed || _ejected)
        {
            return;
        }

        bool showHud = ShouldShowHud();
        if (!_menuOpen && !showHud)
        {
            return;
        }
        if (_reblur)
        {
            _reblur = false;
            SendBlur();
        }
        if (!EnsureD11Rtv(swapChain))
        {
            return;
        }

        ImGuiImplD3D11.NewFrame();
        ImGuiImplWin32.NewFrame();
        ComposeUi();

        nint rtv = _d11Rtv;
        ((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, void>)Vtbl(_d11Context, 33))(_d11Context, 1, (nint)(&rtv), 0);
        ImGuiImplD3D11.RenderDrawData(ImGui.GetDrawData());

        if (!_d11RenderLogged)
        {
            _d11RenderLogged = true;
            Log.Write("d3d11: first frame rendered");
        }
    }
}
