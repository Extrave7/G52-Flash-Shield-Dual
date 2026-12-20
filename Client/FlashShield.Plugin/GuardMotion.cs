using System;

namespace FlashShield.Plugin;

// Unitless animation channels; no Unity dependency, so offline checks exercise the shipped curves.
internal sealed class GuardMotion
{
    private float from, elapsed, lastYaw, lastPitch;
    internal float Walk, WalkPhase;
    internal bool Running;
    private bool target, sampled;
    internal float Aim, Draw, Sprint, Reload, LagX, LagY, Seconds, Phase, StepFraction;
    private float slope = 3;
    internal static float Ease(float t, float strength = 3)
    {
        t = Math.Clamp(t, 0, 1);
        // Damped reach: start at rest, accelerate briefly, then settle exponentially.
        // Normalize the finite tail so registration still ends at exactly duration.
        if (t <= 0 || t >= 1) return t;
        float k = 2 * Math.Clamp(strength,1,5);
        float x = k * t;
        return (1 - (1+x)*MathF.Exp(-x)) / (1 - (1+k)*MathF.Exp(-k));
    }
    // C1: retract on the near side of the panel, cross low, then extend.
    // Both directions and mid-motion reversals use the same eased Aim channel.
    internal static (float cross, float tuck, float side, float drop, float push) BehindShield(float a)
    {
        static float Ramp(float value, float start, float end)
        {
            float t = Math.Clamp((value - start) / (end - start), 0, 1);
            return t*t*(3 - 2*t);
        }
        float tuck = Ramp(a, 0, .33f) * (1 - Ramp(a, .655f, 1));
        float cross = Ramp(a, .255f, .78f);
        float drop = .071f * Ramp(a, 0, .42f) * (1 - Ramp(a, .48f, .86f));
        float push = .092f * Ramp(a, 0, .32f) * (1 - Ramp(a, .73f, 1));
        return (cross, tuck, .026f*tuck*(1-cross), drop, push);
    }
    internal static float EdgeShift(float center, float tip) => Math.Clamp(center + .345f + .012f - tip, 0, .22f);
    internal static float ShieldPitch(float pitch, float aim)
    {
        float view=Delta(pitch);
        float hip=Math.Clamp(view,-10,10);
        return hip+(view-hip)*aim;
    }
    internal static float Delta(float x) => x - 360 * MathF.Floor((x + 180) / 360);
    internal static float Move(float x, bool positive, float step) => Math.Clamp(x + (positive ? step : -step), 0, 1);
    internal void Stow(float dt, float seconds) => Draw = Move(Draw, false, Math.Clamp(dt, 0, .06f) / seconds);
    internal void Update(float dt, bool aim, bool run, bool reload, float duration, float speed, float yaw, float pitch, float drawSeconds, float exitDuration = .35f, float strength = 3)
    {
        dt = Math.Clamp(dt, 0, .06f);
        aim &= !reload && !run;
        if (target != aim || Seconds <= 0)
        {
            target = aim; from = Aim; elapsed = 0;
            Seconds = Math.Clamp(aim ? duration : exitDuration, .2f, 1f);
            slope = strength;
        }
        float prev = Aim;
        elapsed += dt;
        float t = elapsed + .000001f >= Seconds ? 1 : elapsed / Seconds;
        Aim = from + ((target ? 1f : 0f) - from) * Ease(t,slope);
        // Convert absolute progress to an incremental Lerp factor for EFT's camera.
        float remaining = target ? 1 - prev : prev;
        StepFraction = remaining > 0 ? Math.Clamp(Math.Abs(Aim - prev) / remaining, 0, 1) : -1;
        Draw = Move(Draw, true, dt / drawSeconds);
        Running = run && !reload;
        Sprint = Move(Sprint, Running, dt / (Running ? .34f : .27f));
        Walk += (Math.Clamp((speed-.08f)/1.6f,0,1)-Walk)*(1-MathF.Exp(-dt*12));
        WalkPhase = (WalkPhase + dt * (.64f + .24f*Math.Clamp(speed,0,4)) * (2*MathF.PI)) % (2*MathF.PI);
        if (Sprint > 0) Phase = (Phase + dt * (1.35f + .105f * Math.Clamp(speed, 0, 8)) * (2 * MathF.PI)) % (2 * MathF.PI);
        Reload = Move(Reload, reload, dt / .13f);
        if (dt <= 0) return;
        float dx = Delta(yaw - lastYaw), dy = Delta(pitch - lastPitch);
        lastYaw = yaw; lastPitch = pitch;
        if (!sampled || Math.Abs(dx) > 55 || Math.Abs(dy) > 55) { LagX = LagY = 0; sampled = true; return; }
        float k = 1 - MathF.Exp(-dt * 14);
        LagX += (Math.Clamp(-dx / (dt * 240), -1, 1) - LagX) * k;
        LagY += (Math.Clamp(dy / (dt * 200), -1, 1) - LagY) * k;
    }
}
