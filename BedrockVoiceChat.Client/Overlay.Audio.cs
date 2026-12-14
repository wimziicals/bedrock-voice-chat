using Concentus;
using Concentus.Enums;
using Hexa.NET.ImGui;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace BedrockVoiceChat.Client;

internal static unsafe partial class Overlay
{
    static volatile bool _talking;
    static volatile bool _whispering;
    static volatile float _micLevel = -127f;
    static bool _captureStarted;
    static int _talkHold;

    static IOpusEncoder? _enc;
    static IOpusDecoder? _dec;
    static readonly byte[] _encBuf = new byte[4000];
    static readonly short[] _decBuf = new short[FrameSize];

    static readonly ConcurrentDictionary<ulong, PeerAudio> _peerAudio = new();
    static readonly PeerAudio _monitor = new();
    static readonly ConcurrentDictionary<ulong, PeerPrefs> _peerPrefs = new();

    static PeerPrefs GetPrefs(ulong key)
    {
        return _peerPrefs.GetOrAdd(key, _ => new PeerPrefs());
    }

    const int SampleRate = 48000;
    const int FrameSize = 960;
    const float VoiceBoost = 4f;

    static void StartCapture()
    {
        if (_captureStarted)
        {
            return;
        }
        _captureStarted = true;
        try
        {
            _enc = OpusCodecFactory.CreateEncoder(SampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP, null);
            _dec = OpusCodecFactory.CreateDecoder(SampleRate, 1, null);
            Log.Write("opus ready");
        }
        catch (Exception ex)
        {
            Log.Write("opus init failed: " + ex);
        }
        new Thread(CaptureLoop) { IsBackground = true, Name = "vm-capture" }.Start();
        new Thread(RenderLoop) { IsBackground = true, Name = "vm-render" }.Start();
    }

    static void CaptureLoop()
    {
        try
        {
            CoInitializeEx(0, 0);
            InitDenoise();
            nint enumr = CreateEnumerator();
            if (enumr == 0)
            {
                Log.Write("capture: enumerator failed");
                return;
            }
            Log.Write("capture worker started");
            RefreshDevices(enumr);
            while (true)
            {
                if (_ejected)
                {
                    return;
                }
                CaptureSession(enumr);
                Thread.Sleep(500);
            }
        }
        catch (Exception ex)
        {
            Log.Write("capture error: " + ex);
        }
    }

    static void CaptureSession(nint enumr)
    {
        nint device = 0;
        nint client = 0;
        nint capture = 0;
        nint evt = 0;
        bool started = false;
        try
        {
            int gen = _micDevGen;
            device = OpenDevice(enumr, 1, _micDeviceId);
            if (device == 0)
            {
                return;
            }
            client = ActivateClient(device);
            if (client == 0)
            {
                return;
            }
            TrySetCategory(client);

            WAVEFORMATEX wf;
            InitFormat(&wf);
            uint flags = 0x00040000u | 0x80000000u | 0x08000000u;
            int hr = ((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, nint, nint, int>)Vtbl(client, 3))(client, 0, flags, 200000, 0, (nint)(&wf), 0);
            if (hr != 0)
            {
                Log.Write($"capture: Initialize failed 0x{hr:X8}");
                return;
            }

            evt = CreateEventW(0, 0, 0, 0);
            if (evt == 0 || ((delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(client, 13))(client, evt) != 0)
            {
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
            Log.Write("capture session open");

            var getNext = (delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(capture, 5);
            var getBuf = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint, nint, nint, int>)Vtbl(capture, 3);
            var relBuf = (delegate* unmanaged[Stdcall]<nint, uint, int>)Vtbl(capture, 4);

            short[] frame = new short[FrameSize];
            int filled = 0;
            while (true)
            {
                if (gen != _micDevGen)
                {
                    return;
                }
                WaitForSingleObject(evt, 2000);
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
                    bool silent = (dwFlags & 0x2u) != 0;
                    short* samples = (short*)pData;
                    for (uint i = 0; i < nFrames; i++)
                    {
                        frame[filled++] = silent ? (short)0 : samples[i];
                        if (filled >= FrameSize)
                        {
                            ProcessFrame(frame);
                            filled = 0;
                        }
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
            if (evt != 0)
            {
                CloseHandle(evt);
            }
            _talking = false;
            _whispering = false;
            _micLevel = -127f;
            _talkHold = 0;
        }
    }

    static void ProcessFrame(short[] frame)
    {
        AecFrame(frame);
        int rawPeak = 0;
        for (int i = 0; i < frame.Length; i++)
        {
            int a = frame[i] < 0 ? -frame[i] : frame[i];
            if (a > rawPeak)
            {
                rawPeak = a;
            }
        }

        float speechProb = -1f;
        if (_noiseSupp && !_muted && rawPeak >= 40)
        {
            speechProb = Denoise(frame);
        }

        float linear = MathF.Pow(10f, _micGain / 20f);
        int peak = 0;
        for (int i = 0; i < frame.Length; i++)
        {
            float v = frame[i] * linear;
            if (v > 32766f)
            {
                v = 32766f;
            }
            else if (v < -32766f)
            {
                v = -32766f;
            }
            short s = (short)v;
            frame[i] = s;
            int a = s < 0 ? -s : s;
            if (a > peak)
            {
                peak = a;
            }
        }

        float db = peak > 0 ? 20f * MathF.Log10(peak / 32768f) : -127f;
        if (db < -127f)
        {
            db = -127f;
        }
        else if (db > 0f)
        {
            db = 0f;
        }
        _micLevel = db;

        bool active;
        if (_muted)
        {
            _talkHold = 0;
            active = false;
        }
        else if (_voiceMode == 1)
        {
            active = PttHeld();
        }
        else if (speechProb >= 0f)
        {
            active = speechProb >= 0.5f && db > _vadThreshold;
        }
        else
        {
            active = db > _vadThreshold;
        }

        if (active)
        {
            _talkHold = _voiceMode == 1 ? 5 : 25;
            _talking = true;
        }
        else if (_talkHold > 0)
        {
            _talkHold--;
            _talking = true;
        }
        else
        {
            _talking = false;
        }

        EmitAudio(frame);
    }

    static void EmitAudio(short[] frame)
    {
        bool tx = _connected && _talking && !_ejected;
        bool mon = _micTest;
        if (!tx && !mon)
        {
            return;
        }
        IOpusEncoder? enc = _enc;
        if (enc == null)
        {
            return;
        }
        int opusLen;
        try
        {
            opusLen = enc.Encode(frame, FrameSize, _encBuf, _encBuf.Length);
        }
        catch (Exception ex)
        {
            Log.Write("opus enc error: " + ex);
            return;
        }
        if (tx)
        {
            SendAudioPacket(_encBuf, opusLen);
        }
        if (mon)
        {
            IOpusDecoder? dec = _dec;
            if (dec != null)
            {
                try
                {
                    int got = dec.Decode(_encBuf.AsSpan(0, opusLen), _decBuf, FrameSize, false);
                    SourceWrite(_monitor, _decBuf, got);
                }
                catch (Exception ex)
                {
                    Log.Write("opus mon error: " + ex);
                }
            }
        }
    }

    static void RenderLoop()
    {
        try
        {
            CoInitializeEx(0, 0);
            nint enumr = CreateEnumerator();
            if (enumr == 0)
            {
                Log.Write("render: enumerator failed");
                return;
            }
            while (true)
            {
                if (_micTest || _connected)
                {
                    RenderSession(enumr);
                }
                Thread.Sleep(200);
            }
        }
        catch (Exception ex)
        {
            Log.Write("render error: " + ex);
        }
    }

    static void RenderSession(nint enumr)
    {
        nint device = 0;
        nint client = 0;
        nint render = 0;
        nint evt = 0;
        bool started = false;
        try
        {
            int gen = _spkDevGen;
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
            TrySetCategory(client);

            WAVEFORMATEX wf;
            InitFormat(&wf);
            uint flags = 0x00040000u | 0x80000000u | 0x08000000u;
            if (((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, nint, nint, int>)Vtbl(client, 3))(client, 0, flags, 200000, 0, (nint)(&wf), 0) != 0)
            {
                return;
            }

            uint bufFrames;
            if (((delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(client, 4))(client, (nint)(&bufFrames)) != 0)
            {
                return;
            }
            evt = CreateEventW(0, 0, 0, 0);
            if (evt == 0 || ((delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(client, 13))(client, evt) != 0)
            {
                return;
            }
            Guid iidRender = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
            if (((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)Vtbl(client, 14))(client, (nint)(&iidRender), (nint)(&render)) != 0 || render == 0)
            {
                return;
            }

            var getBuf = (delegate* unmanaged[Stdcall]<nint, uint, nint, int>)Vtbl(render, 3);
            var relBuf = (delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Vtbl(render, 4);
            var getPad = (delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(client, 6);

            ClearSource(_monitor);
            nint pre;
            if (getBuf(render, bufFrames, (nint)(&pre)) == 0)
            {
                short* ps = (short*)pre;
                for (uint i = 0; i < bufFrames; i++)
                {
                    ps[i] = 0;
                }
                relBuf(render, bufFrames, 0);
            }
            if (((delegate* unmanaged[Stdcall]<nint, int>)Vtbl(client, 10))(client) != 0)
            {
                return;
            }
            started = true;
            Log.Write("render session open");

            while (_micTest || _connected)
            {
                if (gen != _spkDevGen)
                {
                    return;
                }
                WaitForSingleObject(evt, 200);
                uint padding;
                if (getPad(client, (nint)(&padding)) != 0)
                {
                    return;
                }
                uint free = bufFrames - padding;
                if (free == 0)
                {
                    continue;
                }
                nint pData;
                if (getBuf(render, free, (nint)(&pData)) != 0)
                {
                    return;
                }
                short* sp = (short*)pData;
                MixInto(sp, (int)free);
                relBuf(render, free, 0);
            }
        }
        finally
        {
            if (started)
            {
                ((delegate* unmanaged[Stdcall]<nint, int>)Vtbl(client, 11))(client);
            }
            if (render != 0)
            {
                Release(render);
            }
            if (client != 0)
            {
                Release(client);
            }
            if (device != 0)
            {
                Release(device);
            }
            if (evt != 0)
            {
                CloseHandle(evt);
            }
            ClearSource(_monitor);
        }
    }

    static nint CreateEnumerator()
    {
        Guid clsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
        Guid iid = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
        nint enumr;
        if (CoCreateInstance((nint)(&clsid), 0, 1, (nint)(&iid), (nint)(&enumr)) != 0)
        {
            return 0;
        }
        return enumr;
    }

    static nint ActivateClient(nint device)
    {
        Guid iidClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
        nint client;
        if (((delegate* unmanaged[Stdcall]<nint, nint, uint, nint, nint, int>)Vtbl(device, 3))(device, (nint)(&iidClient), 0x17, 0, (nint)(&client)) != 0)
        {
            return 0;
        }
        return client;
    }

    static void InitFormat(WAVEFORMATEX* wf)
    {
        wf->wFormatTag = 1;
        wf->nChannels = 1;
        wf->nSamplesPerSec = SampleRate;
        wf->wBitsPerSample = 16;
        wf->nBlockAlign = 2;
        wf->nAvgBytesPerSec = SampleRate * 2;
        wf->cbSize = 0;
    }

    static void SourceWrite(PeerAudio s, short[] data, int count)
    {
        lock (s.Lock)
        {
            for (int i = 0; i < count; i++)
            {
                int next = s.Tail + 1;
                if (next >= s.Ring.Length)
                {
                    next = 0;
                }
                if (next == s.Head)
                {
                    s.Head++;
                    if (s.Head >= s.Ring.Length)
                    {
                        s.Head = 0;
                    }
                }
                s.Ring[s.Tail] = data[i];
                s.Tail = next;
            }
        }
    }

    static void ClearSource(PeerAudio s)
    {
        lock (s.Lock)
        {
            s.Head = 0;
            s.Tail = 0;
        }
    }

    static void MixInto(short* dst, int count)
    {
        for (int i = 0; i < count; i++)
        {
            dst[i] = 0;
        }
        MixAdd(_monitor, dst, count, 1f);
        if (!_deafened)
        {
            float vol = _masterVolume / 100f * VoiceBoost;
            foreach (KeyValuePair<ulong, PeerAudio> kv in _peerAudio)
            {
                float userGain = 1f;
                if (_peerPrefs.TryGetValue(kv.Key, out PeerPrefs? pf))
                {
                    userGain = pf.Muted ? 0f : pf.Volume / 100f;
                }
                MixAdd(kv.Value, dst, count, vol * kv.Value.Vol * userGain);
            }
        }
    }

    static void MixAdd(PeerAudio s, short* dst, int count, float gain)
    {
        lock (s.Lock)
        {
            int i = 0;
            while (i < count && s.Head != s.Tail)
            {
                int v = dst[i] + (int)(s.Ring[s.Head] * gain);
                if (v > 32767)
                {
                    v = 32767;
                }
                else if (v < -32768)
                {
                    v = -32768;
                }
                dst[i] = (short)v;
                s.Head++;
                if (s.Head >= s.Ring.Length)
                {
                    s.Head = 0;
                }
                i++;
            }
        }
    }

    static bool PttHeld()
    {
        int vk = KeyToVk(_pttKeyBind);
        if (vk == 0)
        {
            return false;
        }
        return (GetAsyncKeyState(vk) & 0x8000) != 0;
    }

    static int KeyToVk(ImGuiKey k)
    {
        if (k >= ImGuiKey.A && k <= ImGuiKey.Z)
        {
            return 0x41 + (k - ImGuiKey.A);
        }
        if (k >= ImGuiKey.F1 && k <= ImGuiKey.F12)
        {
            return 0x70 + (k - ImGuiKey.F1);
        }
        return k switch
        {
            ImGuiKey.Space => 0x20,
            ImGuiKey.Enter => 0x0D,
            ImGuiKey.Tab => 0x09,
            ImGuiKey.Backspace => 0x08,
            ImGuiKey.LeftShift => 0xA0,
            ImGuiKey.RightShift => 0xA1,
            ImGuiKey.LeftCtrl => 0xA2,
            ImGuiKey.RightCtrl => 0xA3,
            ImGuiKey.LeftAlt => 0xA4,
            ImGuiKey.RightAlt => 0xA5,
            ImGuiKey.LeftArrow => 0x25,
            ImGuiKey.UpArrow => 0x26,
            ImGuiKey.RightArrow => 0x27,
            ImGuiKey.DownArrow => 0x28,
            ImGuiKey.Insert => 0x2D,
            ImGuiKey.Delete => 0x2E,
            ImGuiKey.Home => 0x24,
            ImGuiKey.End => 0x23,
            ImGuiKey.PageUp => 0x21,
            ImGuiKey.PageDown => 0x22,
            _ => 0
        };
    }

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    sealed class PeerAudio
    {
        public readonly object Lock = new();
        public readonly short[] Ring = new short[SampleRate / 5];
        public int Head;
        public int Tail;
        public IOpusDecoder? Decoder;
        public readonly short[] Scratch = new short[FrameSize];
        public long LastSeen;
        public float Vol = 1f;
    }

    sealed class PeerPrefs
    {
        public float Volume = 100f;
        public bool Muted;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }
}
