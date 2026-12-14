#if BVC_DIAG
// Version-port diagnostics. Compiled only with -p:BvcDiag=true (defines BVC_DIAG).
// Read-only: walks the self-report chain and dumps candidate offsets / vtable slots to
// %LOCALAPPDATA%\BedrockVoiceChat\diag.log. It never calls into game code.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    // MSVC std::map node layout, for the client-map scan below.
    const int MapNode_Left = 0x00;
    const int MapNode_Right = 0x10;
    const int MapNode_IsNil = 0x19;

    static long _dgNextChain;
    static int _dgChainDumps;
    static long _dgFirstCi;
    static int _dgDumps;
    static readonly long[] DgDumpAt = { 8_000, 30_000, 90_000 };

    static void DiagTick(nint ci, long now)
    {
        try
        {
            if (ci == 0)
            {
                _dgFirstCi = 0;
                if (now >= _dgNextChain && _dgChainDumps < 6)
                {
                    _dgNextChain = now + 10_000;
                    _dgChainDumps++;
                    DiagChain();
                }
                return;
            }
            if (_dgFirstCi == 0)
            {
                _dgFirstCi = now;
            }
            if (_dgDumps < DgDumpAt.Length && now - _dgFirstCi >= DgDumpAt[_dgDumps])
            {
                _dgDumps++;
                DiagDump(ci, _dgDumps);
            }
        }
        catch (Exception ex)
        {
            DgWrite("diag error: " + ex);
        }
    }

    // ---- chain walk (runs while ClientInstance does not resolve) ----

    static void DiagChain()
    {
        StringBuilder sb = new();
        sb.AppendLine($"==== chain walk (ci unresolved)  module=0x{_srModBase:X} winMainSlot rva=0x{_srWinMainSlot - _srModBase:X}");
        if (!SrPtr(_srWinMainSlot, out nint winMain) || winMain == 0)
        {
            sb.AppendLine("winMain global = null (main menu / not loaded yet?)");
            DgWrite(sb.ToString());
            return;
        }
        sb.AppendLine($"winMain      0x{winMain:X} {DgVt(winMain)}");
        DgPtrs(sb, "winMain", winMain, 0, 0x40);
        if (!SrPtr(winMain + Sr.WinMain_PlatformGameCore, out nint pgc) || pgc == 0) { sb.AppendLine("pgc null"); DgWrite(sb.ToString()); return; }
        sb.AppendLine($"pgc @+0x{Sr.WinMain_PlatformGameCore:X}  0x{pgc:X} {DgVt(pgc)}");
        DgPtrs(sb, "pgc", pgc, 0, 0x60);
        if (!SrPtr(pgc + Sr.PlatformGameCore_Holder, out nint holder) || holder == 0) { sb.AppendLine("holder null"); DgWrite(sb.ToString()); return; }
        sb.AppendLine($"holder @+0x{Sr.PlatformGameCore_Holder:X}  0x{holder:X} {DgVt(holder)}");
        DgPtrs(sb, "holder", holder, 0, 0x80);
        if (!SrPtr(holder + Sr.Holder_MinecraftGame, out nint mcGame) || mcGame == 0) { sb.AppendLine("mcGame null"); DgWrite(sb.ToString()); return; }
        sb.AppendLine($"mcGame @+0x{Sr.Holder_MinecraftGame:X}  0x{mcGame:X} {DgVt(mcGame)}");

        // Look for std::map heads (head node: left/parent/right pointers, isNil byte at +0x19 == 1)
        // near the old client-map offset.
        sb.AppendLine($"std::map candidates in mcGame +0x700..0xD00 (old ClientMap = 0x{Sr.MinecraftGame_ClientMap:X}):");
        for (int off = 0x700; off <= 0xD00; off += 8)
        {
            if (!SrPtr(mcGame + off, out nint head) || head == 0 || !SrReadable(head, 0x40))
            {
                continue;
            }
            byte isNil = *(byte*)(head + MapNode_IsNil);
            if (isNil != 1)
            {
                continue;
            }
            nint left = *(nint*)(head + MapNode_Left);
            nint right = *(nint*)(head + MapNode_Right);
            ulong size = SrReadable(mcGame + off + 8, 8) ? *(ulong*)(mcGame + off + 8) : 0;
            if (size > 64)
            {
                continue;
            }
            string ciInfo = "";
            if (left != head && left != 0 && SrPtr(left + Sr.MapNode_ClientInterface + Sr.ClientInterface_ClientInstance, out nint c) && c != 0)
            {
                ciInfo = $" -> leftmost+0x{Sr.MapNode_ClientInterface:X}+0x{Sr.ClientInterface_ClientInstance:X} = 0x{c:X} {DgVt(c)}";
            }
            sb.AppendLine($"  +0x{off:X}: head=0x{head:X} size={size} left=0x{left:X} right=0x{right:X}{ciInfo}");
        }
        DgWrite(sb.ToString());
    }

    // ---- full dump (runs once ClientInstance resolves, 3 times) ----

    static void DiagDump(nint ci, int pass)
    {
        StringBuilder sb = new();
        sb.AppendLine($"==== dump #{pass}  module=0x{_srModBase:X} size=0x{_srModSize:X} gamertag='{_gamertag}' localName='{_localName}'");
        sb.AppendLine($"ClientInstance 0x{ci:X} {DgVt(ci)}");

        // 1) ClientInstance vtable: decode field getters, test each for an actor-like result.
        List<nint> actors = new();
        if (SrPtr(ci, out nint civt) && civt != 0)
        {
            sb.AppendLine($"ClientInstance vtable rva 0x{civt - _srModBase:X}; slots 0x00..0x5F:");
            for (int slot = 0; slot < 0x60; slot++)
            {
                if (!SrPtr(civt + slot * 8, out nint fn) || fn == 0 || !SrInModuleCode(fn))
                {
                    sb.AppendLine($"  [0x{slot:X2}] <not code>");
                    continue;
                }
                string line = $"  [0x{slot:X2}] rva 0x{fn - _srModBase:X8}  {SrHex(fn, 12)}";
                if (SrDecodeGetter(fn, out int d1, out int d2))
                {
                    line += d2 >= 0 ? $"  GETTER [ci+0x{d1:X}]+0x{d2:X}" : $"  GETTER [ci+0x{d1:X}]";
                    nint v = 0;
                    bool ok = SrPtr(ci + d1, out v) && (d2 < 0 || (v != 0 && SrPtr(v + d2, out v)));
                    if (ok)
                    {
                        line += $" = 0x{v:X} {DgVt(v)}";
                        if (SrLooksLikeActor(v))
                        {
                            line += "  <ACTOR-LIKE>";
                            if (!actors.Contains(v))
                            {
                                actors.Add(v);
                            }
                        }
                    }
                }
                sb.AppendLine(line);
            }
        }

        // 2) Each actor candidate: position offset scan + strings + Level candidates.
        foreach (nint a in actors)
        {
            sb.AppendLine($"-- actor candidate 0x{a:X} {DgVt(a)}");
            sb.AppendLine("   builtInComponents scan (+0x180..0x400) -> *ptr = Vec3:");
            for (int off = 0x180; off <= 0x400; off += 8)
            {
                if (SrTryActorPos(a, off, out float x, out float y, out float z) && !(x == 0f && y == 0f && z == 0f))
                {
                    sb.AppendLine($"     +0x{off:X}: ({x:0.00}, {y:0.00}, {z:0.00})");
                }
            }
            sb.AppendLine("   strings in actor +0x0..0x1400:");
            DgStrings(sb, a, 0, 0x1400, "     ");
            sb.AppendLine("   object pointers in actor +0x180..0x300 (Level candidates) and their strings +0x180..0x400:");
            for (int off = 0x180; off <= 0x300; off += 8)
            {
                if (!SrPtr(a + off, out nint obj) || obj == 0 || !SrLooksLikeActor(obj))
                {
                    continue;
                }
                sb.AppendLine($"     +0x{off:X}: 0x{obj:X} {DgVt(obj)}");
                DgStrings(sb, obj, 0x180, 0x400, "         ");
            }
            sb.AppendLine("   skin-region object pointers (+0xA00..0xC00):");
            DgPtrs(sb, "actor", a, 0xA00, 0xC00);
        }

        // 3) ClientInstance strings (server ip) and object pointers (camera chain).
        sb.AppendLine($"strings in ClientInstance +0x0..0x1000 (old ServerIp = 0x{ClientInstance_ServerIp:X}):");
        DgStrings(sb, ci, 0, 0x1000, "  ");
        sb.AppendLine($"object pointers in ClientInstance +0x180..0x240 (old Minecraft=0x{Camera_CiMinecraft:X}, LevelRenderer=0x{Camera_CiLevelRenderer:X}):");
        DgPtrs(sb, "ci", ci, 0x180, 0x240);

        // 4) Level vtable around the old getActorList slot.
        if (actors.Count > 0 && SrPtr(actors[0] + Actor_Level, out nint level) && level != 0 && SrPtr(level, out nint lvt) && lvt != 0)
        {
            sb.AppendLine($"Level? (actor+0x{Actor_Level:X}) 0x{level:X} vtable rva 0x{lvt - _srModBase:X}; slots 0x138..0x158 (old getActorList = 0x{Level_GetActorListSlot:X}):");
            for (int slot = 0x138; slot <= 0x158; slot++)
            {
                if (SrPtr(lvt + slot * 8, out nint fn) && fn != 0 && SrInModuleCode(fn))
                {
                    sb.AppendLine($"  [0x{slot:X3}] rva 0x{fn - _srModBase:X8}  {SrHex(fn, 16)}");
                }
            }
        }

        DgWrite(sb.ToString());
    }

    // ---- helpers ----

    static string DgVt(nint obj)
    {
        if (obj == 0 || !SrReadable(obj, 8))
        {
            return "";
        }
        nint vt = *(nint*)obj;
        return vt >= _srModBase && vt < _srModBase + (nint)_srModSize ? $"[vt rva 0x{vt - _srModBase:X}]" : "";
    }

    static void DgPtrs(StringBuilder sb, string label, nint obj, int from, int to)
    {
        for (int off = from; off < to; off += 8)
        {
            if (SrPtr(obj + off, out nint v) && v != 0)
            {
                string vt = DgVt(v);
                if (vt.Length > 0)
                {
                    sb.AppendLine($"    {label}+0x{off:X}: 0x{v:X} {vt}");
                }
            }
        }
    }

    static void DgStrings(StringBuilder sb, nint obj, int from, int to, string indent)
    {
        for (int off = from; off < to; off += 8)
        {
            if (DgTryStr(obj + off, out string s))
            {
                sb.AppendLine($"{indent}+0x{off:X}: \"{s}\"");
            }
        }
    }

    // MSVC std::string: 16-byte SSO buffer / heap ptr, size @+0x10, capacity @+0x18.
    static bool DgTryStr(nint addr, out string s)
    {
        s = "";
        if (!SrReadable(addr, 0x20))
        {
            return false;
        }
        ulong len = *(ulong*)(addr + 0x10);
        ulong cap = *(ulong*)(addr + 0x18);
        if (len < 2 || len > 96 || cap < len || cap > 0x10000 || (len > 15 && cap < 16) || (len <= 15 && cap != 15 && cap < 16))
        {
            return false;
        }
        nint data = cap <= 15 ? addr : *(nint*)addr;
        if (!SrReadable(data, (int)len + 1))
        {
            return false;
        }
        byte* p = (byte*)data;
        for (int i = 0; i < (int)len; i++)
        {
            if (p[i] < 0x20 || p[i] > 0x7E)
            {
                return false;
            }
        }
        s = Encoding.ASCII.GetString(p, (int)len);
        return true;
    }

    static void DgWrite(string text)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BedrockVoiceChat");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "diag.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
#endif
