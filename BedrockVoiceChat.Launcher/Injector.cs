using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace BedrockVoiceChat.Launcher;

internal static class Injector
{
    public const string ProcessName = "Minecraft.Windows";
    public const string ClientDllName = "BedrockVoiceChat.Client.dll";

    // A freshly started game is injected once its window is up and its graphics (d3d12/dxgi) are loaded,
    // plus a short settle time. After MaxWait it is injected regardless.
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);
    static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);
    static DateTime _graphicsSince;

    public static Process? FindGame()
    {
        Process[] all = Process.GetProcessesByName(ProcessName);
        Process? game = all.FirstOrDefault(p => !p.HasExitedSafe());
        foreach (Process p in all)
        {
            if (p != game)
            {
                p.Dispose();
            }
        }
        return game;
    }

    public static bool HasExitedSafe(this Process p)
    {
        try
        {
            return p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    // True if any copy of the client DLL is already loaded (a second copy would start a second overlay).
    public static bool IsLoaded(Process p)
    {
        try
        {
            p.Refresh();
            return p.Modules.Cast<ProcessModule>().Any(m => string.Equals(m.ModuleName, ClientDllName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    public static bool IsReady(Process p)
    {
        TimeSpan age;
        try
        {
            age = DateTime.Now - p.StartTime;
        }
        catch
        {
            return true;
        }
        if (age >= MaxWait)
        {
            return true;
        }
        p.Refresh();
        if (p.MainWindowHandle == 0 || !HasGraphics(p))
        {
            _graphicsSince = default;
            return false;
        }
        if (_graphicsSince == default)
        {
            _graphicsSince = DateTime.Now;
        }
        return DateTime.Now - _graphicsSince >= Settle;
    }

    static bool HasGraphics(Process p)
    {
        try
        {
            return p.Modules.Cast<ProcessModule>().Any(m =>
                string.Equals(m.ModuleName, "d3d12.dll", StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.ModuleName, "dxgi.dll", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    public static void Inject(Process proc, string dllPath)
    {
        nint hProc = Native.OpenProcess(Native.PROCESS_ALL_ACCESS, false, proc.Id);
        if (hProc == 0)
        {
            throw new InjectException($"Couldn't open Minecraft (error {Marshal.GetLastWin32Error()}).",
                "If Minecraft is running as administrator, run the launcher as administrator too.");
        }

        try
        {
            byte[] pathBytes = Encoding.Unicode.GetBytes(dllPath + "\0");
            nint remotePath = Native.VirtualAllocEx(hProc, 0, (nuint)pathBytes.Length, Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
            if (remotePath == 0 || !Native.WriteProcessMemory(hProc, remotePath, pathBytes, (nuint)pathBytes.Length, out _))
            {
                throw new InjectException($"Couldn't write into Minecraft's memory (error {Marshal.GetLastWin32Error()}).");
            }

            nint loadLibrary = Native.GetProcAddress(Native.GetModuleHandleW("kernel32.dll"), "LoadLibraryW");
            bool loaded = RunRemote(hProc, loadLibrary, remotePath, 30_000);
            Native.VirtualFreeEx(hProc, remotePath, 0, Native.MEM_RELEASE);
            if (!loaded)
            {
                throw new InjectException("Minecraft took too long to load the mod.");
            }

            proc.Refresh();
            ProcessModule? module = proc.Modules.Cast<ProcessModule>()
                .FirstOrDefault(m => string.Equals(m.FileName, dllPath, StringComparison.OrdinalIgnoreCase));
            if (module is null)
            {
                throw new InjectException("Minecraft refused to load the mod.",
                    "Keep BedrockVoiceChat.Client.dll next to cimgui.dll, ImGuiImpl.dll and rnnoise.dll, and check that your antivirus hasn't removed any of them.");
            }

            nint local = Native.LoadLibraryExW(dllPath, 0, Native.DONT_RESOLVE_DLL_REFERENCES);
            nint localInit = local != 0 ? Native.GetProcAddress(local, "Init") : 0;
            if (local != 0)
            {
                Native.FreeLibrary(local);
            }
            if (localInit == 0)
            {
                throw new InjectException("The mod's Init export is missing.", "BedrockVoiceChat.Client.dll may be damaged or the wrong file.");
            }

            // Init only starts a thread and returns, so this is quick.
            RunRemote(hProc, module.BaseAddress + (localInit - local), 0, 10_000);
        }
        finally
        {
            Native.CloseHandle(hProc);
        }
    }

    static bool RunRemote(nint hProc, nint start, nint param, uint timeoutMs)
    {
        nint thread = Native.CreateRemoteThread(hProc, 0, 0, start, param, 0, out _);
        if (thread == 0)
        {
            throw new InjectException($"Couldn't start a thread in Minecraft (error {Marshal.GetLastWin32Error()}).");
        }
        try
        {
            return Native.WaitForSingleObject(thread, timeoutMs) == 0;
        }
        finally
        {
            Native.CloseHandle(thread);
        }
    }
}

internal sealed class InjectException(string message, string? hint = null) : Exception(message)
{
    public string? Hint { get; } = hint;
}

internal static class Native
{
    public const uint PROCESS_ALL_ACCESS = 0x1F0FFF;
    public const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000;
    public const uint PAGE_READWRITE = 0x04;
    public const uint DONT_RESOLVE_DLL_REFERENCES = 0x1;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern nint VirtualAllocEx(nint hProc, nint addr, nuint size, uint type, uint protect);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool VirtualFreeEx(nint hProc, nint addr, nuint size, uint type);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool WriteProcessMemory(nint hProc, nint addr, byte[] buf, nuint size, out nuint written);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern nint CreateRemoteThread(nint hProc, nint attrs, nuint stack, nint start, nint param, uint flags, out uint tid);
    [DllImport("kernel32.dll")]
    public static extern uint WaitForSingleObject(nint handle, uint ms);
    [DllImport("kernel32.dll")]
    public static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern nint GetModuleHandleW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    public static extern nint GetProcAddress(nint module, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint LoadLibraryExW(string path, nint file, uint flags);
    [DllImport("kernel32.dll")]
    public static extern bool FreeLibrary(nint module);
}
