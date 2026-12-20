using System.IO;
using UnityEngine;
using static FlashShield.Plugin.TransferClock;

namespace FlashShield.Plugin;

// Two camera-space takes sampled at 33 Hz. The native operation owns inventory and action availability.
internal static class WindowReload
{
    internal static float Seat(bool empty) => empty ? 55 : 60;
    internal static float Fetch(bool empty) => empty ? 32 : 42;
    internal static float Stow(bool empty) => empty ? 25 : 31;
    internal static float Support(float f,bool empty) => empty
        ? Ease(3,7,f)*(1-Ease(68,73,f))
        : Ease(4,8,f)*(1-Ease(71,76,f));
    internal static float Slide(float frame) => 1-Ease(72,74,frame);

    private sealed class Key
    {
        internal MotionC.Pose Pose;
        internal Vector3 Pad, Thumb, CollarL, CollarR;
        internal Quaternion SupportTurn;
        internal float RollL, RollR;
        internal readonly Quaternion[] Digits=new Quaternion[30];
    }

    private const int Length=Frames;
    private static readonly Key[] keys=Read();
    private static Key[] Read()
    {
#if UNITY_EDITOR
        using var stream=File.OpenRead("../Client/FlashShield.Plugin/WindowReload.bin");
#else
        using var stream=typeof(WindowReload).Assembly.GetManifestResourceStream("G52.WindowReload");
#endif
        using var reader=new BinaryReader(stream!);
        if (reader.ReadUInt32()!=0x57323547 || stream!.Length!=4+2*Length*172*sizeof(float))
            throw new InvalidDataException("Invalid G52 window reload");
        Vector3 Point() => new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());
        Quaternion Turn() => new Quaternion(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()).normalized;
        var frames=new Key[Length*2];
        for (int i=0;i<frames.Length;i++)
        {
            var key=frames[i]=new Key();
            key.Pose=new MotionC.Pose {
                Shield=Point(), ShieldRot=Turn(), Prop=Point(), PropRot=Turn(),
                Hand=Point(), HandRot=Turn(), Trim=Point(), TrimRot=Turn()
            };
            key.Pad=Point(); // centre of the distal thumb pad in P12 space
            key.SupportTurn=Turn();
            key.Thumb=Point(); // fallback when finger animation is disabled
            key.Pose.LeftPole=Point(); key.Pose.RightPole=Point();
            key.CollarL=Point(); key.CollarR=Point();
            key.RollL=reader.ReadSingle(); key.RollR=reader.ReadSingle();
            for (int j=0;j<key.Digits.Length;j++) key.Digits[j]=Turn();
        }
        return frames;
    }

    private static float Pair(float f,bool empty,out Key a,out Key b)
    {
        f=Mathf.Clamp(f,0,Length-1);
        int i=Mathf.Min((int)f,Length-2);
        int index=i+(empty ? Length : 0);
        a=keys[index]; b=keys[index+1];
        return f-i;
    }

    // Catmull-Rom preserves the measured keys and matches velocity across sample boundaries.
    private static Vector3 Curve(Vector3 before,Vector3 a,Vector3 b,Vector3 after,float t)
    {
        var start=(b-before)*.5f;
        var end=(after-a)*.5f;
        return a+(b-a)*(t*t*(3-2*t))+t*(1-t)*((1-t)*start-t*end);
    }

    internal static MotionC.Pose Sample(float f,bool empty,bool drop)
    {
        float t=Pair(f,empty,out var first,out var second);
        var a=first.Pose;
        var b=second.Pose;
        int i=Mathf.Clamp((int)f,0,Length-2);
        int offset=empty ? Length : 0;
        var prev=keys[offset+Mathf.Max(0,i-1)].Pose;
        var next=keys[offset+Mathf.Min(Length-1,i+2)].Pose;
        var pose=new MotionC.Pose {
            Shield=Curve(prev.Shield,a.Shield,b.Shield,next.Shield,t), ShieldRot=Quaternion.Slerp(a.ShieldRot,b.ShieldRot,t),
            Prop=Curve(prev.Prop,a.Prop,b.Prop,next.Prop,t), PropRot=Quaternion.Slerp(a.PropRot,b.PropRot,t),
            Hand=Curve(prev.Hand,a.Hand,b.Hand,next.Hand,t), HandRot=Quaternion.Slerp(a.HandRot,b.HandRot,t),
            Trim=Curve(prev.Trim,a.Trim,b.Trim,next.Trim,t), TrimRot=Quaternion.Slerp(a.TrimRot,b.TrimRot,t),
            LeftPole=Curve(prev.LeftPole,a.LeftPole,b.LeftPole,next.LeftPole,t), RightPole=Curve(prev.RightPole,a.RightPole,b.RightPole,next.RightPole,t)
        };
        if (f<=16 || f>=Seat(empty))
        {
            pose.Trim=pose.Prop;
            pose.TrimRot=pose.PropRot;
        }
        if (drop && f<Fetch(empty))
        {
            float free=Ease(16,23,f)*(1-Ease(Fetch(empty)-5,Fetch(empty),f));
            pose.Hand=Vector3.Lerp(pose.Hand,new Vector3(.174f,-.244f,.176f),free);
        }
        return pose;
    }

    // Apply after GuardBones.Apply has captured the original hierarchy, before solving either IK chain.
    internal static void Articulate(GuardBones bones,bool right,Quaternion frame,float f,bool empty,
        bool drop,float weight,bool fingers)
    {
        float t=Pair(f,empty,out var a,out var b);
        var collar=right ? Vector3.Lerp(a.CollarR,b.CollarR,t) : Vector3.Lerp(a.CollarL,b.CollarL,t);
        float roll=right ? Mathf.Lerp(a.RollR,b.RollR,t) : Mathf.Lerp(a.RollL,b.RollL,t);
        bones.Shift(right,frame,collar*weight,roll*weight);
        if (!fingers) return;
        int start=right ? 15 : 0;
        float free=right && drop ? Ease(16,21,f)*(1-Ease(Fetch(empty)-5,Fetch(empty),f)) : 0;
        for (int i=start;i<start+15;i++)
        {
            var turn=Quaternion.Slerp(a.Digits[i],b.Digits[i],t);
            if (free>0) turn=Quaternion.Slerp(turn,keys[36].Digits[i],free);
            bones.Finger(i,turn,weight);
        }
    }

    internal static Vector3 Contact(float f,bool empty)
    {
        float t=Pair(f,empty,out var a,out var b);
        return Vector3.Lerp(a.Pad,b.Pad,t);
    }

    // Solve backwards from the moving contact on the wall-corrected pistol. Keep the
    // other four fingers behind the frame. Never use last frame's solved wrist as a target.
    internal static void Brace(GuardBones bones,Vector3 prop,Quaternion turn,float f,bool empty,
        float support,bool fingers,ref Vector3 wrist,ref Quaternion rotation)
    {
        if (support<=0) return;
        float t=Pair(f,empty,out var a,out var b);
        var grip=turn*Quaternion.Slerp(a.SupportTurn,b.SupportTurn,t);
        var thumb=Vector3.Lerp(a.Thumb,b.Thumb,t);
        if (fingers) thumb=bones.ThumbPad(thumb);
        var goal=prop+turn*Contact(f,empty)-grip*thumb;
        wrist=Vector3.Lerp(wrist,goal,support);
        rotation=Quaternion.Slerp(rotation,grip,support);
    }
}
