using System;
using System.Runtime.InteropServices;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    // MouseDevice::feed (1.26.70: rva 0xF256C0). Prologue + argument moves only: 1.26.70 added an int
    // parameter, so the first stack load is no longer the movzx the 1.26.62 pattern ended with.
    const string SigMouseDeviceFeed = "41 57 41 56 41 55 41 54 56 57 55 53 48 83 EC 48 44 89 CF 44 89 C3 89 D5 48 89 CE";

    static nint _fnMouseFeed;
    static byte _mouseFeedOrig;
    static bool _mouseFeedReady;
    static bool _mouseFeedTried;
    static bool _mousePatchBlocking;

    static void EnsureInputPatch()
    {
        if (_mouseFeedTried)
        {
            return;
        }
        if (_srText == 0 || _srTextLen == 0)
        {
            return;
        }
        _mouseFeedTried = true;
        try
        {
            nint fn = SrFind(SigMouseDeviceFeed);
            if (fn == 0 || !SrInModuleCode(fn))
            {
                Log.Write("input patch: mouse feed not found");
                return;
            }
            byte first = *(byte*)fn;
            if (first != 0x41)
            {
                Log.Write($"input patch: unexpected first byte 0x{first:X} at 0x{fn:X}");
                return;
            }
            if (!VirtualProtect(fn, (nuint)16, 0x40, out _))
            {
                Log.Write("input patch: VirtualProtect failed");
                return;
            }
            _fnMouseFeed = fn;
            _mouseFeedOrig = first;
            _mouseFeedReady = true;
            Log.Write($"input patch: mouse feed ready at 0x{fn:X} orig=0x{first:X}");
        }
        catch (Exception ex)
        {
            Log.Write("input patch scan failed: " + ex.Message);
        }
    }

    static void SetMousePatch(bool block)
    {
        EnsureInputPatch();
        if (!_mouseFeedReady || _fnMouseFeed == 0)
        {
            return;
        }
        if (block == _mousePatchBlocking)
        {
            return;
        }
        try
        {
            *(byte*)_fnMouseFeed = block ? (byte)0xC3 : _mouseFeedOrig;
            FlushInstructionCache((nint)(-1), _fnMouseFeed, (nuint)1);
            _mousePatchBlocking = block;
            Log.Write(block ? "input patch: mouse feed BLOCKED" : "input patch: mouse feed restored");
        }
        catch (Exception ex)
        {
            Log.Write("input patch write failed: " + ex.Message);
        }
    }

    [DllImport("kernel32.dll")]
    static extern bool FlushInstructionCache(nint process, nint baseAddress, nuint size);
}
