using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BedrockVoiceChat.Launcher;

internal static unsafe class SystemInfo
{
    // "Windows 11 (build 26300)" or "Linux (Wine 9.22)".
    public static string Platform()
    {
        string? wine = WineVersion();
        if (wine != null)
        {
            string host = WineHost() switch
            {
                "Linux" => "Linux",
                "Darwin" => "macOS",
                null or "" => "Linux/macOS",
                string other => other,
            };
            return $"{host} (Wine {wine})";
        }

        var v = new OSVERSIONINFOW { dwOSVersionInfoSize = (uint)sizeof(OSVERSIONINFOW) };
        if (RtlGetVersion(ref v) == 0)
        {
            string name = v.dwMajorVersion == 10 && v.dwBuildNumber >= 22000 ? "Windows 11" : $"Windows {v.dwMajorVersion}";
            return $"{name} (build {v.dwBuildNumber})";
        }
        return "Windows";
    }

    // "Minecraft 1.26.70.3" / "Minecraft Preview 1.27.0.22".
    public static string GameVersion(Process game, out bool preview)
    {
        preview = false;
        try
        {
            string? path = game.MainModule?.FileName;
            if (path != null)
            {
                preview = path.Contains("MinecraftWindowsBeta", StringComparison.OrdinalIgnoreCase)
                          || path.Contains("Preview", StringComparison.OrdinalIgnoreCase);
                string? ver = FileVersionInfo.GetVersionInfo(path).FileVersion;
                return $"Minecraft{(preview ? " Preview" : "")} {ver ?? "(unknown version)"}";
            }
        }
        catch
        {
        }
        return "Minecraft (unknown version)";
    }

    static string? WineVersion()
    {
        nint ntdll = GetModuleHandleW("ntdll.dll");
        if (ntdll == 0 || !NativeLibrary.TryGetExport(ntdll, "wine_get_version", out nint fn))
        {
            return null;
        }
        try
        {
            return Marshal.PtrToStringAnsi(((delegate* unmanaged<nint>)fn)());
        }
        catch
        {
            return "";
        }
    }

    static string? WineHost()
    {
        nint ntdll = GetModuleHandleW("ntdll.dll");
        if (ntdll == 0 || !NativeLibrary.TryGetExport(ntdll, "wine_get_host_version", out nint fn))
        {
            return null;
        }
        try
        {
            nint sys = 0, rel = 0;
            ((delegate* unmanaged<nint*, nint*, void>)fn)(&sys, &rel);
            return sys != 0 ? Marshal.PtrToStringAnsi(sys) : null;
        }
        catch
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct OSVERSIONINFOW
    {
        public uint dwOSVersionInfoSize, dwMajorVersion, dwMinorVersion, dwBuildNumber, dwPlatformId;
        public fixed char szCSDVersion[128];
    }

    [DllImport("ntdll.dll")]
    static extern int RtlGetVersion(ref OSVERSIONINFOW info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern nint GetModuleHandleW(string name);
}
