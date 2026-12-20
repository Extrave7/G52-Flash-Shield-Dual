using System;
using System.Collections.Generic;

namespace FlashShield.Plugin;

// Per player. The DSP mixer owns the deadlines, not LateUpdate. A scheduled
// AudioSource cannot be reused even when isPlaying is false before its start.
internal sealed class StepDelay
{
    internal const int DefaultMs = 130, MaxMs = 500;
    private readonly List<double> busyUntil = new(4);
    private int? lastFrame;

    internal bool TrySchedule(int frame, double dspTime, int delayMs, double duration,
        out (int Channel, double Start) step)
    {
        step = default;
        // Collapse duplicate hooks on one native tick only. A short next step
        // (e.g. a sprint exit) is independent, even if the old clip hasn't begun.
        if (lastFrame == frame || !double.IsFinite(dspTime) || !(duration > 0)) return false;
        lastFrame = frame;
        double start = dspTime + Math.Clamp(delayMs, 0, MaxMs) / 1000d;
        int channel = 0;
        while (channel < busyUntil.Count && busyUntil[channel] > dspTime) ++channel;
        if (channel == busyUntil.Count) busyUntil.Add(0);
        busyUntil[channel] = start + duration;
        step = (channel, start);
        return true;
    }
}
