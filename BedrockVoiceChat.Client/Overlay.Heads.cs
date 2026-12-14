using Hexa.NET.ImGui;
using System.Numerics;
using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Threading.Tasks;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    sealed class HeadEntry
    {
        public volatile int State;
        public byte[]? Rgba;
        public int W;
        public int H;
        public uint[]? Face;
        public string Name = "";
    }

    static readonly ConcurrentDictionary<string, HeadEntry> _heads = new();
    static readonly ConcurrentQueue<HeadEntry> _headUploads = new();
    static HttpClient? _headHttp;
    static HeadEntry? _localHead;
    static bool _faceDownloads = true;  // other players' faces come from mc-api.io; Settings > Privacy
    static string _localHeadName = "";

    static void SetLocalHead(string name, byte[] rgba64)
    {
        HeadEntry e = new HeadEntry { Name = name, Rgba = rgba64, W = 64, H = 64, State = 2 };
        _localHeadName = name;
        _localHead = e;
        _headUploads.Enqueue(e);
    }

    static bool TryGetFace(string name, out uint[] face)
    {
        if (name.Length == 0)
        {
            face = Array.Empty<uint>();
            return false;
        }
        HeadEntry? lh = _localHead;
        if (lh != null && lh.State == 3 && _localHeadName.Length > 0 && string.Equals(name, _localHeadName, StringComparison.OrdinalIgnoreCase))
        {
            face = lh.Face!;
            return true;
        }
        if (!_faceDownloads)
        {
            face = Array.Empty<uint>();
            return false;
        }
        HeadEntry entry = _heads.GetOrAdd(name.ToLowerInvariant(), _ => new HeadEntry { Name = name });
        if (entry.State == 0)
        {
            entry.State = 1;
            HeadEntry e = entry;
            Task.Run(() => FetchHead(e));
        }
        if (entry.State == 3)
        {
            face = entry.Face!;
            return true;
        }
        face = Array.Empty<uint>();
        return false;
    }

    static void FetchHead(HeadEntry entry)
    {
        try
        {
            _headHttp ??= new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            string url = "https://mc-api.io/render/FACE/" + Uri.EscapeDataString(entry.Name) + "/BEDROCK?size=64";
            byte[] png = _headHttp.GetByteArrayAsync(url).GetAwaiter().GetResult();
            byte[] rgba = DecodePng(png, out int w, out int h);
            entry.Rgba = rgba;
            entry.W = w;
            entry.H = h;
            entry.State = 2;
            _headUploads.Enqueue(entry);
        }
        catch (Exception ex)
        {
            Log.Write("head fetch failed (" + entry.Name + "): " + ex.Message);
            entry.State = 4;
        }
    }

    // Turns a downloaded/locally built face image (an 8x8 face scaled up) into 64 colours.
    static void PumpHeadUploads()
    {
        int budget = 4;
        while (budget > 0 && _headUploads.TryDequeue(out HeadEntry? entry))
        {
            budget--;
            byte[]? rgba = entry.Rgba;
            if (rgba == null || entry.W < 8 || entry.H < 8 || rgba.Length < entry.W * entry.H * 4)
            {
                entry.State = 4;
                continue;
            }
            uint[] face = new uint[64];
            for (int fy = 0; fy < 8; fy++)
            {
                int sy = fy * entry.H / 8 + entry.H / 16;
                for (int fx = 0; fx < 8; fx++)
                {
                    int sx = fx * entry.W / 8 + entry.W / 16;
                    int i = (sy * entry.W + sx) * 4;
                    face[fy * 8 + fx] = rgba[i + 3] < 128 ? 0u : Col(rgba[i], rgba[i + 1], rgba[i + 2]);
                }
            }
            entry.Face = face;
            entry.Rgba = null;
            entry.State = 3;
        }
    }

    // Draws a face as 8x8 squares at screen (x, y); p = screen pixels per face pixel.
    static void DrawFaceAt(ImDrawListPtr dl, uint[] face, float x, float y, float p, uint background)
    {
        dl.AddRectFilled(new Vector2(x, y), new Vector2(x + 8 * p, y + 8 * p), background);
        for (int fy = 0; fy < 8; fy++)
        {
            int fx = 0;
            while (fx < 8)
            {
                uint c = face[fy * 8 + fx];
                int n = 1;
                while (fx + n < 8 && face[fy * 8 + fx + n] == c)
                {
                    n++;
                }
                if (c != 0u)
                {
                    dl.AddRectFilled(new Vector2(x + fx * p, y + fy * p), new Vector2(x + (fx + n) * p, y + (fy + 1) * p), c);
                }
                fx += n;
            }
        }
    }
}
