namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    const int ClientInstance_ServerIp = 0x728; // 1.26.62: 0x700

    static string SrReadServerIp(nint ci)
    {
        for (int off = ClientInstance_ServerIp - 0x20; off <= ClientInstance_ServerIp + 0x20; off += 8)
        {
            if (SrTryReadStdString(ci + off, out string s) && LooksLikeIp(s))
            {
                return s;
            }
        }
        return "";
    }

    static bool LooksLikeIp(string s)
    {
        if (s.Length < 7 || s.Length > 15)
        {
            return false;
        }
        int dots = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '.')
            {
                dots++;
            }
            else if (c < '0' || c > '9')
            {
                return false;
            }
        }
        return dots == 3;
    }
}
