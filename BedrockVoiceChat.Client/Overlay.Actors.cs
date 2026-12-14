using System;
using System.Collections.Generic;
using System.Text;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    const int Level_GetActorListSlot = 0x145;
    // Level::getActorList (1.26.70: rva 0x2B25100). It walks the same container we read, so it
    // self-describes the container offset (disp32 at +0x1A) and the handle->Actor* resolver it calls.
    const string SigGetActorListBody = "55 41 56 56 57 53 48 83 EC 40 48 8D 6C 24 40 48 C7 45 F8 FE FF FF FF 48 8B B1 ? ? ? ? 0F 57 C0 0F 11 02 48 89 55 F0 48 C7 42 10 00 00 00 00 48 8B 5E 10";
    const int GetActorList_ContainerDisp = 0x1A;
    // mov rdx,[r14+10h]; mov rcx,rsi; xor r8d,r8d; call resolve  ->  resolve(container, handle, 0)
    const string SigResolveCall = "49 8B 56 10 48 89 F1 45 31 C0 E8";
    const int ActorContainer_Head = 0x10;
    const int ActorNode_Next = 0x00;
    const int ActorNode_Handle = 0x10;
    const int Actor_TypeId = 0x210;
    const int Actor_TypeId2 = 0x268; // 1.26.62: 0x260

    static bool _actorsDisabled;
    static bool _instanceReady;
    static long _actorsNextBeat;
    static long _gateLogNext;
    static string _instanceSig = "";
    static readonly HashSet<string> _instanceNames = new(StringComparer.OrdinalIgnoreCase);
    static readonly object _instanceLock = new();

    static nint _actorResolveFn;
    static int _actorContainerOff;

    // Locate Level::getActorList in the Level vtable (expected slot first, then a scan) and read
    // the container offset + resolver out of its code. Nothing is called here.
    static bool SrResolveActorList(nint levelVt)
    {
        nint fn = 0;
        int slot = -1;
        if (SrPtr(levelVt + Level_GetActorListSlot * 8, out nint f) && f != 0 && SrInModuleCode(f) && SrMatchAt(f, SigGetActorListBody))
        {
            fn = f;
            slot = Level_GetActorListSlot;
        }
        else
        {
            for (int s = 0x100; s < 0x200 && fn == 0; s++)
            {
                if (SrPtr(levelVt + (nint)s * 8, out f) && f != 0 && SrInModuleCode(f) && SrMatchAt(f, SigGetActorListBody))
                {
                    fn = f;
                    slot = s;
                }
            }
        }
        if (fn == 0)
        {
            Log.Write("actors: getActorList not found in Level vtable (signature miss); enum disabled");
            return false;
        }
        int containerOff = *(int*)(fn + GetActorList_ContainerDisp);
        nint call = 0;
        for (int i = 0x30; i < 0x100 && call == 0; i++)
        {
            if (SrMatchAt(fn + i, SigResolveCall))
            {
                call = fn + i + 10;
            }
        }
        if (call == 0)
        {
            Log.Write($"actors: resolve call not found in getActorList (rva 0x{fn - _srModBase:X}); enum disabled");
            return false;
        }
        nint resolve = call + 5 + *(int*)(call + 1);
        if (!SrInModuleCode(resolve) || containerOff <= 0 || containerOff > 0x2000)
        {
            Log.Write($"actors: implausible resolve 0x{resolve:X} / container 0x{containerOff:X}; enum disabled");
            return false;
        }
        _actorContainerOff = containerOff;
        _actorResolveFn = resolve;
        Log.Write($"actors: getActorList slot 0x{slot:X} rva 0x{fn - _srModBase:X}, container +0x{containerOff:X}, resolve rva 0x{resolve - _srModBase:X}");
        return true;
    }

    // Servers decorate the displayed name, e.g. Hive: "§7Name\n§9<glyph> 11.2K Games Played".
    // Keep the first line, drop §-format codes (UTF-8 C2 A7 + code char) and non-ASCII glyphs.
    static bool SrReadPlayerNameClean(nint addr, out string clean)
    {
        clean = "";
        if (!SrReadable(addr, 0x20))
        {
            return false;
        }
        ulong len = *(ulong*)(addr + 0x10);
        ulong cap = *(ulong*)(addr + 0x18);
        if (len < 1 || len > 256 || cap < len || cap > 0x10000)
        {
            return false;
        }
        nint data = cap <= 15 ? addr : *(nint*)addr;
        if (!SrReadable(data, (int)len))
        {
            return false;
        }
        byte* p = (byte*)data;
        StringBuilder sb = new();
        for (int i = 0; i < (int)len; i++)
        {
            byte b = p[i];
            if (b == (byte)'\n')
            {
                break;
            }
            if (b == 0xC2 && i + 2 < (int)len && p[i + 1] == 0xA7)
            {
                i += 2;
                continue;
            }
            if (b >= 0x20 && b < 0x7F)
            {
                sb.Append((char)b);
            }
        }
        clean = sb.ToString().Trim();
        return clean.Length > 0;
    }

    static void ResetInstance()
    {
        _instanceReady = false;
        lock (_instanceLock)
        {
            _instanceNames.Clear();
        }
    }

    // The actor scan is spread over several samples (each in a different frame) so a busy server never
    // costs one frame more than a millisecond or so: SrActorsBegin snapshots the entity handles (a cheap
    // list walk), then SrActorsStep resolves a batch of them per sample. Resolving by handle is safe across
    // frames: an entity that has gone in the meantime just resolves to nothing.
    const int ActorsPerStep = 24;

    static readonly List<ulong> _acHandles = new();
    static readonly HashSet<string> _acNames = new(StringComparer.OrdinalIgnoreCase);
    static int _acPos = -1; // -1: no scan in progress
    static nint _acContainer;
    static nint _acLp;
    static bool _acSelf;
    static int _acPlayers;
    static bool _acLog;

    static bool SrActorsScanning => _acPos >= 0;

    static bool SrActorsTarget(nint ci, out nint lp, out nint container)
    {
        lp = 0;
        container = 0;
        if (_actorsDisabled)
        {
            return false;
        }
        lp = SrCallGetLocalPlayer(ci, _srLpIndex, false);
        if (lp == 0 || !SrPtr(lp + Actor_Level, out nint level) || level == 0 || !SrPtr(level, out nint vt) || vt == 0)
        {
            return false;
        }
        if (_actorResolveFn == 0 && !SrResolveActorList(vt))
        {
            _actorsDisabled = true;
            return false;
        }
        return SrPtr(level + _actorContainerOff, out container) && container != 0 && SrReadable(container, 0x40);
    }

    static void SrActorsBegin(nint ci, bool log)
    {
        _acPos = -1;
        try
        {
            if (!SrActorsTarget(ci, out nint lp, out nint container))
            {
                return;
            }
            if (!SrPtr(container + ActorContainer_Head, out nint sentinel) || sentinel == 0 || !SrPtr(sentinel, out nint node) || node == 0)
            {
                return;
            }
            _acHandles.Clear();
            while (node != sentinel && _acHandles.Count < 1024)
            {
                if (!SrReadable(node, 0x18))
                {
                    break;
                }
                ulong handle = *(ulong*)(node + ActorNode_Handle);
                nint next = *(nint*)(node + ActorNode_Next);
                if (handle != 0)
                {
                    _acHandles.Add(handle);
                }
                if (next == 0)
                {
                    break;
                }
                node = next;
            }
            _acNames.Clear();
            _acContainer = container;
            _acLp = lp;
            _acSelf = false;
            _acPlayers = 0;
            _acLog = log;
            _acPos = 0;
        }
        catch (Exception ex)
        {
            Log.Write("actors error: " + ex.Message);
        }
    }

    // Resolves the next batch; publishes the result when the snapshot is done.
    static void SrActorsStep(nint ci)
    {
        if (_acPos < 0)
        {
            return;
        }
        try
        {
            // The world can change between samples: start again next cycle if it did.
            if (!SrActorsTarget(ci, out nint lp, out nint container) || container != _acContainer || lp != _acLp)
            {
                _acPos = -1;
                return;
            }
            var resolve = (delegate* unmanaged[Thiscall]<nint, ulong, int, nint>)_actorResolveFn;
            int stop = Math.Min(_acHandles.Count, _acPos + ActorsPerStep);
            for (; _acPos < stop; _acPos++)
            {
                nint actor = resolve(container, _acHandles[_acPos], 0);
                if (actor == 0 || !SrLooksLikeActor(actor))
                {
                    continue;
                }
                bool isSelf = actor == lp;
                if (isSelf)
                {
                    _acSelf = true;
                }
                if (isSelf || SrActorIsPlayer(actor))
                {
                    _acPlayers++;
                    if (SrReadPlayerNameClean(actor + Actor_LocalName, out string pname))
                    {
                        _acNames.Add(pname);
                    }
                }
            }
            if (_acPos >= _acHandles.Count)
            {
                SrActorsPublish();
                _acPos = -1;
            }
        }
        catch (Exception ex)
        {
            _acPos = -1;
            Log.Write("actors error: " + ex.Message);
        }
    }

    static void SrActorsPublish()
    {
        if (_localName.Length > 0)
        {
            _acNames.Add(_localName);
        }
        lock (_instanceLock)
        {
            _instanceNames.Clear();
            foreach (string n in _acNames)
            {
                _instanceNames.Add(n);
            }
        }
        _instanceReady = _acSelf;

        long nowBeat = Environment.TickCount64;
        string sig = _acSelf + "|" + _acPlayers + "|" + _acNames.Count;
        if (_acLog || sig != _instanceSig || nowBeat >= _actorsNextBeat)
        {
            _instanceSig = sig;
            _actorsNextBeat = nowBeat + 5000;
            StringBuilder sb = new();
            int shown = 0;
            foreach (string n in _acNames)
            {
                if (shown++ > 0)
                {
                    sb.Append(", ");
                }
                sb.Append(n);
                if (shown >= 16)
                {
                    sb.Append(", ...");
                    break;
                }
            }
            Log.Write($"actors: nodes={_acHandles.Count} players={_acPlayers} named={_acNames.Count} self={_acSelf} [{sb}]");
        }
    }

    static bool SrActorIsPlayer(nint actor)
    {
        if (SrTryReadStdString(actor + Actor_TypeId2, out string t2, 128) && IsPlayerTypeId(t2))
        {
            return true;
        }
        if (SrTryReadStdString(actor + Actor_TypeId, out string t1, 128) && IsPlayerTypeId(t1))
        {
            return true;
        }
        return false;
    }

    // 1.26.70 stores "minecraft:player.0.<uuid>" (55 chars) or "minecraft:player.0.persona-<id>-<n>"
    // here instead of the bare identifier, so the reader needs a longer limit than the default 48.
    static bool IsPlayerTypeId(string t)
    {
        const string P = "minecraft:player";
        return t.StartsWith(P, StringComparison.Ordinal) && (t.Length == P.Length || t[P.Length] == '.' || t[P.Length] == '<');
    }

    static bool InstancePresent(string peerName)
    {
        if (!_instanceReady)
        {
            return true;
        }
        if (peerName.Length == 0)
        {
            return true;
        }
        lock (_instanceLock)
        {
            if (_instanceNames.Count == 0)
            {
                return true;
            }
            if (_instanceNames.Contains(peerName))
            {
                return true;
            }
            foreach (string n in _instanceNames)
            {
                if (n.StartsWith(peerName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        return false;
    }
}
