using System;
using System.Diagnostics;
using System.Text;

namespace BedrockVoiceChat.Client;

// One-line health check of every version-sensitive feature, written ~15s after joining a world
// (and again on each new world), so after a Minecraft update the log shows at a glance what broke.
internal static unsafe partial class Overlay
{
    const long HealthDelayMs = 15_000;
    const long HealthNoWorldMs = 90_000;

    static long _hcWorldSince;
    static bool _hcLogged;
    static bool _hcNoWorldLogged;
    static long _hcStart;
    static bool _hcLocalPlayer;
    static string _hcServerIp = "";
    static string? _hcGameVersion;

    // Called every sample while a ClientInstance resolves (i.e. in a world).
    static void HealthInWorld(long now)
    {
        if (_hcWorldSince == 0)
        {
            _hcWorldSince = now;
        }
        if (_hcLogged || now - _hcWorldSince < HealthDelayMs)
        {
            return;
        }
        _hcLogged = true;
        try
        {
            // Cursor / mouse-feed scans normally run on first menu open; they only read .text, so run them now.
            EnsureCursorFns();
            EnsureInputPatch();

            bool actors = _actorResolveFn != 0 && !_actorsDisabled;
            StringBuilder sb = new("health: ");
            sb.Append("game=").Append(GameVersion());
            Hc(sb, "chain", true);
            Hc(sb, "localPlayer", _hcLocalPlayer, $"slot 0x{_srLpIndex:X}");
            Hc(sb, "position", _srFirstGood);
            Hc(sb, "worldKey", _worldKey.Length > 0);
            Hc(sb, "serverIp", _hcServerIp.Length > 0);
            Hc(sb, "localName", _localName.Length > 0);
            Hc(sb, "actors", actors && _instanceReady, actors ? "" : "disabled");
            Hc(sb, "skin", _skFirstGood);
            Hc(sb, "cursor", _fnGrabCursor != 0 && _fnReleaseCursor != 0);
            Hc(sb, "mouseFeed", _mouseFeedReady);
            Log.Write(sb.ToString());
        }
        catch (Exception ex)
        {
            Log.Write("health error: " + ex.Message);
        }
    }

    // Called every sample while no ClientInstance resolves (menu, loading, or a broken chain).
    static void HealthNoWorld(long now)
    {
        if (_hcStart == 0)
        {
            _hcStart = now;
        }
        if (_hcNoWorldLogged || _hcWorldSince != 0 || now - _hcStart < HealthNoWorldMs)
        {
            return;
        }
        _hcNoWorldLogged = true;
        Log.Write($"health: game={GameVersion()} winMain={(_srReady ? "ok" : "FAIL")} chain=not resolved after {HealthNoWorldMs / 1000}s " +
                  "(normal on the main menu; if you are in a world, the ClientInstance chain offsets broke)");
    }

    static void HealthResetWorld()
    {
        _hcWorldSince = 0;
        _hcLogged = false;
    }

    static void Hc(StringBuilder sb, string name, bool ok, string note = "")
    {
        sb.Append(' ').Append(name).Append('=').Append(ok ? "ok" : "FAIL");
        if (note.Length > 0)
        {
            sb.Append('(').Append(note).Append(')');
        }
    }

    static string GameVersion()
    {
        if (_hcGameVersion != null)
        {
            return _hcGameVersion;
        }
        try
        {
            string? path = Environment.ProcessPath;
            _hcGameVersion = path != null ? FileVersionInfo.GetVersionInfo(path).FileVersion ?? "?" : "?";
        }
        catch
        {
            _hcGameVersion = "?";
        }
        return _hcGameVersion;
    }
}
