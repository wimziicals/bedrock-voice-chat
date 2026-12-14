using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    static volatile string _gamertag = "";
    static bool _gamertagStarted;

    static void StartGamertag()
    {
        if (_gamertagStarted)
        {
            return;
        }
        _gamertagStarted = true;
        new Thread(ReadGamertagWorker) { IsBackground = true, Name = "vm-gamertag" }.Start();
    }

    static void ReadGamertagWorker()
    {
        nint queue = 0;
        nint ab = 0;
        nint user = 0;
        try
        {
            try
            {
                XGameRuntimeInitialize();
            }
            catch
            {
            }
            if (XTaskQueueCreate(1, 1, out queue) < 0 || queue == 0)
            {
                Log.Write("gamertag: task queue failed");
                return;
            }
            ab = Marshal.AllocHGlobal(56);
            byte* abp = (byte*)ab;
            for (int i = 0; i < 56; i++)
            {
                abp[i] = 0;
            }
            *(nint*)ab = queue;
            if (XUserAddAsync(0x01u, ab) < 0)
            {
                return;
            }
            if (XAsyncGetStatus(ab, true) < 0)
            {
                return;
            }
            if (XUserAddResult(ab, out user) < 0 || user == 0)
            {
                Log.Write("gamertag: no signed-in user");
                return;
            }
            byte* buf = stackalloc byte[32];
            if (XUserGetGamertag(user, 0u, (nuint)32, buf, out _) < 0)
            {
                return;
            }
            int len = 0;
            while (len < 32 && buf[len] != 0)
            {
                len++;
            }
            string tag = Encoding.UTF8.GetString(buf, len).Trim();
            if (tag.Length > 0)
            {
                _gamertag = tag;
                Log.Write("gamertag: " + tag);
                if (_connected)
                {
                    SendName();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("gamertag read failed: " + ex.Message);
        }
        finally
        {
            if (user != 0)
            {
                XUserCloseHandle(user);
            }
            if (ab != 0)
            {
                Marshal.FreeHGlobal(ab);
            }
            if (queue != 0)
            {
                XTaskQueueCloseHandle(queue);
            }
        }
    }

    [DllImport("XGameRuntime.dll")]
    static extern int XGameRuntimeInitialize();

    [DllImport("XGameRuntime.dll")]
    static extern int XTaskQueueCreate(int workDispatchMode, int completionDispatchMode, out nint queue);

    [DllImport("XGameRuntime.dll")]
    static extern void XTaskQueueCloseHandle(nint queue);

    [DllImport("XGameRuntime.dll")]
    static extern int XUserAddAsync(uint options, nint asyncBlock);

    [DllImport("XGameRuntime.dll")]
    static extern int XUserAddResult(nint asyncBlock, out nint user);

    [DllImport("XGameRuntime.dll")]
    static extern int XUserGetGamertag(nint user, uint component, nuint size, byte* gamertag, out nuint used);

    [DllImport("XGameRuntime.dll")]
    static extern void XUserCloseHandle(nint user);

    [DllImport("XGameRuntime.dll")]
    static extern int XAsyncGetStatus(nint asyncBlock, [MarshalAs(UnmanagedType.U1)] bool wait);
}
