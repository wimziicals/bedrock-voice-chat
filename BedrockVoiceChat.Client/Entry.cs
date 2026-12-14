using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace BedrockVoiceChat.Client;

public static class Entry
{
    static int _started;

    [UnmanagedCallersOnly(EntryPoint = "Init")]
    public static uint Init(nint param)
    {
        if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
        {
            return 0;
        }

        try
        {
            Log.Write("BedrockVoiceChat init");

            new Thread(Overlay.Start) {
                IsBackground = true,
                Name = "BedrockVoiceChat"
            }.Start();
        }
        catch (Exception ex) {
            Log.Write("Init error: " + ex);
        }

        return 0;
    }
}