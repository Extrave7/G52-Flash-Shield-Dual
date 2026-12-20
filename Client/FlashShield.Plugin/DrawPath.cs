using UnityEngine;

namespace FlashShield.Plugin;

// View-relative targets, sampled in both directions. The handle moves in a short shoulder arc;
// the panel folds around that handle rather than orbiting its visual centre.
internal static class DrawPath
{
    internal static float Ramp(float t,float a,float b) => Mathf.SmoothStep(0,1,Mathf.InverseLerp(a,b,t));
    internal static float Right(float t) => Ramp(t,.74f,1);
    internal static void Panel(float t,Vector3 handle,ref Vector3 center,ref Quaternion rotation)
    {
        if(t>=.74f) return;
        float turn=Ramp(t,.06f,.64f), lift=Ramp(t,.25f,.59f), settle=Ramp(t,.59f,.74f);
        var goal=center+rotation*handle;
        var fist=new Vector3(
            Mathf.Lerp(-.36f,goal.x,Ramp(t,.20f,.64f))-.085f*Mathf.Sin(Mathf.PI*Ramp(t,0,.50f)),
            Mathf.Lerp(-.06f,-.21f,Ramp(t,0,.24f))+(goal.y+.21f+.067f)*lift-.067f*settle,
            Mathf.Lerp(-.25f,goal.z,Ramp(t,.035f,.46f))+.11f*Mathf.Sin(Mathf.PI*Ramp(t,.16f,.61f)));
        var sweep=Quaternion.Euler(13*(1-turn),-154*(1-turn),62*(1-lift)-4*(lift-settle));
        rotation=sweep*Quaternion.Slerp(Quaternion.identity,rotation,turn);
        center=fist-rotation*handle;
    }
    internal static void Prop(float t,Vector3 handle,ref Vector3 center,ref Quaternion rotation)
    {
        if(t>=1) return;
        float k=Right(t);
        var fist=Vector3.Lerp(new Vector3(.255f,-.49f,.055f),center+rotation*handle,k);
        fist+=new Vector3(.089f,.032f,-.055f)*(4*k*(1-k));
        rotation=Quaternion.Slerp(Quaternion.Euler(56,-12,-29),rotation,k);
        center=fist-rotation*handle;
    }
}
