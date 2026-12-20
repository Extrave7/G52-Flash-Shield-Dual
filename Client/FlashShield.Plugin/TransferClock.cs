using System;

namespace FlashShield.Plugin;

// Native markers drive C1 and single-mag operations. The first-person takes are sampled
// from elapsed game time, including the recovery after EFT has returned to idle.
internal sealed class TransferClock
{
    internal enum Route { Swap, Drop, Insert, Remove }
    internal Route Path { get; private set; }
    internal bool Empty { get; private set; }
    internal bool Active { get; private set; }
    internal bool Returning { get; private set; }
    internal float Phase { get; private set; }
    internal float Weight { get; private set; }
    internal const int Frames = 90;
    private const int FramesPerSecond = 33;
    private double elapsed;
    internal float Seconds => (float)elapsed;
    internal float ReferenceFrame => Math.Min(Frames-1, Seconds*FramesPerSecond);
    internal bool ReferenceDone => elapsed*FramesPerSecond >= Frames-0.0001;
    private float speed, release;
    private bool pulled, stowed, appeared, inserted;

    internal void Begin(Route path, bool empty, float multiplier)
    {
        Path = path;
        Empty = empty;
        speed = multiplier > 0 ? Math.Clamp(multiplier,.55f,2.4f) : 1;
        Active = true;
        Returning = pulled = stowed = appeared = inserted = false;
        elapsed = 0;
        Phase = release = 0;
        Weight = 1;
    }

    internal void Clear()
    {
        Active = Returning = false;
        Weight = Phase = 0;
    }

    internal static float Ease(float from, float to, float t)
    {
        float x = Math.Clamp((t-from)/(to-from),0,1);
        return x*x*(3-2*x);
    }

    // Hold near contact until the game confirms the next stage. A mastery animation can
    // signal 'appeared' before 'pulled'; never rewind, or skip the retained prop in that case.
    internal void Sample(float dt, bool removed, bool putAway, bool fetched, bool seated)
    {
        if (!Active || Returning) return;
        elapsed += Math.Max(0,dt);
        pulled |= removed;
        stowed |= putAway;
        appeared |= fetched;
        inserted |= seated;
        bool insertOnly = Path == Route.Insert, removeOnly = Path == Route.Remove;
        float gate, catchUp;
        if (inserted) { gate=1; catchUp=.726f; }
        else if (!insertOnly && !pulled && !stowed) { gate=.30f; catchUp=0; }
        else if (removeOnly && stowed) { gate=1; catchUp=.54f; }
        else if (!removeOnly && appeared) { gate=.704f; catchUp=.53f; }
        else if (!insertOnly && !stowed && Path!=Route.Drop) { gate=.463f; catchUp=.32f; }
        else { gate=.526f; catchUp=insertOnly ? 0 : .46f; }
        float rate = speed / (Path == Route.Drop ? 1.65f : insertOnly || removeOnly ? 1.62f : 2.08f);
        if (Phase>.725f && Empty) rate *= .76f;
        // Catch up to an early marker over several samples, never by snapping poses.
        float step = Math.Clamp(dt,0,.065f) * (rate + Math.Clamp((catchUp-Phase)*5,0,.94f));
        Phase = Math.Max(Phase, Math.Min(gate,Phase+step));
    }

    // The last sample occupies one frame. A completed reload may enter Idling in the
    // same update as MagIn, without a render pass observing the inserted flag.
    internal void FinishReference(float dt)
    {
        elapsed += Math.Max(0,dt);
        if (ReferenceDone) Clear();
    }

    // A native interruption never runs a fabricated completion. Hold the last sampled shape
    // and blend it into the newly computed guard, dropping transient renderers immediately.
    internal void End(float dt, bool reference=false)
    {
        if (!Active) return;
        Returning = true;
        release += Math.Clamp(dt,0,.065f);
        Weight = 1-Ease(0,.15f,release);
        if (Weight<=0 || (reference ? ReferenceDone : Phase>=1)) Clear();
    }
}
