using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    static bool _aec;
    static nint _echoState;
    static nint _preState;
    static bool _aecReady;
    static bool _aecTried;
    static bool _loopbackStarted;

    const int AecFilterLen = SampleRate / 5;

    static readonly short[] _farRing = new short[SampleRate];
    static int _farHead;
    static int _farTail;
    static readonly object _farLock = new();
    static readonly short[] _farFrame = new short[FrameSize];
    static readonly short[] _aecOut = new short[FrameSize];

    static void InitAec()
    {
        if (_aecTried)
        {
            return;
        }
        _aecTried = true;
        try
        {
            _echoState = speex_echo_state_init(FrameSize, AecFilterLen);
            if (_echoState == 0)
            {
                Log.Write("aec: echo_state_init returned null");
                return;
            }
            int rate = SampleRate;
            speex_echo_ctl(_echoState, 24, (nint)(&rate));
            _preState = speex_preprocess_state_init(FrameSize, SampleRate);
            if (_preState != 0)
            {
                int off = 0;
                speex_preprocess_ctl(_preState, 0, (nint)(&off));
                speex_preprocess_ctl(_preState, 2, (nint)(&off));
                speex_preprocess_ctl(_preState, 4, (nint)(&off));
                speex_preprocess_ctl(_preState, 24, _echoState);
                int supp = -45;
                int suppActive = -15;
                speex_preprocess_ctl(_preState, 20, (nint)(&supp));
                speex_preprocess_ctl(_preState, 22, (nint)(&suppActive));
            }
            _aecReady = true;
            Log.Write("aec ready (speex)");
        }
        catch (Exception ex)
        {
            Log.Write("aec unavailable: " + ex.Message);
        }
    }

    static void AecFrame(short[] frame)
    {
        if (!_aec)
        {
            return;
        }
        if (!_aecReady)
        {
            InitAec();
            if (!_aecReady)
            {
                return;
            }
        }
        int len = _farRing.Length;
        lock (_farLock)
        {
            int avail = _farTail - _farHead;
            if (avail < 0)
            {
                avail += len;
            }
            int maxLag = FrameSize * 3;
            while (avail > maxLag)
            {
                _farHead += FrameSize;
                if (_farHead >= len)
                {
                    _farHead -= len;
                }
                avail -= FrameSize;
            }
            for (int i = 0; i < FrameSize; i++)
            {
                if (_farHead != _farTail)
                {
                    _farFrame[i] = _farRing[_farHead];
                    _farHead++;
                    if (_farHead >= len)
                    {
                        _farHead = 0;
                    }
                }
                else
                {
                    _farFrame[i] = 0;
                }
            }
        }
        fixed (short* mic = frame, far = _farFrame, outp = _aecOut)
        {
            speex_echo_cancellation(_echoState, mic, far, outp);
            if (_preState != 0)
            {
                speex_preprocess_run(_preState, outp);
            }
            for (int i = 0; i < FrameSize; i++)
            {
                frame[i] = outp[i];
            }
        }
    }

    static void FarWrite(short* data, int count)
    {
        int len = _farRing.Length;
        lock (_farLock)
        {
            for (int i = 0; i < count; i++)
            {
                int next = _farTail + 1;
                if (next >= len)
                {
                    next = 0;
                }
                if (next == _farHead)
                {
                    _farHead++;
                    if (_farHead >= len)
                    {
                        _farHead = 0;
                    }
                }
                _farRing[_farTail] = data[i];
                _farTail = next;
            }
        }
    }

    static void FarWriteSilent(int count)
    {
        int len = _farRing.Length;
        lock (_farLock)
        {
            for (int i = 0; i < count; i++)
            {
                int next = _farTail + 1;
                if (next >= len)
                {
                    next = 0;
                }
                if (next == _farHead)
                {
                    _farHead++;
                    if (_farHead >= len)
                    {
                        _farHead = 0;
                    }
                }
                _farRing[_farTail] = 0;
                _farTail = next;
            }
        }
    }

    static void StartLoopback()
    {
        if (_loopbackStarted)
        {
            return;
        }
        _loopbackStarted = true;
        new Thread(LoopbackLoop) { IsBackground = true, Name = "vm-loopback" }.Start();
    }

    static void LoopbackLoop()
    {
        try
        {
            CoInitializeEx(0, 0);
            nint enumr = CreateEnumerator();
            if (enumr == 0)
            {
                Log.Write("loopback: enumerator failed");
                return;
            }
            while (true)
            {
                if (_aec)
                {
                    LoopbackSession(enumr);
                }
                Thread.Sleep(300);
            }
        }
        catch (Exception ex)
        {
            Log.Write("loopback error: " + ex);
        }
    }

    static void LoopbackSession(nint enumr)
    {
        nint device = 0;
        nint client = 0;
        nint capture = 0;
        bool started = false;
        try
        {
            device = OpenDevice(enumr, 0, _spkDeviceId);
            if (device == 0)
            {
                return;
            }
            client = ActivateClient(device);
            if (client == 0)
            {
                return;
            }
            WAVEFORMATEX wf;
            InitFormat(&wf);
            uint flags = 0x00020000u | 0x80000000u | 0x08000000u;
            int hr = ((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, nint, nint, int>)Vtbl(client, 3))(client, 0, flags, 1000000, 0, (nint)(&wf), 0);
            if (hr != 0)
            {
                Log.Write($"loopback: Initialize failed 0x{hr:X8}");
                return;
            }
            Guid iidCapture = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
            if (((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)Vtbl(client, 14))(client, (nint)(&iidCapture), (nint)(&capture)) != 0 || capture == 0)
            {
                return;
            }
            if (((delegate* unmanaged[Stdcall]<nint, int>)Vtbl(client, 10))(client) != 0)
            {
                return;
            }
            started = true;
            Log.Write("loopback session open");

            var getNext = (delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(capture, 5);
            var getBuf = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint, nint, nint, int>)Vtbl(capture, 3);
            var relBuf = (delegate* unmanaged[Stdcall]<nint, uint, int>)Vtbl(capture, 4);

            while (_aec)
            {
                Thread.Sleep(10);
                uint packet;
                if (getNext(capture, (nint)(&packet)) != 0)
                {
                    return;
                }
                while (packet > 0)
                {
                    nint pData;
                    uint nFrames;
                    uint dwFlags;
                    if (getBuf(capture, (nint)(&pData), (nint)(&nFrames), (nint)(&dwFlags), 0, 0) != 0)
                    {
                        return;
                    }
                    if ((dwFlags & 0x2u) != 0)
                    {
                        FarWriteSilent((int)nFrames);
                    }
                    else
                    {
                        FarWrite((short*)pData, (int)nFrames);
                    }
                    relBuf(capture, nFrames);
                    if (getNext(capture, (nint)(&packet)) != 0)
                    {
                        return;
                    }
                }
            }
        }
        finally
        {
            if (started)
            {
                ((delegate* unmanaged[Stdcall]<nint, int>)Vtbl(client, 11))(client);
            }
            if (capture != 0)
            {
                Release(capture);
            }
            if (client != 0)
            {
                Release(client);
            }
            if (device != 0)
            {
                Release(device);
            }
            lock (_farLock)
            {
                _farHead = 0;
                _farTail = 0;
            }
        }
    }

    [DllImport("speexdsp", CallingConvention = CallingConvention.Cdecl)]
    static extern nint speex_echo_state_init(int frameSize, int filterLength);

    [DllImport("speexdsp", CallingConvention = CallingConvention.Cdecl)]
    static extern void speex_echo_cancellation(nint st, short* rec, short* play, short* outFrame);

    [DllImport("speexdsp", CallingConvention = CallingConvention.Cdecl)]
    static extern int speex_echo_ctl(nint st, int request, nint ptr);

    [DllImport("speexdsp", CallingConvention = CallingConvention.Cdecl)]
    static extern nint speex_preprocess_state_init(int frameSize, int sampleRate);

    [DllImport("speexdsp", CallingConvention = CallingConvention.Cdecl)]
    static extern int speex_preprocess_run(nint st, short* x);

    [DllImport("speexdsp", CallingConvention = CallingConvention.Cdecl)]
    static extern int speex_preprocess_ctl(nint st, int request, nint ptr);
}
