using UnityEngine;

namespace FlashShield.Plugin;

// Authored time channels measured from an actual animation event, not from input.
internal sealed class ShotMotion
{
    private float start=-100, carry, squeeze, bias;
    private int tick=-1;
    internal float Cycle, Finger, Accent, Kick, Elbow, Yaw;
    private static float Pulse(float age,float peak,float decay)
    {
        if(age<0 || age>=peak+decay) return 0;
        if(age<peak) return 1-Mathf.Pow(1-age/peak,3);
        float x=(age-peak)/decay;
        return (1-x)*(1-x)*(1+2*x)*Mathf.Exp(-2*x);
    }
    internal void Fire(float now)
    {
        carry=Mathf.Clamp(Kick,0,.4f);
        bias=.56f+.44f*Mathf.Sin(31.7f*now);
        start=now; tick=-1;
    }
    internal void Sample(float now,int frame,float dt,bool pressed,bool hold)
    {
        if(tick==frame) return;
        tick=frame;
        float t=now-start;
        // Make a single event visible even at low frame rates; stagger knuckles, wrist and elbow.
        squeeze=Mathf.MoveTowards(squeeze,pressed?1:0,dt*(pressed?24:12));
        Finger=Mathf.Max(squeeze,Pulse(t+.025f,.03f,.114f));
        Cycle=hold?1:Pulse(t+.012f,.026f,.095f);
        Accent=Pulse(t+.018f,.021f,.064f);
        Kick=(1+carry)*Pulse(t+.009f,.047f,.23f)-.073f*Pulse(t-.148f,.067f,.14f);
        Elbow=Pulse(t-.016f,.054f,.255f);
        Yaw=bias*Pulse(t,.056f,.2f);
    }
    internal void Apply(Transform prop,Vector3 grip,float weight)
    {
        var q=prop.rotation;
        var hand=prop.TransformPoint(grip);
        var rotated=q*Quaternion.Euler(-8.1f*Kick*weight,1.9f*Yaw*weight,-2.4f*Elbow*weight);
        hand+=q*new Vector3(.004f*Yaw,.008f*Elbow,-.026f*Kick-.009f*Elbow)*weight;
        prop.SetPositionAndRotation(hand-rotated*grip,rotated);
    }
}
