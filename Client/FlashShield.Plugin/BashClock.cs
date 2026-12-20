using System;

namespace FlashShield.Plugin;

// Play at 60 authored frames/s. A long frame still presents contact exactly once.
internal sealed class BashClock
{
    internal const float Contact = 429;
    internal const float Push = 419.5f;
    internal const float ContactSeconds = (Push-406+(Contact-Push)/1.5f)/60;
    internal bool Pushing => Frame>=Push;
    internal float Frame { get; private set; }
    internal bool Active => Frame>0;
    private float elapsed;

    internal void Begin()
    {
        if (Active) return;
        elapsed=0;
        Frame=406;
    }

    internal void Cancel() => Frame=0;

    internal bool Advance(float dt)
    {
        if (!Active || dt<=0) return false;
        elapsed+=dt;
        float next=406+elapsed*60;
        if (next>=Push) next=elapsed<ContactSeconds ? Push+(next-Push)*1.5f : Contact+(elapsed-ContactSeconds)*60;
        if (Frame<Contact && next>=Contact)
        {
            Frame=Contact;
            return true;
        }
        Frame=next>=479 ? 0 : next;
        return false;
    }

    internal static void Distribute(float[] parts)
    {
        float total=0;
        foreach (var health in parts) total+=Math.Max(0,health);
        for (int i=0;i<parts.Length;i++)
            parts[i]=total>0 ? 300f*Math.Max(0,parts[i])/total : 0;
    }
}

internal sealed class KnockdownClock
{
    private float start, until, progress;
    internal bool Falling => progress<1;
    internal bool CanLower => progress>=.55f;
    internal bool Locked(float now) => now<until;

    internal float Begin(float now,float duration,bool prone=false)
    {
        start=now;
        until=Math.Max(until,now+duration);
        progress=prone ? 1 : 0;
        return until-now;
    }

    internal (float back,float up) Advance(float now)
    {
        float t=Math.Clamp((now-start)/.24f,progress,1);
        static float Arc(float u) => .4f*u*(1-u);
        float back=2.82f*(t-progress)*(2-t-progress);
        float up=Arc(t)-Arc(progress);
        progress=t;
        return (back,up);
    }
}
