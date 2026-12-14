using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    const string PayloadPrefix = "payload/";

    static string? _payloadDir;

    static void EnsurePayload()
    {
        try
        {
            Assembly asm = typeof(Overlay).Assembly;
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BedrockVoiceChat", "runtime");
            Directory.CreateDirectory(dir);

            string marker = Path.Combine(dir, ".build");
            string mvid = asm.ManifestModule.ModuleVersionId.ToString("N");
            bool fresh = true;
            try
            {
                fresh = !File.Exists(marker) || File.ReadAllText(marker).Trim() != mvid;
            }
            catch
            {
            }

            int extracted = ExtractPayload(asm, dir, fresh);

            if (fresh)
            {
                try
                {
                    File.WriteAllText(marker, mvid);
                }
                catch
                {
                }
            }

            _payloadDir = dir;
            SetDllDirectoryW(dir);
            LoadNative(dir, "vcruntime140.dll");
            LoadNative(dir, "vcruntime140_1.dll");
            LoadNative(dir, "cimgui.dll");
            LoadNative(dir, "ImGuiImpl.dll");
            LoadNative(dir, "rnnoise.dll");
            LoadNative(dir, "speexdsp.dll");
            Log.Write($"payload ready at {dir} ({(fresh ? "extracted " + extracted : "cached")})");
        }
        catch (Exception ex)
        {
            Log.Write("payload init failed: " + ex);
        }
    }

    static int ExtractPayload(Assembly asm, string dir, bool fresh)
    {
        int count = 0;
        foreach (string res in asm.GetManifestResourceNames())
        {
            if (!res.StartsWith(PayloadPrefix, StringComparison.Ordinal))
            {
                continue;
            }
            string rel = res.Substring(PayloadPrefix.Length).Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            string dest = Path.Combine(dir, rel);
            string? destDir = Path.GetDirectoryName(dest);
            if (destDir != null)
            {
                Directory.CreateDirectory(destDir);
            }

            using Stream? s = asm.GetManifestResourceStream(res);
            if (s == null)
            {
                continue;
            }
            if (!fresh && File.Exists(dest) && new FileInfo(dest).Length == s.Length)
            {
                continue;
            }

            string tmp = dest + ".tmp";
            using (FileStream f = File.Create(tmp))
            {
                s.CopyTo(f);
            }
            try
            {
                File.Move(tmp, dest, true);
            }
            catch
            {
                try
                {
                    File.Copy(tmp, dest, true);
                    File.Delete(tmp);
                }
                catch
                {
                }
            }
            count++;
        }
        return count;
    }

    static void LoadNative(string dir, string name)
    {
        nint h = LoadLibraryW(Path.Combine(dir, name));
        if (h == 0)
        {
            Log.Write($"load {name} failed err={Marshal.GetLastWin32Error()}");
        }
    }

    static string? AssetRoot()
    {
        return _payloadDir ?? ModuleDir();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint LoadLibraryW(string path);
}
