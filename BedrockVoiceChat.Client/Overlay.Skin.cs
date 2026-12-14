using System;
using System.IO;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    static readonly int[] SkMSkinProbe = { 0xAF0, 0xAD8, 0xAE8, 0xAF8, 0xAD0 }; // 1.26.70: 0xAF0
    static readonly int[] SkImageProbe = { 0x80, 0xA0 };
    static readonly int[] SkBlobProbe = { 0x20, 0x18 };

    static int _skMSkinOff = -1;
    static int _skImageOff = -1;
    static int _skBlobOff = -1;
    static long _skNextSample;
    static uint _skHash;
    static bool _skFirstGood;

    static void SampleSkin(nint ci, bool trace)
    {
        nint lp = SrCallGetLocalPlayer(ci, _srLpIndex, trace);
        if (lp == 0)
        {
            return;
        }
        if (!SrTryReadFace(lp, trace, out byte[] face))
        {
            return;
        }
        uint h = Fnv(face);
        if (h == _skHash)
        {
            return;
        }
        _skHash = h;
        SetLocalHead(DisplayName(), face);
        if (!_skFirstGood)
        {
            _skFirstGood = true;
            Log.Write("skin: FIRST GOOD READ");
            TryDumpFace(face);
        }
        else
        {
            Log.Write("skin: local face updated");
        }
    }

    static bool SrTryReadFace(nint lp, bool trace, out byte[] face)
    {
        face = Array.Empty<byte>();
        if (_skMSkinOff >= 0 && TryReadFaceAt(lp, _skMSkinOff, _skImageOff, _skBlobOff, out face))
        {
            return true;
        }
        for (int i = 0; i < SkMSkinProbe.Length; i++)
        {
            if (TrySkinAtMSkin(lp, SkMSkinProbe[i], out face))
            {
                return true;
            }
        }
        for (int off = 0xA00; off <= 0xC00; off += 8)
        {
            if (TrySkinAtMSkin(lp, off, out face))
            {
                return true;
            }
        }
        if (trace)
        {
            Log.Write("skin[trace]: no valid skin image found");
        }
        return false;
    }

    static bool TrySkinAtMSkin(nint lp, int mSkinOff, out byte[] face)
    {
        face = Array.Empty<byte>();
        if (!SrPtr(lp + mSkinOff, out nint refp) || refp == 0)
        {
            return false;
        }
        if (!SrPtr(refp, out nint impl) || impl == 0)
        {
            return false;
        }
        if (SkTryPersonaFace(impl, out face))
        {
            _skMSkinOff = mSkinOff;
            _skImageOff = SkImageProbe[0];
            _skBlobOff = SkBlobProbe[0];
            Log.Write($"skin: locked mSkin=0x{mSkinOff:X} (persona skin, face from animated-face image)");
            return true;
        }
        for (int b = 0; b < SkImageProbe.Length; b++)
        {
            int imgOff = SkImageProbe[b];
            nint img = impl + imgOff;
            if (!SrReadable(img, 0x30))
            {
                continue;
            }
            uint fmt = *(uint*)img;
            uint w = *(uint*)(img + 4);
            uint hgt = *(uint*)(img + 8);
            ulong len = *(ulong*)(img + 0x28);
            if (!SkValidDims(fmt, w, hgt, len))
            {
                continue;
            }
            for (int c = 0; c < SkBlobProbe.Length; c++)
            {
                int blobOff = SkBlobProbe[c];
                if (!SrPtr(img + blobOff, out nint px) || px == 0)
                {
                    continue;
                }
                if (!SrReadable(px, (int)len))
                {
                    continue;
                }
                face = BuildFace((byte*)px, (int)w);
                _skMSkinOff = mSkinOff;
                _skImageOff = imgOff;
                _skBlobOff = blobOff;
                Log.Write($"skin: locked mSkin=0x{mSkinOff:X} image=0x{imgOff:X} blob=0x{blobOff:X} dims={w}x{hgt}");
                return true;
            }
        }
        return false;
    }

    static bool TryReadFaceAt(nint lp, int mSkinOff, int imgOff, int blobOff, out byte[] face)
    {
        face = Array.Empty<byte>();
        if (!SrPtr(lp + mSkinOff, out nint refp) || refp == 0)
        {
            return false;
        }
        if (!SrPtr(refp, out nint impl) || impl == 0)
        {
            return false;
        }
        if (SkTryPersonaFace(impl, out face))
        {
            return true;
        }
        nint img = impl + imgOff;
        if (!SrReadable(img, 0x30))
        {
            return false;
        }
        uint fmt = *(uint*)img;
        uint w = *(uint*)(img + 4);
        uint hgt = *(uint*)(img + 8);
        ulong len = *(ulong*)(img + 0x28);
        if (!SkValidDims(fmt, w, hgt, len))
        {
            return false;
        }
        if (!SrPtr(img + blobOff, out nint px) || px == 0)
        {
            return false;
        }
        if (!SrReadable(px, (int)len))
        {
            return false;
        }
        face = BuildFace((byte*)px, (int)w);
        return true;
    }

    // Persona (character creator) skins: the 256x256 skin image is an atlas of outfit pieces with no head
    // geometry, so the classic crop gives junk. The head is drawn from the skin's animated-face image
    // (1.26.70: SerializedSkin+0xE0, 32x64 = two blink frames, each a 32-wide classic head + hat unwrap).
    const int SkSkinIdOff = 0x0;
    const int SkAnimatedImagesOff = 0xE0;
    const int SkAnimatedStride = 0x40;
    const int SkAnimatedImage = 0x8; // within an element: type u32 at +0, image at +8
    const uint SkAnimatedFace = 1;
    static bool _skPersonaLogged;

    static bool SkTryPersonaFace(nint impl, out byte[] face)
    {
        face = Array.Empty<byte>();
        if (!SrTryReadStdString(impl + SkSkinIdOff, out string id, 64) || !id.StartsWith("persona-", StringComparison.Ordinal))
        {
            return false;
        }
        if (SrReadable(impl + SkAnimatedImagesOff, 0x10))
        {
            nint begin = *(nint*)(impl + SkAnimatedImagesOff);
            nint end = *(nint*)(impl + SkAnimatedImagesOff + 8);
            long count = (end - begin) / SkAnimatedStride;
            for (long i = 0; i < count && i < 8 && begin != 0; i++)
            {
                nint el = begin + (nint)(i * SkAnimatedStride);
                if (!SrReadable(el, SkAnimatedStride) || *(uint*)el != SkAnimatedFace)
                {
                    continue;
                }
                nint img = el + SkAnimatedImage;
                uint fmt = *(uint*)img;
                uint w = *(uint*)(img + 4);
                uint hgt = *(uint*)(img + 8);
                ulong len = *(ulong*)(img + 0x28);
                if (fmt != 4 || (w != 32 && w != 64 && w != 128) || hgt < w || len != (ulong)w * hgt * 4)
                {
                    continue;
                }
                if (!SrPtr(img + 0x20, out nint px) || px == 0 || !SrReadable(px, (int)len))
                {
                    continue;
                }
                int h = (int)w / 4;
                face = BuildFaceAt((byte*)px, (int)w, h, h, h, h, 3 * h);
                return true;
            }
        }
        // Persona skin without a readable face image: plain head rather than a crop of the outfit atlas.
        if (!_skPersonaLogged)
        {
            _skPersonaLogged = true;
            Log.Write("skin: persona skin without an animated-face image; using the fallback head");
        }
        face = FallbackFace();
        return true;
    }

    static byte[] FallbackFace()
    {
        byte[] f = new byte[8 * 8 * 4];
        for (int i = 0; i < 64; i++)
        {
            int x = i % 8;
            int y = i / 8;
            bool eye = y == 4 && (x == 1 || x == 2 || x == 5 || x == 6);
            byte v = eye ? (byte)(x == 2 || x == 5 ? 0x20 : 0xE0) : (y < 2 ? (byte)0x50 : (byte)0x8A);
            f[i * 4] = v;
            f[i * 4 + 1] = v;
            f[i * 4 + 2] = v;
            f[i * 4 + 3] = 255;
        }
        return ScaleNearest(f, 8, 8, 8);
    }

    static bool SkValidDims(uint fmt, uint w, uint hgt, ulong len)
    {
        if (fmt != 4)
        {
            return false;
        }
        if (w != 64 && w != 128 && w != 256 && w != 512)
        {
            return false;
        }
        if (!(w == hgt || (w == 64 && hgt == 32)))
        {
            return false;
        }
        return len == (ulong)w * hgt * 4;
    }

    // Classic layout: face front at (w/8, w/8), hat-layer front at (5w/8, w/8).
    static byte[] BuildFace(byte* px, int w) => BuildFaceAt(px, w, w / 8, w / 8, w / 8, 5 * (w / 8), w / 8);

    // Face front of a skin image: base square at (baseX, baseY), hat overlay at (hatX, hatY), h x h texels.
    static byte[] BuildFaceAt(byte* px, int w, int h, int baseX, int baseY, int hatX, int hatY)
    {
        byte[] face = new byte[h * h * 4];
        for (int fy = 0; fy < h; fy++)
        {
            for (int fx = 0; fx < h; fx++)
            {
                int bi = ((baseY + fy) * w + (baseX + fx)) * 4;
                byte br = px[bi];
                byte bg = px[bi + 1];
                byte bb = px[bi + 2];
                int hi = ((hatY + fy) * w + (hatX + fx)) * 4;
                byte hr = px[hi];
                byte hg = px[hi + 1];
                byte hb = px[hi + 2];
                byte ha = px[hi + 3];
                byte orr;
                byte og;
                byte ob;
                if (ha > 25)
                {
                    orr = (byte)((hr * ha + br * (255 - ha)) / 255);
                    og = (byte)((hg * ha + bg * (255 - ha)) / 255);
                    ob = (byte)((hb * ha + bb * (255 - ha)) / 255);
                }
                else
                {
                    orr = br;
                    og = bg;
                    ob = bb;
                }
                int fi = (fy * h + fx) * 4;
                face[fi] = orr;
                face[fi + 1] = og;
                face[fi + 2] = ob;
                face[fi + 3] = 255;
            }
        }
        int scale = 64 / h;
        return ScaleNearest(face, h, h, scale);
    }

    static uint Fnv(byte[] d)
    {
        uint h = 2166136261u;
        for (int i = 0; i < d.Length; i++)
        {
            h ^= d[i];
            h *= 16777619u;
        }
        return h;
    }

    static void TryDumpFace(byte[] rgba64)
    {
        try
        {
            string? dir = AssetRoot();
            if (dir == null)
            {
                return;
            }
            string path = Path.Combine(dir, "skinface.bmp");
            WriteBmp(path, rgba64, 64, 64);
            Log.Write("skin: dumped face to " + path);
        }
        catch (Exception ex)
        {
            Log.Write("skin: dump failed " + ex.Message);
        }
    }

    static void WriteBmp(string path, byte[] rgba, int w, int h)
    {
        int stride = w * 4;
        int imgSize = stride * h;
        int fileSize = 54 + imgSize;
        byte[] bmp = new byte[fileSize];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        WriteI32(bmp, 2, fileSize);
        WriteI32(bmp, 10, 54);
        WriteI32(bmp, 14, 40);
        WriteI32(bmp, 18, w);
        WriteI32(bmp, 22, h);
        bmp[26] = 1;
        bmp[28] = 32;
        WriteI32(bmp, 34, imgSize);
        for (int y = 0; y < h; y++)
        {
            int srcRow = (h - 1 - y) * stride;
            int dstRow = 54 + y * stride;
            for (int x = 0; x < w; x++)
            {
                int s = srcRow + x * 4;
                int d = dstRow + x * 4;
                bmp[d] = rgba[s + 2];
                bmp[d + 1] = rgba[s + 1];
                bmp[d + 2] = rgba[s];
                bmp[d + 3] = rgba[s + 3];
            }
        }
        File.WriteAllBytes(path, bmp);
    }

    static void WriteI32(byte[] b, int o, int v)
    {
        b[o] = (byte)v;
        b[o + 1] = (byte)(v >> 8);
        b[o + 2] = (byte)(v >> 16);
        b[o + 3] = (byte)(v >> 24);
    }
}
