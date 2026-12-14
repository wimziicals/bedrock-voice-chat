using System;
using System.Diagnostics;
using System.Linq;

namespace BedrockVoiceChat.Client;

// Measures the time the mod adds to each frame (inside the game's Present call) and logs a summary every
// 10 s: average and worst overlay-render and sampling time, slow frames, and GC activity. Cheap: a few
// timestamps per frame and one log line per 10 s.
internal static unsafe partial class Overlay
{
    const long PerfWindowMs = 10_000;
    const double PerfSlowMs = 2.0;

    static long _pfWindowStart;
    static int _pfFrames;
    static double _pfRenderSum, _pfRenderMax, _pfSampleSum, _pfSampleMax, _pfGapMax;
    static int _pfSlow;
    static long _pfLastFrame;
    static int _pfGc0, _pfGc1, _pfGc2;
    static TimeSpan _pfGcPause;

    const int PerfWorld = 0, PerfActorSnap = 1, PerfActorStep = 2, PerfSkin = 3, PerfPosition = 4;
    static readonly string[] PerfPartNames = { "world", "actorSnap", "actorBatch", "skin", "position" };
    static readonly double[] _pfPartMax = new double[5];

    // Worst time of one part of the sampling work in this window.
    static void PerfPart(int part, long t0)
    {
        double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        if (ms > _pfPartMax[part])
        {
            _pfPartMax[part] = ms;
        }
    }

    static void PerfFrame(long t0, long t1, long t2)
    {
        try
        {
            double tick = 1000.0 / Stopwatch.Frequency;
            double render = (t1 - t0) * tick;
            double sample = (t2 - t1) * tick;
            if (_pfLastFrame != 0)
            {
                double gap = (t0 - _pfLastFrame) * tick;
                if (gap > _pfGapMax)
                {
                    _pfGapMax = gap;
                }
            }
            _pfLastFrame = t0;
            _pfFrames++;
            _pfRenderSum += render;
            _pfSampleSum += sample;
            if (render > _pfRenderMax) { _pfRenderMax = render; }
            if (sample > _pfSampleMax) { _pfSampleMax = sample; }
            if (render + sample > PerfSlowMs) { _pfSlow++; }

            long now = Environment.TickCount64;
            if (_pfWindowStart == 0)
            {
                PerfReset(now);
                return;
            }
            if (now - _pfWindowStart < PerfWindowMs)
            {
                return;
            }
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            TimeSpan pause = GC.GetTotalPauseDuration();
            Log.Write($"perf: {_pfFrames / ((now - _pfWindowStart) / 1000.0):0} fps, overlay avg {_pfRenderSum / _pfFrames:0.00} ms max {_pfRenderMax:0.00}, " +
                      $"sampling avg {_pfSampleSum / _pfFrames:0.000} ms max {_pfSampleMax:0.00}, frames over {PerfSlowMs:0} ms: {_pfSlow}, " +
                      $"longest frame gap {_pfGapMax:0.0} ms, GC {g0 - _pfGc0}/{g1 - _pfGc1}/{g2 - _pfGc2} pause {(pause - _pfGcPause).TotalMilliseconds:0.0} ms, " +
                      $"heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB; worst part ms: " +
                      string.Join(" ", PerfPartNames.Select((n, i) => $"{n} {_pfPartMax[i]:0.00}")));
            PerfReset(now);
        }
        catch
        {
        }
    }

    static void PerfReset(long now)
    {
        _pfWindowStart = now;
        _pfFrames = 0;
        _pfRenderSum = _pfRenderMax = _pfSampleSum = _pfSampleMax = _pfGapMax = 0;
        _pfSlow = 0;
        Array.Clear(_pfPartMax);
        _pfGc0 = GC.CollectionCount(0);
        _pfGc1 = GC.CollectionCount(1);
        _pfGc2 = GC.CollectionCount(2);
        _pfGcPause = GC.GetTotalPauseDuration();
    }
}
