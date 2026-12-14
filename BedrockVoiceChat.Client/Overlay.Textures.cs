using System;
using System.IO;
using System.IO.Compression;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    static byte[] ScaleNearest(byte[] src, int w, int h, int s)
    {
        int nw = w * s;
        int nh = h * s;
        byte[] dst = new byte[nw * nh * 4];
        for (int y = 0; y < nh; y++)
        {
            int sy = y / s;
            for (int x = 0; x < nw; x++)
            {
                int sx = x / s;
                int si = (sy * w + sx) * 4;
                int di = (y * nw + x) * 4;
                dst[di] = src[si];
                dst[di + 1] = src[si + 1];
                dst[di + 2] = src[si + 2];
                dst[di + 3] = src[si + 3];
            }
        }
        return dst;
    }

    static byte[] DecodePng(byte[] d, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (d.Length < 8 || d[0] != 137 || d[1] != 80 || d[2] != 78 || d[3] != 71)
        {
            throw new Exception("not a png");
        }

        int pos = 8;
        int w = 0;
        int h = 0;
        int bitDepth = 0;
        int colorType = 0;
        int interlace = 0;
        byte[]? palette = null;
        byte[]? trns = null;
        using var idat = new MemoryStream();

        while (pos + 8 <= d.Length)
        {
            int len = (int)ReadU32BE(d, pos);
            int dataOff = pos + 8;
            if (d[pos + 4] == 'I' && d[pos + 5] == 'H' && d[pos + 6] == 'D' && d[pos + 7] == 'R')
            {
                w = (int)ReadU32BE(d, dataOff);
                h = (int)ReadU32BE(d, dataOff + 4);
                bitDepth = d[dataOff + 8];
                colorType = d[dataOff + 9];
                interlace = d[dataOff + 12];
            }
            else if (d[pos + 4] == 'P' && d[pos + 5] == 'L' && d[pos + 6] == 'T' && d[pos + 7] == 'E')
            {
                palette = new byte[len];
                Array.Copy(d, dataOff, palette, 0, len);
            }
            else if (d[pos + 4] == 't' && d[pos + 5] == 'R' && d[pos + 6] == 'N' && d[pos + 7] == 'S')
            {
                trns = new byte[len];
                Array.Copy(d, dataOff, trns, 0, len);
            }
            else if (d[pos + 4] == 'I' && d[pos + 5] == 'D' && d[pos + 6] == 'A' && d[pos + 7] == 'T')
            {
                idat.Write(d, dataOff, len);
            }
            else if (d[pos + 4] == 'I' && d[pos + 5] == 'E' && d[pos + 6] == 'N' && d[pos + 7] == 'D')
            {
                break;
            }
            pos = dataOff + len + 4;
        }

        if (bitDepth != 8 || interlace != 0)
        {
            throw new Exception($"unsupported png bitDepth={bitDepth} interlace={interlace}");
        }

        int channels = colorType switch
        {
            0 => 1,
            2 => 3,
            3 => 1,
            4 => 2,
            6 => 4,
            _ => throw new Exception("unsupported colortype " + colorType)
        };
        int stride = w * channels;

        idat.Position = 0;
        byte[] raw = new byte[h * (stride + 1)];
        using (var zs = new ZLibStream(idat, CompressionMode.Decompress))
        {
            int read = 0;
            while (read < raw.Length)
            {
                int n = zs.Read(raw, read, raw.Length - read);
                if (n <= 0)
                {
                    break;
                }
                read += n;
            }
        }

        byte[] img = new byte[h * stride];
        byte[] prev = new byte[stride];
        byte[] cur = new byte[stride];
        int rp = 0;
        for (int y = 0; y < h; y++)
        {
            int filter = raw[rp++];
            for (int x = 0; x < stride; x++)
            {
                int val = raw[rp + x];
                int a = x >= channels ? cur[x - channels] : 0;
                int b = y > 0 ? prev[x] : 0;
                int c = (x >= channels && y > 0) ? prev[x - channels] : 0;
                int recon = filter switch
                {
                    1 => val + a,
                    2 => val + b,
                    3 => val + ((a + b) >> 1),
                    4 => val + Paeth(a, b, c),
                    _ => val
                };
                cur[x] = (byte)recon;
            }
            Array.Copy(cur, 0, img, y * stride, stride);
            byte[] tmp = prev;
            prev = cur;
            cur = tmp;
            rp += stride;
        }

        byte[] rgba = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            int si = i * channels;
            byte r;
            byte g;
            byte bl;
            byte al;
            switch (colorType)
            {
                case 6:
                    r = img[si];
                    g = img[si + 1];
                    bl = img[si + 2];
                    al = img[si + 3];
                    break;
                case 2:
                    r = img[si];
                    g = img[si + 1];
                    bl = img[si + 2];
                    al = 255;
                    break;
                case 4:
                    r = img[si];
                    g = img[si];
                    bl = img[si];
                    al = img[si + 1];
                    break;
                case 0:
                    r = img[si];
                    g = img[si];
                    bl = img[si];
                    al = 255;
                    break;
                case 3:
                    int idx = img[si];
                    int po = idx * 3;
                    r = palette![po];
                    g = palette[po + 1];
                    bl = palette[po + 2];
                    al = (trns != null && idx < trns.Length) ? trns[idx] : (byte)255;
                    break;
                default:
                    r = 0;
                    g = 0;
                    bl = 0;
                    al = 0;
                    break;
            }
            int di = i * 4;
            rgba[di] = r;
            rgba[di + 1] = g;
            rgba[di + 2] = bl;
            rgba[di + 3] = al;
        }

        width = w;
        height = h;
        return rgba;
    }

    static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc)
        {
            return a;
        }
        if (pb <= pc)
        {
            return b;
        }
        return c;
    }

    static uint ReadU32BE(byte[] d, int o)
    {
        return (uint)((d[o] << 24) | (d[o + 1] << 16) | (d[o + 2] << 8) | d[o + 3]);
    }
}
