using System;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    // ClientInstance::grabMouse / releaseMouse (1.26.70: ci vtable 0x118 / 0x119). The ClientInstance vtable
    // check (+0x500 -> +0x440) and the MinecraftGame member (+0x1C8 -> +0x1D0) moved between builds, so both
    // are wildcarded; grab vs release is told apart by the MinecraftGame slot (+0x438 / +0x440).
    const string SigGrabCursor = "56 48 83 EC 20 48 89 CE 48 8B 01 48 8B 80 ? ? 00 00 FF 15 ? ? ? ? 84 C0 74 ? 48 8B 8E ? ? 00 00 48 8B 01 48 8B 80 38 04 00 00";
    const string SigReleaseCursor = "56 48 83 EC 20 48 89 CE 48 8B 01 48 8B 80 ? ? 00 00 FF 15 ? ? ? ? 84 C0 74 ? 48 8B 8E ? ? 00 00 48 8B 01 48 8B 80 40 04 00 00";

    static nint _fnGrabCursor;
    static nint _fnReleaseCursor;
    static bool _cursorFnDone;

    static void EnsureCursorFns()
    {
        if (_cursorFnDone)
        {
            return;
        }
        if (_srText == 0 || _srTextLen == 0)
        {
            return;
        }
        _cursorFnDone = true;
        try
        {
            _fnGrabCursor = SrFind(SigGrabCursor);
            _fnReleaseCursor = SrFind(SigReleaseCursor);
            Log.Write($"cursor fns: grab=0x{_fnGrabCursor:X} release=0x{_fnReleaseCursor:X}");
        }
        catch (Exception ex)
        {
            Log.Write("cursor fn scan failed: " + ex.Message);
        }
    }

    static void CallCursorFn(nint fn)
    {
        if (fn == 0 || !SrInModuleCode(fn))
        {
            return;
        }
        nint ci = SrResolveClientInstance(false);
        if (ci == 0)
        {
            return;
        }
        try
        {
            ((delegate* unmanaged[Thiscall]<nint, void>)fn)(ci);
        }
        catch
        {
        }
    }

    static void CursorMenuOpen()
    {
        EnsureCursorFns();
        CallCursorFn(_fnReleaseCursor);
        SetMousePatch(true);
    }

    static void CursorMenuClose()
    {
        SetMousePatch(false);
        CallCursorFn(_fnGrabCursor);
    }
}
