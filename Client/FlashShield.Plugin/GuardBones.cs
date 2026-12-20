using System;
using UnityEngine;

namespace FlashShield.Plugin;

// Ordered channels used by both the Unity baker and the private runtime armature.
// Collar is view-relative. All descendants store local rotations, never translations or scales.
internal sealed class GuardBones
{
    internal const int Side = 21, Count = Side * 2;
    internal readonly Quaternion[] Rotation = new Quaternion[Count];
    private readonly Transform[] nodes = new Transform[Count];
    private static readonly string[] parts = {"Collarbone","Upperarm","Forearm1","Forearm2","Forearm3","Palm"};
    internal static string Name(int i)
    {
        int j=i%Side;
        return "Base Human"+(i<Side?"L":"R")+(j<6?parts[j]:$"Digit{(j-6)/3+1}{(j-6)%3+1}");
    }
    internal static int Parent(int i)
    {
        int j=i%Side;
        return j==0 ? -1 : j>=6 && (j-6)%3==0 ? i-j+5 : i-1;
    }
    internal void Create(Transform root)
    {
        for (int i=0;i<Count;i++)
        {
            int parent=Parent(i);
            nodes[i]=new GameObject(Name(i)).transform;
            nodes[i].SetParent(parent<0?root:nodes[parent],false);
        }
    }
    internal void Read(GuardBones output, float weight)
    {
        for(int i=0;i<Count;i++)
        {
            var q=nodes[i].localRotation;
            output.Rotation[i]=weight>=1?q:Quaternion.Slerp(output.Rotation[i],q,weight);
        }
    }
    private readonly Transform?[] cached = new Transform?[Count];
    internal bool Bind(Transform palm, bool right)
    {
        int start=right?Side:0;
        if(cached[start+5]==palm && cached[start] && cached[start+Side-1]) return true;
        Transform? cursor=palm;
        for(int i=start+5;i>=start;i--)
        {
            if(!cursor || cursor!.name!=Name(i)) { cached[start+5]=null; return false; }
            cached[i]=cursor;
            cursor=cursor.parent;
        }
        for(int i=start+6;i<start+Side;i++)
        {
            var parent=cached[Parent(i)];
            cached[i]=parent ? parent!.Find(Name(i)) : null;
        }
        return true;
    }
    // Called after Apply has captured the three authored index joints. Never accumulate rotations across frames.
    internal void Curl(float amount)
    {
        for (int j=0;j<3;j++)
        {
            var t=cached[Side+9+j];
            if(t) t!.localRotation*=Quaternion.AngleAxis(amount*(j==0?6:j==1?13:8),Vector3.forward);
        }
    }
    // These transforms are already saved by Apply. Roll is shared between the two twist links.
    internal void Shift(bool right, Quaternion frame, Vector3 degrees, float roll)
    {
        int start=right ? Side : 0;
        var collar=cached[start]!;
        collar.rotation=frame*Quaternion.Euler(degrees)*Quaternion.Inverse(frame)*collar.rotation;
        cached[start+3]!.localRotation*=Quaternion.AngleAxis(.4f*roll,Vector3.right);
        cached[start+4]!.localRotation*=Quaternion.AngleAxis(.6f*roll,Vector3.right);
    }

    internal void Finger(int digit, Quaternion turn, float weight)
    {
        var joint=cached[digit<15 ? 6+digit : Side+6+digit-15];
        if (joint) joint!.localRotation=Quaternion.Slerp(joint.localRotation,turn,weight);
    }

    internal Vector3 ThumbPad(Vector3 fallback)
    {
        var tip=cached[8];
        if (!tip) return fallback;
        var palm=cached[5]!;
        return Quaternion.Inverse(palm.rotation)*(tip!.TransformPoint(Vector3.left*.023f)-palm.position);
    }

    internal int Apply(bool right, Quaternion frame, float weight, bool fingers, Action<Transform> save)
    {
        int start=right?Side:0, applied=0;
        for(int i=start;i<start+(fingers?Side:6);i++)
        {
            var t=cached[i];
            if(!t) continue;
            save(t!);
            if(i==start) t!.rotation=Quaternion.Slerp(t.rotation,frame*Rotation[i],weight);
            else t!.localRotation=Quaternion.Slerp(t.localRotation,Rotation[i],weight);
            applied++;
        }
        return applied;
    }
}
