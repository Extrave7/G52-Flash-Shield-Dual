using UnityEngine;

namespace FlashShield.Plugin;

// Only the exposure snapshot drives these curves. Never sample a target or a new path.
internal sealed class FlashDisorientation
{
    private readonly float start, phase, side, reactionDelay;
    private readonly Vector2 initial, turnRate, muzzleOffset;
    private readonly Vector3 travel;
    internal readonly float End;
    internal readonly FlashReaction Reaction;

    internal FlashDisorientation(Vector2 facing,float now,float until,float seed,
        FlashReaction reaction=FlashReaction.Sweep,Vector3 velocity=default,
        Vector2 angularVelocity=default,Vector3 muzzle=default)
    {
        Reaction=reaction;
        initial=facing;
        start=now;
        End=until;
        phase=seed*2*Mathf.PI;
        side=seed<.5f ? -1 : 1;
        reactionDelay=.08f+.12f*seed;
        var forward=Quaternion.Euler(0,facing.x,0)*Vector3.forward;
        velocity.y=0;
        if (reaction==FlashReaction.Flee) travel=-forward;
        if (reaction==FlashReaction.Coast || reaction==FlashReaction.RunAndFire)
            travel=velocity.sqrMagnitude>.0025f ? velocity.normalized : forward;
        turnRate=new Vector2(Mathf.Clamp(angularVelocity.x,-145,145),Mathf.Clamp(angularVelocity.y,-60,60));
        if (reaction==FlashReaction.RunAndFire && Vector3.Dot(muzzle,Quaternion.Euler(facing.y,facing.x,0)*Vector3.forward)>.85f)
        {
            var angles=Quaternion.LookRotation(muzzle).eulerAngles;
            muzzleOffset=new Vector2(Mathf.DeltaAngle(facing.x,angles.y),Mathf.DeltaAngle(facing.y,angles.x));
        }
    }

    internal bool Sprint(float now) => Reaction==FlashReaction.Flee && now>=start+reactionDelay+.27f && now<End;

    internal Vector3 Travel(float now)
    {
        if (now<start || now>=End || (Reaction==FlashReaction.Flee && !Sprint(now))) return Vector3.zero;
        return travel;
    }

    internal Vector2 Input(float now,float yaw)
    {
        Vector3 local=Quaternion.Euler(0,-yaw,0)*Travel(now);
        return new Vector2(local.x,local.z);
    }

    internal Vector2 Facing(float now)
    {
        float t=Mathf.Max(0,now-start);
        float turn=Mathf.SmoothStep(0,1,t/.20f);
        float yaw,pitch;
        switch (Reaction)
        {
            case FlashReaction.Freeze:
            case FlashReaction.Coast:
                return initial;
            case FlashReaction.Flee:
                return initial+new Vector2(side*180,-initial.y)*Mathf.SmoothStep(0,1,(t-reactionDelay)/.27f);
            case FlashReaction.RunAndFire:
                // Integrated decaying turn velocity, with gradual drift after the first reflex.
                var drift=turnRate*(.48f*(1-Mathf.Exp(-t/.48f)))+turn*muzzleOffset;
                yaw=drift.x+turn*(side*5*t+6*Mathf.Sin(t*3.7f+phase));
                pitch=drift.y+turn*(4*Mathf.Sin(t*6.2f+phase)-5);
                break;
            case FlashReaction.Panic:
                float sweep=t*(5.3f+Mathf.Cos(phase))+1.2f*Mathf.Sin(t*2.4f+phase);
                yaw=side*turn*((51+14*Mathf.Sin(3.2f*t+phase))*Mathf.Sin(sweep)+8*Mathf.Sin(12.7f*t));
                pitch=turn*(-10+11*Mathf.Sin(t*7.3f+phase)+5*Mathf.Cos(t*4.1f));
                break;
            default:
                yaw=turn*side*(28*Mathf.Cos(t*6.8f-1.25f)+9*Mathf.Sin(t*12+phase));
                pitch=turn*(-13+12*Mathf.Sin(t*8.7f+phase));
                break;
        }
        return new Vector2(initial.x+yaw,Mathf.Clamp(initial.y+pitch,-65,65));
    }

    internal bool Burst(float now)
    {
        if (now>=End) return false;
        if (Reaction==FlashReaction.RunAndFire || Reaction==FlashReaction.Panic) return now>=start+reactionDelay;
        float t=now-start-.21f;
        return Reaction==FlashReaction.Sweep && t>=0 && Mathf.Repeat(t,.54f+.09f*Mathf.Sin(phase))<.17f;
    }

    internal Vector3 Scatter(float now,Vector2 jitter)
    {
        var angles=Facing(now)+jitter*9;
        return Quaternion.Euler(angles.y,angles.x,0)*Vector3.forward;
    }
}
