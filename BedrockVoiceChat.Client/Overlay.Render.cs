using Hexa.NET.ImGui;
using Hexa.NET.ImGui.Backends.D3D12;
using Hexa.NET.ImGui.Backends.Win32;
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    static bool _rtInit;
    static bool _rtFailed;
    static nint _device;
    static nint _swapChain3;
    static nint _rtvHeap;
    static nint _cmdAlloc;
    // One allocator per back buffer: the GPU may still be drawing earlier frames, so only wait when an
    // allocator is about to be reused (ImGui's backend rings its buffers over the same frame count).
    static nint[] _cmdAllocs = Array.Empty<nint>();
    static ulong[] _frameFence = Array.Empty<ulong>();
    static ulong _frameIdx;
    static nint _cmdList;
    static nint _fence;
    static nint _fenceEvent;
    static ulong _fenceValue;
    static nint[] _backBuffers = Array.Empty<nint>();
    static nint[] _rtvHandles = Array.Empty<nint>();
    static uint _bufferCount;
    static nint _initSwapChain;
    static int _rtTrace;

    static nint Vtbl(nint obj, int index)
    {
        return *(nint*)((*(nint*)obj) + index * nint.Size);
    }

    static void RenderOverlay(nint swapChain)
    {
        if (_rtInit && !_rtFailed && _initSwapChain != 0 && swapChain != _initSwapChain)
        {
            Log.Write($"swapchain changed init=0x{_initSwapChain:X} live=0x{swapChain:X}; abandon+reinit");
            AbandonTargets();
            _rtInit = false;
        }

        if (!_rtInit)
        {
            _rtInit = true;
            _initSwapChain = swapChain;
            if (!InitTargets(swapChain))
            {
                _rtFailed = true;
                return;
            }
            Log.Write($"render targets ready (buffers={_bufferCount})");
        }

        if (!_imguiInit)
        {
            _imguiInit = true;
            try { InitImGui(swapChain); }
            catch (Exception ex) { Log.Write("imgui init error: " + ex); _imguiFailed = true; }
        }

        if (_imguiFailed)
        {
            return;
        }

        if (_ejected)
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

        ImGuiImplD3D12.NewFrame();
        ImGuiImplWin32.NewFrame();
        ComposeUi();

        if (_swapChain3 == 0 || _backBuffers.Length == 0 || _cmdAllocs.Length == 0)
        {
            return;
        }
        uint idx = ((delegate* unmanaged[Stdcall]<nint, uint>)Vtbl(_swapChain3, 36))(_swapChain3);
        if (idx >= (uint)_backBuffers.Length || _backBuffers[idx] == 0 || _rtvHandles.Length != _backBuffers.Length)
        {
            Log.Write($"render skip: idx={idx} len={_backBuffers.Length}");
            return;
        }
        bool trace = _rtTrace > 0;
        if (trace)
        {
            _rtTrace--;
            Log.Write($"[rt] idx={idx} sc3=0x{_swapChain3:X} bb=0x{_backBuffers[idx]:X} rtv=0x{_rtvHandles[idx]:X} cq=0x{CommandQueue:X}");
        }

        int slot = (int)(_frameIdx % (ulong)_cmdAllocs.Length);
        WaitFence(_frameFence[slot]);
        nint alloc = _cmdAllocs[slot];
        ((delegate* unmanaged[Stdcall]<nint, int>)Vtbl(alloc, 8))(alloc);
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)Vtbl(_cmdList, 10))(_cmdList, alloc, 0);

        var resBarrier = (delegate* unmanaged[Stdcall]<nint, uint, nint, void>)Vtbl(_cmdList, 26);
        var barrier = new D3D12_RESOURCE_BARRIER
        {
            Type = 0,
            Flags = 0,
            pResource = _backBuffers[idx],
            Subresource = 0xFFFFFFFF,
            StateBefore = 0,
            StateAfter = 4
        };
        resBarrier(_cmdList, 1, (nint)(&barrier));

        nint rtv = _rtvHandles[idx];
        ((delegate* unmanaged[Stdcall]<nint, uint, nint, int, nint, void>)Vtbl(_cmdList, 46))(_cmdList, 1, (nint)(&rtv), 1, 0);

        nint* heaps = stackalloc nint[1];
        heaps[0] = _srvHeap;
        ((delegate* unmanaged[Stdcall]<nint, uint, nint, void>)Vtbl(_cmdList, 28))(_cmdList, 1, (nint)heaps);
        ImGuiImplD3D12.RenderDrawData(ImGui.GetDrawData(), (ID3D12GraphicsCommandList*)_cmdList);

        barrier.StateBefore = 4;
        barrier.StateAfter = 0;
        resBarrier(_cmdList, 1, (nint)(&barrier));

        ((delegate* unmanaged[Stdcall]<nint, int>)Vtbl(_cmdList, 9))(_cmdList);

        nint* lists = stackalloc nint[1];
        lists[0] = _cmdList;
        if (trace) { Log.Write("[rt] execute"); }
        _originalExecute(CommandQueue, 1, (nint)lists);

        _fenceValue++;
        if (trace) { Log.Write("[rt] signal"); }
        ((delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)Vtbl(CommandQueue, 14))(CommandQueue, _fence, _fenceValue);
        _frameFence[slot] = _fenceValue;
        _frameIdx++;
        if (trace) { Log.Write("[rt] done"); }
    }

    static void WaitFence(ulong value)
    {
        if (value == 0 || _fence == 0 || _fenceEvent == 0)
        {
            return;
        }
        if (((delegate* unmanaged[Stdcall]<nint, ulong>)Vtbl(_fence, 8))(_fence) < value)
        {
            ((delegate* unmanaged[Stdcall]<nint, ulong, nint, int>)Vtbl(_fence, 9))(_fence, value, _fenceEvent);
            WaitForSingleObject(_fenceEvent, 1000);
        }
    }

    static void ComposeUi()
    {
        var io = ImGui.GetIO();
        if (_menuOpen)
        {
            ClipCursor(null);
            io.MouseDrawCursor = true;
            EnsureCursorFns();
            CallCursorFn(_fnReleaseCursor);
            POINT cursor;
            if (GetCursorPos(&cursor))
            {
                ScreenToClient(_hwnd, &cursor);
                io.AddMousePosEvent(cursor.x, cursor.y);
            }
        }
        else
        {
            io.MouseDrawCursor = false;
        }
        ImGui.NewFrame();
        PumpHeadUploads();
        if (_menuOpen)
        {
            DrawUi();
        }
        _textActive = _menuOpen && io.WantTextInput;
        bool showHud = ShouldShowHud();
        if (showHud)
        {
            DrawHud();
        }
        if (showHud && !_menuOpen)
        {
            DrawNametags();
        }
        ImGui.Render();
    }

    static bool ShouldShowHud()
    {
        if (_hidden)
        {
            return false;
        }
        return _menuOpen || IsInGame();
    }

    static bool IsInGame()
    {
        if (!ForegroundIsOurs())
        {
            return false;
        }
        CURSORINFO ci = default;
        ci.cbSize = (uint)sizeof(CURSORINFO);
        if (GetCursorInfo(&ci) && (ci.flags & 0x1u) == 0)
        {
            return true;
        }
        return ClipConfinedToWindow();
    }

    static bool ForegroundIsOurs()
    {
        nint fg = GetForegroundWindow();
        if (fg == 0)
        {
            return false;
        }
        if (fg == _hwnd || fg == GetAncestor(_hwnd, 2))
        {
            return true;
        }
        GetWindowThreadProcessId(fg, out uint fgPid);
        if (fgPid == GetCurrentProcessId())
        {
            return true;
        }
        return IsChild(fg, _hwnd);
    }

    static bool ClipConfinedToWindow()
    {
        RECT clip;
        RECT win;
        if (!GetClipCursor(&clip) || !GetWindowRect(_hwnd, &win))
        {
            return false;
        }
        bool inside = clip.Left >= win.Left && clip.Top >= win.Top && clip.Right <= win.Right && clip.Bottom <= win.Bottom;
        bool smaller = clip.Left > win.Left || clip.Top > win.Top || clip.Right < win.Right || clip.Bottom < win.Bottom;
        return inside && smaller;
    }

    [DllImport("user32.dll")]
    static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern nint GetAncestor(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll")]
    static extern bool IsChild(nint parent, nint child);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(nint hwnd, RECT* rect);

    [DllImport("kernel32.dll")]
    static extern uint GetCurrentProcessId();

    static void FlushGpu()
    {
        if (CommandQueue == 0 || _fence == 0 || _fenceEvent == 0)
        {
            return;
        }
        _fenceValue++;
        ((delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)Vtbl(CommandQueue, 14))(CommandQueue, _fence, _fenceValue);
        if (((delegate* unmanaged[Stdcall]<nint, ulong>)Vtbl(_fence, 8))(_fence) < _fenceValue)
        {
            ((delegate* unmanaged[Stdcall]<nint, ulong, nint, int>)Vtbl(_fence, 9))(_fence, _fenceValue, _fenceEvent);
            WaitForSingleObject(_fenceEvent, 1000);
        }
    }

    static delegate* unmanaged[Stdcall]<nint, uint, uint, uint, int, uint, int> _originalResize;
    static delegate* unmanaged[Stdcall]<nint, uint, uint, uint, int, uint, nint, nint, int> _originalResize1;

    static void ResizePre(nint swapChain, out bool owns, out bool sameChain)
    {
        owns = _rtInit && !_rtFailed;
        sameChain = owns && swapChain == _initSwapChain;
        if (sameChain)
        {
            try
            {
                FlushGpu();
                for (int i = 0; i < _backBuffers.Length; i++)
                {
                    if (_backBuffers[i] != 0)
                    {
                        Release(_backBuffers[i]);
                        _backBuffers[i] = 0;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("resize pre error: " + ex);
                AbandonTargets();
                _rtInit = false;
                owns = false;
                sameChain = false;
            }
        }
    }

    static void ResizePost(nint swapChain, int hr, uint bufferCount, bool owns, bool sameChain)
    {
        _rtTrace = 8;
        if (owns && hr == 0)
        {
            try
            {
                bool countChanged = bufferCount != 0 && bufferCount != _bufferCount;
                if (!sameChain || countChanged)
                {
                    Log.Write($"resize reinit (same={sameChain} countChanged={countChanged})");
                    if (sameChain)
                    {
                        ReleaseTargets();
                    }
                    else
                    {
                        AbandonTargets();
                    }
                    _rtInit = false;
                }
                else
                {
                    RecreateRtvs(swapChain);
                }
            }
            catch (Exception ex)
            {
                Log.Write("resize post error: " + ex);
                AbandonTargets();
                _rtInit = false;
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int ResizeBuffersHook(nint swapChain, uint bufferCount, uint width, uint height, int format, uint flags)
    {
        Log.Write($"ResizeBuffers sc=0x{swapChain:X} count={bufferCount} {width}x{height} fmt={format} flags=0x{flags:X}");
        if (_renderer == 11)
        {
            ReleaseD11Rtv();
            return _originalResize(swapChain, bufferCount, width, height, format, flags);
        }
        ResizePre(swapChain, out bool owns, out bool sameChain);
        int hr = _originalResize(swapChain, bufferCount, width, height, format, flags);
        Log.Write($"ResizeBuffers hr=0x{hr:X8}");
        ResizePost(swapChain, hr, bufferCount, owns, sameChain);
        Log.Write("ResizeBuffers done");
        return hr;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int ResizeBuffers1Hook(nint swapChain, uint bufferCount, uint width, uint height, int format, uint flags, nint nodeMask, nint presentQueue)
    {
        Log.Write($"ResizeBuffers1 sc=0x{swapChain:X} count={bufferCount} {width}x{height} fmt={format} flags=0x{flags:X}");
        if (_renderer == 11)
        {
            ReleaseD11Rtv();
            return _originalResize1(swapChain, bufferCount, width, height, format, flags, nodeMask, presentQueue);
        }
        ResizePre(swapChain, out bool owns, out bool sameChain);
        int hr = _originalResize1(swapChain, bufferCount, width, height, format, flags, nodeMask, presentQueue);
        Log.Write($"ResizeBuffers1 hr=0x{hr:X8}");
        ResizePost(swapChain, hr, bufferCount, owns, sameChain);
        Log.Write("ResizeBuffers1 done");
        return hr;
    }

    static void ReleaseTargets()
    {
        for (int i = 0; i < _backBuffers.Length; i++)
        {
            if (_backBuffers[i] != 0)
            {
                Release(_backBuffers[i]);
                _backBuffers[i] = 0;
            }
        }
        if (_cmdList != 0) { Release(_cmdList); _cmdList = 0; }
        for (int i = 0; i < _cmdAllocs.Length; i++)
        {
            if (_cmdAllocs[i] != 0) { Release(_cmdAllocs[i]); }
        }
        _cmdAllocs = Array.Empty<nint>();
        _frameFence = Array.Empty<ulong>();
        _cmdAlloc = 0;
        if (_rtvHeap != 0) { Release(_rtvHeap); _rtvHeap = 0; }
        if (_fence != 0) { Release(_fence); _fence = 0; }
        if (_fenceEvent != 0) { CloseHandle(_fenceEvent); _fenceEvent = 0; }
        if (_swapChain3 != 0) { Release(_swapChain3); _swapChain3 = 0; }
        _backBuffers = Array.Empty<nint>();
        _rtvHandles = Array.Empty<nint>();
        _initSwapChain = 0;
    }

    static void AbandonTargets()
    {
        if (_fenceEvent != 0) { CloseHandle(_fenceEvent); _fenceEvent = 0; }
        _swapChain3 = 0;
        _rtvHeap = 0;
        _cmdList = 0;
        _cmdAlloc = 0;
        _cmdAllocs = Array.Empty<nint>();
        _frameFence = Array.Empty<ulong>();
        _fence = 0;
        _backBuffers = Array.Empty<nint>();
        _rtvHandles = Array.Empty<nint>();
        _initSwapChain = 0;
    }

    static void RecreateRtvs(nint swapChain)
    {
        Guid iidRes = new("696442BE-A72E-4059-BC79-5B5C98040FAD");
        var getBuffer = (delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Vtbl(swapChain, 9);
        var createRtv = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint, void>)Vtbl(_device, 20);
        for (uint i = 0; i < _bufferCount; i++)
        {
            nint buf;
            if (getBuffer(swapChain, i, (nint)(&iidRes), (nint)(&buf)) != 0 || buf == 0)
            {
                Log.Write($"resize GetBuffer {i} failed");
                return;
            }
            createRtv(_device, buf, 0, _rtvHandles[i]);
            _backBuffers[i] = buf;
        }
        Log.Write("rtvs recreated after resize");
    }

    static bool InitTargets(nint swapChain)
    {
        Guid iidDevice = new("189819F1-1DB6-4B57-BE54-1821339B85F7");
        nint device;
        if (((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)Vtbl(swapChain, 7))(swapChain, (nint)(&iidDevice), (nint)(&device)) != 0 || device == 0)
        {
            Log.Write("GetDevice failed");
            return false;
        }
        _device = device;
        Log.Write("step: device ok");

        Guid iidSc3 = new("94D99BDB-F1F8-4AB0-B236-7DA0170EDAB1");
        nint sc3;
        if (((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)Vtbl(swapChain, 0))(swapChain, (nint)(&iidSc3), (nint)(&sc3)) != 0 || sc3 == 0)
        {
            Log.Write("QueryInterface IDXGISwapChain3 failed");
            return false;
        }
        _swapChain3 = sc3;
        Log.Write("step: swapchain3 ok");

        DXGI_SWAP_CHAIN_DESC scd;
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(swapChain, 12))(swapChain, (nint)(&scd));
        _bufferCount = scd.BufferCount;
        Log.Write($"step: desc ok bufferCount={_bufferCount} format={scd.BufferDesc.Format}");

        var heapDesc = new D3D12_DESCRIPTOR_HEAP_DESC { Type = 2, NumDescriptors = _bufferCount, Flags = 0, NodeMask = 0 };
        Guid iidHeap = new("8EFB471D-616C-4F49-90F7-127BB763FA51");
        nint heap;
        if (((delegate* unmanaged[Stdcall]<nint, nint, nint, nint, int>)Vtbl(_device, 14))(_device, (nint)(&heapDesc), (nint)(&iidHeap), (nint)(&heap)) != 0)
        {
            Log.Write("CreateDescriptorHeap failed");
            return false;
        }
        _rtvHeap = heap;
        Log.Write("step: heap ok");

        uint rtvIncr = ((delegate* unmanaged[Stdcall]<nint, int, uint>)Vtbl(_device, 15))(_device, 2);

        D3D12_CPU_DESCRIPTOR_HANDLE cpuStartHandle;

        ((delegate* unmanaged[Stdcall]<nint, nint, void>)Vtbl(_rtvHeap, 9))(_rtvHeap, (nint)(&cpuStartHandle));

        nint cpuStart = cpuStartHandle.ptr;

        Log.Write($"step: cpuStart=0x{cpuStart:X} incr={rtvIncr}");

        _backBuffers = new nint[_bufferCount];
        _rtvHandles = new nint[_bufferCount];
        Guid iidRes = new("696442BE-A72E-4059-BC79-5B5C98040FAD");
        var getBuffer = (delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Vtbl(swapChain, 9);
        var createRtv = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint, void>)Vtbl(_device, 20);
        for (uint i = 0; i < _bufferCount; i++)
        {
            nint buf;
            if (getBuffer(swapChain, i, (nint)(&iidRes), (nint)(&buf)) != 0 || buf == 0)
            {
                Log.Write($"GetBuffer {i} failed");
                return false;
            }
            nint handle = cpuStart + (nint)(i * rtvIncr);
            createRtv(_device, buf, 0, handle);
            _backBuffers[i] = buf;
            _rtvHandles[i] = handle;
            Log.Write($"step: rtv {i} ok handle=0x{handle:X}");
        }

        Guid iidAlloc = new("6102DEE4-AF59-4B09-B999-B44D73F09B24");
        _cmdAllocs = new nint[Math.Max(1u, _bufferCount)];
        _frameFence = new ulong[_cmdAllocs.Length];
        _frameIdx = 0;
        for (int i = 0; i < _cmdAllocs.Length; i++)
        {
            nint alloc;
            if (((delegate* unmanaged[Stdcall]<nint, int, nint, nint, int>)Vtbl(_device, 9))(_device, 0, (nint)(&iidAlloc), (nint)(&alloc)) != 0)
            {
                Log.Write("CreateCommandAllocator failed");
                return false;
            }
            _cmdAllocs[i] = alloc;
        }
        _cmdAlloc = _cmdAllocs[0];
        Log.Write("step: allocator ok");

        Guid iidList = new("5B160D0F-AC1B-4185-8BA8-B3AE42A5A455");
        nint list;
        if (((delegate* unmanaged[Stdcall]<nint, uint, int, nint, nint, nint, nint, int>)Vtbl(_device, 12))(_device, 0, 0, _cmdAlloc, 0, (nint)(&iidList), (nint)(&list)) != 0)
        {
            Log.Write("CreateCommandList failed");
            return false;
        }
        _cmdList = list;
        ((delegate* unmanaged[Stdcall]<nint, int>)Vtbl(_cmdList, 9))(_cmdList);
        Log.Write("step: cmdlist ok");

        Guid iidFence = new("0A753DCF-C4D8-4B91-ADF6-BE5A60D95A76");
        nint fence;
        if (((delegate* unmanaged[Stdcall]<nint, ulong, int, nint, nint, int>)Vtbl(_device, 36))(_device, 0, 0, (nint)(&iidFence), (nint)(&fence)) != 0)
        {
            Log.Write("CreateFence failed");
            return false;
        }
        _fence = fence;
        _fenceEvent = CreateEventW(0, 0, 0, 0);
        _fenceValue = 0;
        Log.Write("step: fence ok");
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D12_DESCRIPTOR_HEAP_DESC
    {
        public int Type;
        public uint NumDescriptors;
        public int Flags;
        public uint NodeMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D12_RESOURCE_BARRIER
    {
        public int Type;
        public int Flags;
        public nint pResource;
        public uint Subresource;
        public int StateBefore;
        public int StateAfter;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D12_CPU_DESCRIPTOR_HANDLE
    {
        public nint ptr;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern nint CreateEventW(nint attrs, int manualReset, int initialState, nint name);

    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(nint handle, uint ms);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(nint handle);
}