using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    static volatile bool _micConnected;
    static bool _micWatchStarted;

    static void StartMicWatch()
    {
        if (_micWatchStarted)
        {
            return;
        }
        _micWatchStarted = true;
        Thread t = new(MicWatchLoop) { IsBackground = true, Name = "vm-mic" };
        t.Start();
    }

    static void MicWatchLoop()
    {
        try
        {
            CoInitializeEx(0, 0);
            Guid clsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
            Guid iid = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
            nint enumr;
            int hr = CoCreateInstance((nint)(&clsid), 0, 1, (nint)(&iid), (nint)(&enumr));
            if (hr != 0 || enumr == 0)
            {
                Log.Write($"mic: CoCreateInstance failed 0x{hr:X8}");
                return;
            }
            Log.Write("mic watch started");
            while (true)
            {
                bool connected = CountCaptureDevices(enumr) > 0;
                if (connected != _micConnected)
                {
                    _micConnected = connected;
                    Log.Write("mic connected=" + connected);
                }
                Thread.Sleep(1500);
            }
        }
        catch (Exception ex)
        {
            Log.Write("mic watch error: " + ex);
        }
    }

    static int CountCaptureDevices(nint enumr)
    {
        nint coll;
        if (((delegate* unmanaged[Stdcall]<nint, int, uint, nint, int>)Vtbl(enumr, 3))(enumr, 1, 1, (nint)(&coll)) != 0 || coll == 0)
        {
            return 0;
        }
        uint count = 0;
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(coll, 3))(coll, (nint)(&count));
        Release(coll);
        return (int)count;
    }

    [DllImport("ole32.dll")]
    static extern int CoInitializeEx(nint reserved, uint coInit);

    [DllImport("ole32.dll")]
    static extern int CoCreateInstance(nint clsid, nint outer, uint clsContext, nint iid, nint ppv);
}
