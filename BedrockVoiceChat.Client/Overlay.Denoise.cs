using System;
using System.Runtime.InteropServices;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    const int DenoiseFrame = 480;

    static nint _denoiseState;
    static bool _denoiseReady;
    static bool _denoiseTried;
    static readonly float[] _denoiseBuf = new float[DenoiseFrame];

    static void InitDenoise()
    {
        if (_denoiseTried)
        {
            return;
        }
        _denoiseTried = true;
        try
        {
            _denoiseState = rnnoise_create(0);
            _denoiseReady = _denoiseState != 0;
            Log.Write(_denoiseReady ? "rnnoise ready" : "rnnoise_create returned null");
        }
        catch (Exception ex)
        {
            _denoiseReady = false;
            Log.Write("rnnoise unavailable: " + ex.Message);
        }
    }

    // Denoises a 960-sample mono frame in place (two 480-sample subframes).
    // Returns the max speech probability (0..1) across the subframes, or -1 if denoising is unavailable.
    static float Denoise(short[] frame)
    {
        if (!_denoiseReady)
        {
            return -1f;
        }
        float maxProb = 0f;
        fixed (float* fb = _denoiseBuf)
        {
            for (int sub = 0; sub < FrameSize / DenoiseFrame; sub++)
            {
                int off = sub * DenoiseFrame;
                for (int i = 0; i < DenoiseFrame; i++)
                {
                    fb[i] = frame[off + i];
                }
                float p = rnnoise_process_frame(_denoiseState, fb, fb);
                if (p > maxProb)
                {
                    maxProb = p;
                }
                for (int i = 0; i < DenoiseFrame; i++)
                {
                    float s = fb[i];
                    if (s > 32767f)
                    {
                        s = 32767f;
                    }
                    else if (s < -32768f)
                    {
                        s = -32768f;
                    }
                    frame[off + i] = (short)MathF.Round(s);
                }
            }
        }
        return maxProb;
    }

    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)]
    static extern nint rnnoise_create(nint model);

    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)]
    static extern float rnnoise_process_frame(nint st, float* outBuf, float* inBuf);
}
