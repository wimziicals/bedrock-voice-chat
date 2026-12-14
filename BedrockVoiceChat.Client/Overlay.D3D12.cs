using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    public static nint CommandQueue;
    static delegate* unmanaged[Stdcall]<nint, uint, nint, void> _originalExecute;
    static volatile bool _queueLogged;

    static void HookCommandQueue()
    {
        Guid iidDevice = new("189819F1-1DB6-4B57-BE54-1821339B85F7");
        int hr = D3D12CreateDevice(0, 0xB000, (nint)(&iidDevice), out nint device);

        if (hr != 0 || device == 0)
        {
            Log.Write($"D3D12CreateDevice failed hr=0x{hr:X8}");
            return;
        }

        var desc = new D3D12_COMMAND_QUEUE_DESC { Type = 0 };
        Guid iidQueue = new("0EC870A6-5D7E-4C22-8CFC-5BAAE07616ED");

        nint devVtable = *(nint*)device;
        var createQueue = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint, int>)(*(nint*)(devVtable + 8 * nint.Size));

        nint dummyQueue;

        hr = createQueue(device, (nint)(&desc), (nint)(&iidQueue), (nint)(&dummyQueue));

        if (hr != 0 || dummyQueue == 0)
        {
            Log.Write($"CreateCommandQueue failed hr=0x{hr:X8}");

            Release(device);
            return;
        }

        nint qVtable = *(nint*)dummyQueue;
        nint slot = qVtable + 10 * nint.Size;
        _originalExecute = (delegate* unmanaged[Stdcall]<nint, uint, nint, void>)(*(nint*)slot);
        nint detour = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, void>)&ExecuteHook;

        if (Patch(slot, detour))
        {
            Log.Write("ExecuteCommandLists hooked");
        }
        else
        {
            Log.Write("queue VirtualProtect failed");
        }

        Release(dummyQueue);
        Release(device);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static void ExecuteHook(nint queue, uint numLists, nint lists)
    {
        if (CommandQueue == 0)
        {
            try
            {
                if (QueueType(queue) == 0)
                {
                    CommandQueue = queue;
                    if (!_queueLogged)
                    {
                        _queueLogged = true;

                        Log.Write($"command queue captured 0x{queue:X}");
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("execute-hook error: " + ex);
            }
        }

        _originalExecute(queue, numLists, lists);
    }

    static int QueueType(nint queue)
    {
        nint vtable = *(nint*)queue;
        var getDesc = (delegate* unmanaged[Stdcall]<nint, nint, nint>)(*(nint*)(vtable + 18 * nint.Size));

        D3D12_COMMAND_QUEUE_DESC d;

        getDesc(queue, (nint)(&d));
        return d.Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct D3D12_COMMAND_QUEUE_DESC
    {
        public int Type, Priority, Flags;
        public uint NodeMask;
    }

    [DllImport("d3d12.dll")]
    static extern int D3D12CreateDevice(nint adapter, uint minFeatureLevel, nint riid, out nint device);
}