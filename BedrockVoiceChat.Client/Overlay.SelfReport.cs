using System;
using System.Runtime.InteropServices;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    static class Sr
    {
        public const string SigWinMain = "4C 89 3D ? ? ? ? 4D 85 FF";
        public const int SigWinMainDisp = 3;
        public const int SigWinMainLen = 7;
        public const int WinMain_PlatformGameCore = 0x18; // 1.26.62: 0x8 (26.70 added a second vptr at +0x8)
        public const int PlatformGameCore_Holder = 0x20;
        public const int Holder_MinecraftGame = 0x48;
        public const int MinecraftGame_ClientMap = 0x9F8; // 1.26.62: 0x9D0
        public const int MapNode_Left = 0x0;
        public const int MapNode_ClientInterface = 0x28;
        public const int ClientInterface_ClientInstance = 0x18; // node+0x40; 1.26.62: 0x10 (node+0x38)

        public const int StateVector_Pos = 0x0;
    }

    static class SrLp
    {
        public const int GetLocalPlayerVtableIndex = 0x16; // 1.26.62: 0x1E (now a WeakEntityRef lookup, see SigGetLocalPlayerBody)
        public const int Actor_BuiltInComponents = 0x248; // 1.26.62: 0x240
        public const int Built_StateVectorPtr = 0x0;
        // 1.26.70 ClientInstance::getLocalPlayer: sub rsp,48h; lea rdx,[rcx+WeakEntityRef]; lea rcx,[rsp+28h];
        // call WeakEntityRef::lock; cmp byte [rsp+40h],1; jne null -> EnTT ActorOwnerComponent lookup -> Actor*.
        public const string SigGetLocalPlayerBody = "48 83 EC 48 48 8D 91 ? ? 00 00 48 8D 4C 24 28 E8 ? ? ? ? 80 7C 24 40 01 0F 85";
        public static readonly int[] BuiltProbe = { 0x248, 0x240, 0x250, 0x290, 0x2C8 };
    }

    static bool _srInit;
    static bool _srReady;
    static nint _srText;
    static long _srTextLen;
    static nint _srModBase;
    static long _srModSize;
    static nint _srWinMainSlot;
    static int _srLpIndex = SrLp.GetLocalPlayerVtableIndex;
    static int _srBuiltInComponents = SrLp.Actor_BuiltInComponents;
    static nint _srClientVtable;
    static nint _srCallVtable;
    static long _srNextSample;
    static int _srPhase;
    static bool _srCycleTrace;
    static int _srTrace = 8;
    static bool _srFirstGood;
    static bool _srInWorld;
    static long _srLeftAt;
    static long _srLastInWorld;

    static void SampleSelfReport()
    {
        try
        {
            long now = Environment.TickCount64;
            if (now < _srNextSample)
            {
                return;
            }
            _srNextSample = now + 100;
            _srRegOwner = Environment.CurrentManagedThreadId;
            SrRegionCacheReset();

            if (!_srInit)
            {
                _srInit = true;
                _srReady = SrInit();
                Log.Write(_srReady ? "selfreport: init ok" : "selfreport: init failed");
                if (_srReady)
                {
                    // The cursor and mouse-feed scans only read the game's code: do them now, off the render
                    // thread, instead of on the first V press (which froze the game while they ran).
                    new System.Threading.Thread(() =>
                    {
                        long t0 = Environment.TickCount64;
                        EnsureCursorFns();
                        EnsureInputPatch();
                        Log.Write($"code scans done in {Environment.TickCount64 - t0} ms (background)");
                    }) { IsBackground = true, Name = "BVC scan" }.Start();
                }
            }
            if (!_srReady)
            {
                return;
            }

            // One sample every 100 ms; the once-a-second work is spread over a 10-sample cycle so no single
            // frame does all of it (world info, local players, actor snapshot, actor batches, skin).
            int phase = _srPhase;
            _srPhase = (_srPhase + 1) % 10;
            bool slow = phase == 0;

            bool trace = slow && _srTrace > 0;
            if (trace)
            {
                _srTrace--;
            }

            nint ci = SrResolveClientInstance(trace);
#if BVC_DIAG
            DiagTick(ci, now);
#endif
            if (ci == 0)
            {
                HealthNoWorld(now);
                if (_srInWorld)
                {
                    if (_srLeftAt == 0)
                    {
                        _srLeftAt = now;
                    }
                    else if (now - _srLeftAt > 10000)
                    {
                        _srInWorld = false;
                        _srLeftAt = 0;
                        OnLeftWorld();
                    }
                }
                return;
            }
            _srInWorld = true;
            HealthInWorld(now);
            _srLeftAt = 0;
            _srLastInWorld = now;

            long pp = System.Diagnostics.Stopwatch.GetTimestamp();
            if (slow)
            {
                _srCycleTrace = trace;
                SrReadWorldInfo(ci, trace, out string wkNow, out string nameNow);
                if (wkNow.Length > 0 && wkNow != _worldKey)
                {
                    _worldKey = wkNow;
                    Log.Write("worldkey: " + _worldKey);
                }
                string ipNow = SrReadServerIp(ci);
                _hcServerIp = ipNow;
                string keyNow = wkNow.Length > 0 ? (ipNow.Length > 0 ? wkNow + "|" + ipNow : wkNow) : "";
                if (keyNow.Length > 0 && keyNow != _bucketKey)
                {
                    if (_bucketKey.Length > 0)
                    {
                        HealthResetWorld();
                    }
                    _bucketKey = keyNow;
                    _peerLoc.Clear();
                    Log.Write("bucketkey: " + _bucketKey);
                }
                if (nameNow.Length > 0 && nameNow != _localName)
                {
                    _localName = nameNow;
                    _localHeadName = nameNow;
                    Log.Write("localname: " + _localName);
                    SendName();
                }
                PerfPart(PerfWorld, pp);
            }
            else if (phase == 4 && !SrActorsScanning)
            {
                SrActorsBegin(ci, _srCycleTrace);
                PerfPart(PerfActorSnap, pp);
            }
            else if (SrActorsScanning && phase != 7)
            {
                SrActorsStep(ci);
                PerfPart(PerfActorStep, pp);
            }

            pp = System.Diagnostics.Stopwatch.GetTimestamp();

            bool gotPos = SrTryGetSelfPosition(ci, trace, out float x, out float y, out float z);
            PerfPart(PerfPosition, pp);
            if (gotPos)
            {
                byte status = (byte)((_muted ? 1 : 0) | (_deafened ? 2 : 0));
                SendPosition(x, y, z, _bucketKey, status);
                if (!_srFirstGood)
                {
                    _srFirstGood = true;
                    Log.Write("selfreport: FIRST GOOD READ");
                }
                if (trace)
                {
                    Log.Write($"selfreport pos=({x:0.00}, {y:0.00}, {z:0.00})");
                }
            }

            if (phase == 7 && now >= _skNextSample)
            {
                pp = System.Diagnostics.Stopwatch.GetTimestamp();
                _skNextSample = now + 3000;
                SampleSkin(ci, _srCycleTrace);
                PerfPart(PerfSkin, pp);
            }
        }
        catch (Exception ex)
        {
            Log.Write("selfreport error: " + ex.Message);
        }
    }

    static void OnLeftWorld()
    {
        Log.Write("selfreport: left world, leaving group");
        HealthResetWorld();
        _worldKey = "";
        _bucketKey = "";
        _peerLoc.Clear();
        ResetInstance();
        if (_party.Length > 0)
        {
            LeaveGroup();
        }
    }

    static bool SrTryGetSelfPosition(nint ci, bool trace, out float x, out float y, out float z)
    {
        x = 0;
        y = 0;
        z = 0;

        nint lp = SrCallGetLocalPlayer(ci, _srLpIndex, trace);
        if (lp == 0)
        {
            if (trace)
            {
                Log.Write($"selfreport[trace]: getLocalPlayer(idx 0x{_srLpIndex:X}) returned no actor-like pointer");
            }
            return false;
        }

        if (SrTryActorPos(lp, _srBuiltInComponents, out x, out y, out z))
        {
            SrLatchVtable();
            return true;
        }

        int[] probe = SrLp.BuiltProbe;
        for (int i = 0; i < probe.Length; i++)
        {
            if (probe[i] == _srBuiltInComponents)
            {
                continue;
            }
            if (SrTryActorPos(lp, probe[i], out x, out y, out z))
            {
                if (x == 0f && y == 0f && z == 0f)
                {
                    continue;
                }
                _srBuiltInComponents = probe[i];
                Log.Write($"selfreport: builtInComponents offset corrected to 0x{probe[i]:X}");
                SrLatchVtable();
                return true;
            }
        }

        if (trace)
        {
            Log.Write($"selfreport[trace]: localPlayer=0x{lp:X} but no plausible Vec3 at any builtInComponents offset");
        }
        return false;
    }

    static void SrLatchVtable()
    {
        if (_srClientVtable == 0)
        {
            _srClientVtable = _srCallVtable;
        }
    }

    static nint SrCallGetLocalPlayer(nint ci, int index, bool trace)
    {
        if (!SrPtr(ci, out nint vtable) || vtable == 0)
        {
            if (trace)
            {
                Log.Write("selfreport[trace]: ClientInstance vtable unreadable");
            }
            return 0;
        }
        if (_srClientVtable != 0)
        {
            if (vtable != _srClientVtable)
            {
                if (trace)
                {
                    Log.Write($"selfreport[trace]: ClientInstance vtable 0x{vtable:X} != latched 0x{_srClientVtable:X}; not calling");
                }
                return 0;
            }
        }
        else if (vtable < _srModBase || vtable >= _srModBase + (nint)_srModSize)
        {
            if (trace)
            {
                Log.Write($"selfreport[trace]: ClientInstance vtable 0x{vtable:X} outside module image; not calling");
            }
            return 0;
        }
        if (!SrPtr(vtable + (nint)index * 8, out nint fn) || fn == 0)
        {
            return 0;
        }
        if (!SrInModuleCode(fn))
        {
            if (trace)
            {
                Log.Write($"selfreport[trace]: vtable[0x{index:X}]=0x{fn:X} outside module .text; not calling");
            }
            return 0;
        }
        // Never call an unverified vtable slot: after a game update the index can point at an
        // unrelated virtual (side effects / crash). Accept only the two known getLocalPlayer shapes:
        //  - a plain field getter (decoded and read here, no game code runs), or
        //  - the 1.26.70 WeakEntityRef lookup (SigGetLocalPlayerBody), which is read-only and is called.
        nint lp;
        if (SrDecodeGetter(fn, out int d1, out int d2))
        {
            if (!SrPtr(ci + d1, out lp))
            {
                return 0;
            }
            if (d2 >= 0 && (lp == 0 || !SrPtr(lp + d2, out lp)))
            {
                return 0;
            }
        }
        else if (SrMatchAt(fn, SrLp.SigGetLocalPlayerBody))
        {
            delegate* unmanaged[Thiscall]<nint, nint> getLocalPlayer = (delegate* unmanaged[Thiscall]<nint, nint>)fn;
            lp = getLocalPlayer(ci);
        }
        else
        {
            int found = SrFindGetLocalPlayerSlot(vtable);
            if (found >= 0 && found != index)
            {
                Log.Write($"selfreport: getLocalPlayer moved vtable[0x{index:X}] -> vtable[0x{found:X}]");
                _srLpIndex = found;
                return 0;
            }
            if (!_srLpShapeLogged)
            {
                _srLpShapeLogged = true;
                Log.Write($"selfreport: vtable[0x{index:X}] rva 0x{fn - _srModBase:X} is not a known getLocalPlayer shape ({SrHex(fn, 16)}); local player disabled");
            }
            return 0;
        }
        if (!SrLooksLikeActor(lp))
        {
            if (trace)
            {
                Log.Write($"selfreport[trace]: vtable[0x{index:X}] returned 0x{lp:X} (not actor-like)");
            }
            return 0;
        }
        _srCallVtable = vtable;
        _hcLocalPlayer = true;
        return lp;
    }

    static bool _srLpShapeLogged;

    // Scan the first 0x60 ClientInstance slots for the getLocalPlayer body.
    static int SrFindGetLocalPlayerSlot(nint vtable)
    {
        for (int s = 0; s < 0x60; s++)
        {
            if (SrPtr(vtable + (nint)s * 8, out nint fn) && fn != 0 && SrInModuleCode(fn) && SrMatchAt(fn, SrLp.SigGetLocalPlayerBody))
            {
                return s;
            }
        }
        return -1;
    }

    static bool SrMatchAt(nint addr, string sig)
    {
        SrParse(sig, out byte[] pat, out byte[] mask);
        if (!SrReadable(addr, pat.Length))
        {
            return false;
        }
        byte* p = (byte*)addr;
        for (int i = 0; i < pat.Length; i++)
        {
            if (mask[i] != 0 && p[i] != pat[i])
            {
                return false;
            }
        }
        return true;
    }

    // Matches "mov rax,[rcx+d1]; ret" or "mov rax,[rcx+d1]; mov rax,[rax+d2]; ret".
    static bool SrDecodeGetter(nint fn, out int d1, out int d2)
    {
        d1 = -1;
        d2 = -1;
        if (!SrReadable(fn, 16))
        {
            return false;
        }
        byte* p = (byte*)fn;
        int i = 0;
        if (!SrDecodeMovRax(p, ref i, 1, out d1))
        {
            return false;
        }
        if (p[i] == 0xC3)
        {
            return true;
        }
        if (SrDecodeMovRax(p, ref i, 0, out d2) && p[i] == 0xC3)
        {
            return true;
        }
        d1 = -1;
        d2 = -1;
        return false;
    }

    // mov rax, qword ptr [baseReg + disp] (REX.W 8B /r, mod 00/01/10; no SIB / RIP-relative).
    static bool SrDecodeMovRax(byte* p, ref int i, int baseReg, out int disp)
    {
        disp = -1;
        if (p[i] != 0x48 || p[i + 1] != 0x8B)
        {
            return false;
        }
        byte modrm = p[i + 2];
        int mod = modrm >> 6;
        int reg = (modrm >> 3) & 7;
        int rm = modrm & 7;
        if (reg != 0 || rm != baseReg || rm == 4)
        {
            return false;
        }
        if (mod == 1)
        {
            disp = (sbyte)p[i + 3];
            i += 4;
            return true;
        }
        if (mod == 2)
        {
            disp = *(int*)(p + i + 3);
            i += 7;
            return true;
        }
        if (mod == 0 && rm != 5)
        {
            disp = 0;
            i += 3;
            return true;
        }
        return false;
    }

    static string SrHex(nint addr, int n)
    {
        if (!SrReadable(addr, n))
        {
            return "<unreadable>";
        }
        System.Text.StringBuilder sb = new(n * 3);
        for (int i = 0; i < n; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }
            sb.Append(((byte*)addr)[i].ToString("X2"));
        }
        return sb.ToString();
    }

    static bool SrLooksLikeActor(nint actor)
    {
        if (actor == 0 || !SrReadable(actor, 8))
        {
            return false;
        }
        nint vt = *(nint*)actor;
        return vt >= _srModBase && vt < _srModBase + (nint)_srModSize;
    }

    static bool SrTryActorPos(nint actor, int builtOff, out float x, out float y, out float z)
    {
        x = 0;
        y = 0;
        z = 0;
        if (!SrPtr(actor + builtOff + SrLp.Built_StateVectorPtr, out nint svc) || svc == 0)
        {
            return false;
        }
        nint posAddr = svc + Sr.StateVector_Pos;
        if (!SrReadable(posAddr, 12))
        {
            return false;
        }
        float* p = (float*)posAddr;
        float fx = p[0];
        float fy = p[1];
        float fz = p[2];
        if (!SrFinite(fx) || !SrFinite(fy) || !SrFinite(fz))
        {
            return false;
        }
        if (!SrPlausibleWorld(fx, fy, fz))
        {
            return false;
        }
        x = fx;
        y = fy;
        z = fz;
        return true;
    }

    static bool SrInModuleCode(nint addr)
    {
        return addr >= _srText && addr < _srText + (nint)_srTextLen;
    }

    static bool SrPlausibleWorld(float x, float y, float z)
    {
        const float h = 30_000_100f;
        if (x < -h || x > h || z < -h || z > h)
        {
            return false;
        }
        return y > -4096f && y < 4096f;
    }

    static bool SrInit()
    {
        if (!SrGetModule("Minecraft.Windows.exe", out _srModBase, out _srModSize, out _srText, out _srTextLen))
        {
            Log.Write("selfreport: module/.text not found");
            return false;
        }
        nint hit = SrFind(Sr.SigWinMain);
        if (hit == 0)
        {
            Log.Write("selfreport: winMain signature not found in .text");
            return false;
        }
        _srWinMainSlot = SrRipRel(hit, Sr.SigWinMainDisp, Sr.SigWinMainLen);
        if (_srWinMainSlot == 0)
        {
            Log.Write("selfreport: winMain rip-resolve failed");
            return false;
        }
        Log.Write($"selfreport: module=0x{_srModBase:X} size=0x{_srModSize:X} winMain slot=0x{_srWinMainSlot:X}");
        return true;
    }

    static nint SrResolveClientInstance(bool trace)
    {
        if (!SrPtr(_srWinMainSlot, out nint winMain) || winMain == 0)
        {
            if (trace) { Log.Write("selfreport[trace]: winMain global null (menu/not loaded)"); }
            return 0;
        }
        if (!SrPtr(winMain + Sr.WinMain_PlatformGameCore, out nint pgc) || pgc == 0) { return 0; }
        if (!SrPtr(pgc + Sr.PlatformGameCore_Holder, out nint holder) || holder == 0) { return 0; }
        if (!SrPtr(holder + Sr.Holder_MinecraftGame, out nint mcGame) || mcGame == 0) { return 0; }
        nint map = mcGame + Sr.MinecraftGame_ClientMap;
        if (!SrPtr(map, out nint head) || head == 0) { return 0; }
        if (!SrPtr(head + Sr.MapNode_Left, out nint leftmost) || leftmost == 0) { return 0; }
        if (leftmost == head)
        {
            if (trace)
            {
                Log.Write("selfreport[trace]: client map empty (loading/transition)");
            }
            return 0;
        }
        if (!SrPtr(leftmost + Sr.MapNode_ClientInterface + Sr.ClientInterface_ClientInstance, out nint ci) || ci == 0) { return 0; }
        return ci;
    }

    static bool SrFinite(float f)
    {
        return !float.IsNaN(f) && !float.IsInfinity(f) && f > -1e9f && f < 1e9f;
    }

    static bool SrPtr(nint addr, out nint val)
    {
        val = 0;
        if (!SrReadable(addr, 8))
        {
            return false;
        }
        val = *(nint*)addr;
        return true;
    }

    static nint SrRipRel(nint insn, int dispOffset, int insnLen)
    {
        nint dispAddr = insn + dispOffset;
        if (!SrReadable(dispAddr, 4))
        {
            return 0;
        }
        int disp = *(int*)dispAddr;
        return insn + insnLen + (nint)disp;
    }

    // Vectorised: search for the pattern's longest run of fixed bytes, then check the full mask at each hit.
    static nint SrFind(string sig)
    {
        SrParse(sig, out byte[] pat, out byte[] mask);
        int patLen = pat.Length;
        if (patLen == 0 || _srText == 0 || _srTextLen < patLen || _srTextLen > int.MaxValue)
        {
            return 0;
        }
        int runAt = 0, runLen = 0;
        for (int i = 0; i < patLen;)
        {
            if (mask[i] == 0)
            {
                i++;
                continue;
            }
            int j = i;
            while (j < patLen && mask[j] != 0)
            {
                j++;
            }
            if (j - i > runLen)
            {
                runAt = i;
                runLen = j - i;
            }
            i = j;
        }
        if (runLen == 0)
        {
            return _srText;
        }
        var text = new ReadOnlySpan<byte>((void*)_srText, (int)_srTextLen);
        var run = new ReadOnlySpan<byte>(pat, runAt, runLen);
        int pos = runAt;
        while (pos <= text.Length - runLen)
        {
            int hit = text.Slice(pos).IndexOf(run);
            if (hit < 0)
            {
                return 0;
            }
            int start = pos + hit - runAt;
            pos += hit + 1;
            if (start < 0 || start > text.Length - patLen)
            {
                continue;
            }
            bool ok = true;
            for (int k = 0; k < patLen; k++)
            {
                if (mask[k] != 0 && text[start + k] != pat[k])
                {
                    ok = false;
                    break;
                }
            }
            if (ok)
            {
                return _srText + start;
            }
        }
        return 0;
    }

    static void SrParse(string sig, out byte[] pat, out byte[] mask)
    {
        string[] toks = sig.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        pat = new byte[toks.Length];
        mask = new byte[toks.Length];
        for (int i = 0; i < toks.Length; i++)
        {
            string t = toks[i];
            if (t == "?" || t == "??")
            {
                pat[i] = 0;
                mask[i] = 0;
            }
            else
            {
                pat[i] = Convert.ToByte(t, 16);
                mask[i] = 0xFF;
            }
        }
    }

    static bool SrGetModule(string module, out nint modBase, out long modSize, out nint textStart, out long textLen)
    {
        modBase = 0;
        modSize = 0;
        textStart = 0;
        textLen = 0;
        nint b = GetModuleHandleW(module);
        if (b == 0)
        {
            return false;
        }
        int lfanew = *(int*)(b + 0x3C);
        nint nt = b + lfanew;
        ushort numSec = *(ushort*)(nt + 6);
        ushort sizeOpt = *(ushort*)(nt + 20);
        modBase = b;
        modSize = *(uint*)(nt + 24 + 56);
        nint sec = nt + 24 + sizeOpt;
        for (int i = 0; i < numSec; i++)
        {
            nint sh = sec + i * 40;
            long name = *(long*)sh;
            if (name == 0x747865742E)
            {
                uint vsize = *(uint*)(sh + 8);
                uint vaddr = *(uint*)(sh + 12);
                textStart = b + (nint)vaddr;
                textLen = vsize;
                break;
            }
        }
        return textStart != 0 && modSize != 0;
    }

    static bool SrReadRegion(SrMbi mbi)
    {
        if (mbi.State != 0x1000)
        {
            return false;
        }
        if ((mbi.Protect & 0x101u) != 0)
        {
            return false;
        }
        uint prot = mbi.Protect & 0xFF;
        return prot == 0x02 || prot == 0x04 || prot == 0x08 || prot == 0x20 || prot == 0x40 || prot == 0x80;
    }

    // Readable regions seen during the current sample (cleared every sample, i.e. every 100 ms), so a walk
    // over many actors doesn't make a VirtualQuery system call for every field it reads.
    const int SrRegionCacheSize = 16;
    static readonly nint[] _srRegBase = new nint[SrRegionCacheSize];
    static readonly nint[] _srRegEnd = new nint[SrRegionCacheSize];
    static int _srRegCount;
    static int _srRegNext;
    static int _srRegOwner;

    static void SrRegionCacheReset() => _srRegCount = 0;

    static bool SrReadable(nint addr, int size)
    {
        if (addr <= 0x10000)
        {
            return false;
        }
        // Only the render thread (which resets the cache each sample) uses it.
        bool cacheable = Environment.CurrentManagedThreadId == _srRegOwner;
        if (cacheable)
        {
            for (int i = 0; i < _srRegCount; i++)
            {
                if (addr >= _srRegBase[i] && addr + size <= _srRegEnd[i])
                {
                    return true;
                }
            }
        }
        SrMbi mbi;
        if (VirtualQuery(addr, out mbi, (nuint)sizeof(SrMbi)) == 0)
        {
            return false;
        }
        if (!SrReadRegion(mbi))
        {
            return false;
        }
        nint regionEnd = mbi.BaseAddress + mbi.RegionSize;
        if (cacheable)
        {
            int slot = _srRegCount < SrRegionCacheSize ? _srRegCount++ : (_srRegNext++ % SrRegionCacheSize);
            _srRegBase[slot] = mbi.BaseAddress;
            _srRegEnd[slot] = regionEnd;
        }
        return addr + size <= regionEnd;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SrMbi
    {
        public nint BaseAddress;
        public nint AllocationBase;
        public uint AllocationProtect;
        public uint Alignment1;
        public nint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
        public uint Alignment2;
    }

    [DllImport("kernel32")]
    static extern nuint VirtualQuery(nint lpAddress, out SrMbi lpBuffer, nuint dwLength);
}
