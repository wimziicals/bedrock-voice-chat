using Hexa.NET.ImGui;
using System;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    const int Camera_CiMinecraft = 0x1D0;
    const int Camera_MinecraftGameRenderer = 0x1680; // 1.26.62: 0x1628
    const int Camera_GameRendererView = 0x3C0;
    const int Camera_GameRendererProj = 0x440;
    const int Camera_CiLevelRenderer = 0x220; // render camera object; 1.26.62: 0x1E0 (LevelRenderer)
    const int Camera_LevelRendererOrigin = 0x238; // camera position; 1.26.62: 0x64C

    static readonly float[] _tagView = new float[16];
    static readonly float[] _tagProj = new float[16];

    static bool SrReadCamera(nint ci, out float ox, out float oy, out float oz)
    {
        ox = 0f;
        oy = 0f;
        oz = 0f;
        if (!SrPtr(ci + Camera_CiMinecraft, out nint mc) || mc == 0)
        {
            return false;
        }
        if (!SrPtr(mc + Camera_MinecraftGameRenderer, out nint gr) || gr == 0)
        {
            return false;
        }
        nint viewAddr = gr + Camera_GameRendererView;
        nint projAddr = gr + Camera_GameRendererProj;
        if (!SrReadable(viewAddr, 64) || !SrReadable(projAddr, 64))
        {
            return false;
        }
        if (!SrPtr(ci + Camera_CiLevelRenderer, out nint lr) || lr == 0)
        {
            return false;
        }
        nint originAddr = lr + Camera_LevelRendererOrigin;
        if (!SrReadable(originAddr, 12))
        {
            return false;
        }
        for (int i = 0; i < 16; i++)
        {
            _tagView[i] = *(float*)(viewAddr + i * 4);
            _tagProj[i] = *(float*)(projAddr + i * 4);
        }
        ox = *(float*)originAddr;
        oy = *(float*)(originAddr + 4);
        oz = *(float*)(originAddr + 8);
        return true;
    }

    static bool WorldToScreen(float ox, float oy, float oz, float wx, float wy, float wz, float vpx, float vpy, float vpw, float vph, out float sx, out float sy)
    {
        sx = 0f;
        sy = 0f;
        float rx = wx - ox;
        float ry = wy - oy;
        float rz = wz - oz;
        float vxp = _tagView[0] * rx + _tagView[4] * ry + _tagView[8] * rz + _tagView[12];
        float vyp = _tagView[1] * rx + _tagView[5] * ry + _tagView[9] * rz + _tagView[13];
        float vzp = _tagView[2] * rx + _tagView[6] * ry + _tagView[10] * rz + _tagView[14];
        float vwp = _tagView[3] * rx + _tagView[7] * ry + _tagView[11] * rz + _tagView[15];
        float cx = _tagProj[0] * vxp + _tagProj[4] * vyp + _tagProj[8] * vzp + _tagProj[12] * vwp;
        float cy = _tagProj[1] * vxp + _tagProj[5] * vyp + _tagProj[9] * vzp + _tagProj[13] * vwp;
        float cw = _tagProj[3] * vxp + _tagProj[7] * vyp + _tagProj[11] * vzp + _tagProj[15] * vwp;
        if (cw < 0.1f)
        {
            return false;
        }
        float ndcx = cx / cw;
        float ndcy = cy / cw;
        sx = vpx + (ndcx * 0.5f + 0.5f) * vpw;
        sy = vpy + (1f - (ndcy * 0.5f + 0.5f)) * vph;
        return true;
    }

    static void DrawNametags()
    {
        if (_peerLoc.IsEmpty)
        {
            return;
        }
        nint ci = SrResolveClientInstance(false);
        if (ci == 0)
        {
            return;
        }
        if (!SrReadCamera(ci, out float ox, out float oy, out float oz))
        {
            return;
        }
        var vp = ImGui.GetMainViewport();
        ImDrawListPtr dl = ImGui.GetForegroundDrawList();
        long now = Environment.TickCount64;
        float px = GuiScaleFor(vp.Size.X, vp.Size.Y);
        float sz = 16f * px;
        foreach (System.Collections.Generic.KeyValuePair<ulong, PeerLoc> kv in _peerLoc)
        {
            PeerLoc loc = kv.Value;
            if (now - loc.LastSeen > 600)
            {
                continue;
            }
            bool deaf = (loc.Status & 2) != 0;
            bool mute = (loc.Status & 1) != 0;
            bool speaking = _peerAudio.TryGetValue(kv.Key, out PeerAudio? pa) && now - pa.LastSeen < 250;
            Ic icon = Ic.Mic;
            bool hasIcon = true;
            if (deaf)
            {
                icon = Ic.Deafen;
            }
            else if (mute)
            {
                icon = Ic.MicOff;
            }
            else if (speaking)
            {
                icon = Ic.Talk;
            }
            else
            {
                hasIcon = false;
            }
            if (!hasIcon)
            {
                continue;
            }
            if (!WorldToScreen(ox, oy, oz, loc.X, loc.Y + 2.2f, loc.Z, vp.Pos.X, vp.Pos.Y, vp.Size.X, vp.Size.Y, out float sx, out float sy))
            {
                continue;
            }
            float ix = (float)Math.Floor(sx + 12f * px);
            float iy = (float)Math.Floor(sy - sz * 0.5f);
            DrawWorldIcon(dl, icon, ix, iy, px, speaking && !mute && !deaf ? Col(0x6C, 0xC3, 0x49) : 0xFFFFFFFFu);
        }
    }
}
