using Hexa.NET.ImGui;
using Hexa.NET.ImGui.Backends.D3D12;
using Hexa.NET.ImGui.Backends.Win32;
using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    const int SrvHeapSize = 64;

    static bool _imguiInit;
    static bool _imguiFailed;
    static bool _ctxReady;
    static nint _srvHeap;
    static nint _hwnd;
    static nint _srvCpuStart;
    static ulong _srvGpuStart;
    static uint _srvIncr;
    static readonly int[] _srvFree = new int[SrvHeapSize];
    static int _srvFreeCount;
    static bool _menuOpen;
    static bool _openedInGame;
    static nint _originalWndProc;
    static RECT _savedClip;
    static bool _hasSavedClip;
    static bool _reblur;

    static void SmokeTestImGui()
    {
        try
        {
            string? dir = AssetRoot();
            if (dir != null)
            {
                SetDllDirectoryW(dir);
                Log.Write("module dir " + dir);
            }
            Log.Write("imgui version " + Marshal.PtrToStringUTF8((nint)ImGui.GetVersion()));
        }
        catch (Exception ex)
        {
            Log.Write("imgui smoke failed: " + ex);
        }
    }

    static void LoadImGuiFonts(ImGuiIOPtr io)
    {
        LoadUiFont(io);
        string? fontDir = AssetRoot();
        if (fontDir == null)
        {
            return;
        }
        string clickPath = Path.Combine(fontDir, "assets", "sounds", "click.wav");
        if (File.Exists(clickPath))
        {
            _clickSound = clickPath;
            Log.Write("click sound ready");
        }
    }

    static void InitImGui(nint swapChain)
    {
        DXGI_SWAP_CHAIN_DESC scd;
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(swapChain, 12))(swapChain, (nint)(&scd));
        _hwnd = scd.OutputWindow;

        var heapDesc = new D3D12_DESCRIPTOR_HEAP_DESC { Type = 0, NumDescriptors = SrvHeapSize, Flags = 1, NodeMask = 0 };
        Guid iidHeap = new("8EFB471D-616C-4F49-90F7-127BB763FA51");
        nint heap;
        if (((delegate* unmanaged[Stdcall]<nint, nint, nint, nint, int>)Vtbl(_device, 14))(_device, (nint)(&heapDesc), (nint)(&iidHeap), (nint)(&heap)) != 0)
        {
            Log.Write("CreateDescriptorHeap (srv) failed");
            _imguiFailed = true;
            return;
        }
        _srvHeap = heap;

        _srvIncr = ((delegate* unmanaged[Stdcall]<nint, int, uint>)Vtbl(_device, 15))(_device, 0);

        D3D12_CPU_DESCRIPTOR_HANDLE cpu;
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)Vtbl(_srvHeap, 9))(_srvHeap, (nint)(&cpu));
        _srvCpuStart = cpu.ptr;

        ulong gpu;
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)Vtbl(_srvHeap, 10))(_srvHeap, (nint)(&gpu));
        _srvGpuStart = gpu;

        for (int i = 0; i < SrvHeapSize; i++)
        {
            _srvFree[i] = SrvHeapSize - 1 - i;
        }
        _srvFreeCount = SrvHeapSize;

        var ctx = ImGui.CreateContext();
        ImGui.SetCurrentContext(ctx);
        _ctxReady = true;

        var io = ImGui.GetIO();
        io.ConfigFlags |= ImGuiConfigFlags.NoMouseCursorChange;

        LoadImGuiFonts(io);

        ImGuiImplWin32.SetCurrentContext(ctx);
        ImGuiImplWin32.Init((void*)_hwnd);

        ImGuiImplD3D12.SetCurrentContext(ctx);
        ImGuiImplDX12InitInfo info = default;
        info.Device = (ID3D12Device*)_device;
        info.CommandQueue = (ID3D12CommandQueue*)CommandQueue;
        info.NumFramesInFlight = (int)_bufferCount;
        info.RTVFormat = 28;
        info.SrvDescriptorHeap = (ID3D12DescriptorHeap*)_srvHeap;
        info.SrvDescriptorAllocFn = (void*)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&SrvAlloc;
        info.SrvDescriptorFreeFn = (void*)(delegate* unmanaged[Cdecl]<nint, nuint, ulong, void>)&SrvFree;

        if (!ImGuiImplD3D12.Init(ref info))
        {
            Log.Write("ImGuiImplD3D12.Init returned false");
            _imguiFailed = true;
            return;
        }

        _originalWndProc = SetWindowLongPtrW(_hwnd, -4, (nint)(delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint>)&WndProcHook);

        LoadSettings();
        StartMicWatch();
        StartCapture();
        StartNet();

        Log.Write("imgui backends initialized");
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void SrvAlloc(nint info, nint outCpu, nint outGpu)
    {
        int idx = _srvFree[--_srvFreeCount];
        *(nuint*)outCpu = (nuint)(_srvCpuStart + (nint)((uint)idx * _srvIncr));
        *(ulong*)outGpu = _srvGpuStart + (ulong)idx * _srvIncr;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void SrvFree(nint info, nuint cpu, ulong gpu)
    {
        int idx = (int)(((nint)cpu - _srvCpuStart) / (nint)_srvIncr);
        _srvFree[_srvFreeCount++] = idx;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static nint WndProcHook(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        if (_ejected)
        {
            return CallWindowProcW(_originalWndProc, hwnd, msg, wParam, lParam);
        }
        if (_menuOpen && (msg == 0x0007 || (msg == 0x001C && wParam != 0)))
        {
            _reblur = true;
        }

        if (_menuOpen && (int)wParam == 0x1B && (msg == 0x0100 || msg == 0x0101) && !_textActive)
        {
            if (msg == 0x0100 && (lParam & 0x40000000) == 0)
            {
                EscapeBack();
            }
            return 0;
        }

        if ((msg == 0x0100 || msg == 0x0101) && _listening == 0 && !_textActive)
        {
            int ovk = KeyToVk(_openKeyBind);
            if (ovk != 0 && (int)wParam == ovk && (_menuOpen || IsInGame()))
            {
                if (msg == 0x0100 && (lParam & 0x40000000) == 0)
                {
                    ToggleMenu();
                }
                return 0;
            }
            int dvk = KeyToVk(_deafenKeyBind);
            if (dvk != 0 && (int)wParam == dvk && !_menuOpen && IsInGame())
            {
                if (msg == 0x0100 && (lParam & 0x40000000) == 0)
                {
                    _deafened = !_deafened;
                    if (_deafened)
                    {
                        _muted = true;
                    }
                }
                return 0;
            }
            int mvk = KeyToVk(_muteKeyBind);
            if (mvk != 0 && (int)wParam == mvk && !_menuOpen && IsInGame())
            {
                if (msg == 0x0100 && (lParam & 0x40000000) == 0)
                {
                    _muted = !_muted;
                }
                return 0;
            }
            int evk = KeyToVk(_ejectKeyBind);
            if (evk != 0 && (int)wParam == evk && !_menuOpen && IsInGame())
            {
                if (msg == 0x0100 && (lParam & 0x40000000) == 0)
                {
                    Eject();
                }
                return 0;
            }
        }

        if (_menuOpen && !_imguiFailed)
        {
            ImGuiImplWin32.WndProcHandler(hwnd, msg, wParam, lParam);
            if ((msg >= 0x0200 && msg <= 0x020E) || msg == 0x00FF)
            {
                return 0;
            }
            if (msg == 0x0100 || msg == 0x0104 || msg == 0x0102 || msg == 0x0106)
            {
                return 0;
            }
        }

        return CallWindowProcW(_originalWndProc, hwnd, msg, wParam, lParam);
    }

    static void EscapeBack()
    {
        if (_listening != 0)
        {
            _listening = 0;
            return;
        }
        if (_screen == 2 && _groupSub == 1)
        {
            _groupSub = 0;
            _groupErr = "";
            return;
        }
        if (_screen == 2 && _groupTarget.Length > 0)
        {
            _groupTarget = "";
            _groupErr = "";
            return;
        }
        if (_screen != 0)
        {
            _screen = 0;
            return;
        }
        ToggleMenu();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint GetModuleHandleW(string? name);

    static void ToggleMenu()
    {
        if (!_menuOpen && !ForegroundIsOurs())
        {
            return;
        }
        _menuOpen = !_menuOpen;
        if (_menuOpen)
        {
            _openedInGame = IsInGame();
            RECT clip;
            _hasSavedClip = GetClipCursor(&clip);
            _savedClip = clip;
            ClipCursor(null);
            _reblur = false;
            SendBlur();
            CursorMenuOpen();
        }
        else
        {
            _textActive = false;
            CursorMenuClose();
            SaveSettings();
            SendFocus();
            if (_hasSavedClip)
            {
                RECT clip = _savedClip;
                ClipCursor(&clip);
                _hasSavedClip = false;
            }
            if (_ctxReady)
            {
                ImGui.GetIO().MouseDrawCursor = false;
            }
        }
    }

    static void SendBlur()
    {
        CallWindowProcW(_originalWndProc, _hwnd, 0x001C, 0, 0);
        CallWindowProcW(_originalWndProc, _hwnd, 0x0006, 0, 0);
        CallWindowProcW(_originalWndProc, _hwnd, 0x0008, 0, 0);
    }

    static void SendFocus()
    {
        CallWindowProcW(_originalWndProc, _hwnd, 0x001C, 1, 0);
        CallWindowProcW(_originalWndProc, _hwnd, 0x0006, 1, 0);
        CallWindowProcW(_originalWndProc, _hwnd, 0x0007, 0, 0);
    }

    static string? ModuleDir()
    {
        nint anyAddr = (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, int>)&PresentHook;
        if (GetModuleHandleExW(0x6, anyAddr, out nint mod) == 0)
        {
            return null;
        }
        char* buf = stackalloc char[260];
        uint n = GetModuleFileNameW(mod, buf, 260);
        if (n == 0)
        {
            return null;
        }
        return Path.GetDirectoryName(new string(buf, 0, (int)n));
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern nint SetWindowLongPtrW(nint hwnd, int index, nint newLong);

    [DllImport("user32.dll")]
    static extern nint CallWindowProcW(nint proc, nint hwnd, uint msg, nuint wParam, nint lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern int GetModuleHandleExW(uint flags, nint address, out nint module);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetModuleFileNameW(nint module, char* buffer, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetDllDirectoryW(string path);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    static extern bool PlaySoundW(string? sound, nint hmod, uint flags);

    [DllImport("user32.dll")]
    static extern bool ClipCursor(RECT* rect);

    [DllImport("user32.dll")]
    static extern bool GetClipCursor(RECT* rect);

    [DllImport("user32.dll")]
    static extern bool GetCursorPos(POINT* point);

    [DllImport("user32.dll")]
    static extern bool ScreenToClient(nint hwnd, POINT* point);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT
    {
        public int x, y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CURSORINFO
    {
        public uint cbSize;
        public uint flags;
        public nint hCursor;
        public POINT ptScreenPos;
    }

    [DllImport("user32.dll")]
    static extern bool GetCursorInfo(CURSORINFO* pci);
}
