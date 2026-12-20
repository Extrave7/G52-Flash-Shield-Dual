using System;

namespace FlashShield.Plugin;

internal sealed class FlashClock
{
    internal const float Cooldown=7;
    internal const float Recovery=1;
    internal const float TriggerDelay=.085f;
    internal const float Range=8;
    internal const float Cone=120;
    private float burstAt, readyAt;
    private bool chargePlayed;
    internal bool StartCharge(float now,float length)
    {
        if (!Charging || chargePlayed || length<=0 || now>=readyAt || now<readyAt-length) return false;
        chargePlayed=true;
        return true;
    }
    internal bool Pending { get; private set; }
    internal bool Charging { get; private set; }
    internal bool Recovering { get; private set; }
    internal float Elapsed(float now) => now-burstAt;
    internal static bool CanFlash(bool aiming,float aimWeight) => !aiming && aimWeight<=0;

    internal bool Trigger(float now)
    {
        if (Pending || Charging) return false;
        Pending=true;
        burstAt=now+TriggerDelay;
        return true;
    }
    internal bool Emit(float now)
    {
        if (!Pending || now<burstAt) return false;
        Pending=false;
        Charging=Recovering=true;
        burstAt=now;
        chargePlayed=false;
        readyAt=now+Cooldown;
        return true;
    }
    internal bool Complete(float now)
    {
        if (!Charging || now<readyAt) return false;
        Charging=Recovering=false;
        return true;
    }
    internal void Interrupt() => Recovering=Pending=false;
    internal void Reset() => Charging=Recovering=Pending=false;
    internal float Recoil(float now)
    {
        if (!Recovering) return 0;
        return RecoilAt(Elapsed(now));
    }
    internal static float RecoilAt(float elapsed)
    {
        float t=Math.Clamp(elapsed/Recovery,0,1);
        if (t<.065f) return 1-MathF.Pow(1-t/.065f,2);
        float u=(t-.065f)/.935f;
        return (1-u)*(1-u)*(1+.8f*u);
    }
    internal static float Strength(float distance,float forwardDot,float facingDot)
    {
        // 120 degrees across the emitting face. Native visual exposure also depends on gaze.
        if (!(distance>0 && distance<Range && forwardDot>=.5f && facingDot>0)) return 0;
        return Math.Clamp((Range-distance)/(Range-2),0,1)*Math.Min(1,facingDot);
    }
}
