using System.Text;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    const int Actor_Level = 0x200;
    const int Level_WorldKey = 0x258; // 1.26.62: 0x260
    const int Actor_LocalName = 0xC00; // 1.26.62: 0xBE8
    static string _worldKey = "";
    static string _bucketKey = "";
    static string _localName = "";

    static void SrReadWorldInfo(nint ci, bool trace, out string worldKey, out string localName)
    {
        worldKey = "";
        localName = "";
        nint lp = SrCallGetLocalPlayer(ci, _srLpIndex, trace);
        if (lp == 0)
        {
            return;
        }
        if (SrTryReadStdString(lp + Actor_LocalName, out string nm))
        {
            localName = nm;
        }
        if (SrPtr(lp + Actor_Level, out nint level) && level != 0 && SrTryReadStdString(level + Level_WorldKey, out string wk))
        {
            worldKey = wk;
        }
    }

    static bool SrTryReadStdString(nint addr, out string s, int maxLen = 48)
    {
        s = "";
        if (!SrReadable(addr, 0x20))
        {
            return false;
        }
        ulong len = *(ulong*)(addr + 0x10);
        if (len < 2 || len > (ulong)maxLen)
        {
            return false;
        }
        ulong cap = *(ulong*)(addr + 0x18);
        if (cap < len || cap > 0x1000)
        {
            return false;
        }
        nint dataPtr;
        if (len <= 15)
        {
            dataPtr = addr;
        }
        else
        {
            dataPtr = *(nint*)addr;
            if (!SrReadable(dataPtr, (int)len + 1))
            {
                return false;
            }
        }
        byte* p = (byte*)dataPtr;
        for (int i = 0; i < (int)len; i++)
        {
            byte b = p[i];
            if (b < 0x20 || b > 0x7E)
            {
                return false;
            }
        }
        if (p[(int)len] != 0)
        {
            return false;
        }
        s = Encoding.ASCII.GetString(p, (int)len);
        return true;
    }
}
