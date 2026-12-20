using System;
using System.IO;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FlashShield.Plugin;

// A private target rig, never the character's Animator or a pooled EFT asset.
internal sealed class GuardAnimator : IDisposable
{
    internal struct Pose
    {
        internal Vector3 Left, Right, PoleL, PoleR, HipRight;
        internal Quaternion L, R, Bank, HipRotation;
        internal static Pose Mix(Pose a, Pose b, float t) => new()
        {
            Left = Vector3.Lerp(a.Left,b.Left,t), Right = Vector3.Lerp(a.Right,b.Right,t),
            PoleL = Vector3.Lerp(a.PoleL,b.PoleL,t), PoleR = Vector3.Lerp(a.PoleR,b.PoleR,t),
            L = Quaternion.Slerp(a.L,b.L,t), R = Quaternion.Slerp(a.R,b.R,t)
        };
    }

    private readonly string path;
    private GameObject root = null!;
    private Transform l = null!, r = null!, pl = null!, pr = null!, bank = null!;
    private AssetBundle? bundle;
    private AnimationClip runIn = null!, runOut = null!;
    private AnimationClip guard = null!, walk = null!, stride = null!, lean = null!, raise = null!, enter = null!, brace = null!;
    private readonly GuardBones bones = new();
    private float retry;
    internal GuardAnimator(string folder) => path = Path.Combine(folder,"g52motion.bundle");
    private AnimationClip Load(string name)
    {
        var clip = bundle!.LoadAsset<AnimationClip>("assets/guard/"+name+".anim");
        if (!clip || clip.length <= 0) throw new InvalidDataException(name);
        clip.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        return clip;
    }
    private Transform Child(string name)
    {
        var t = new GameObject(name).transform;
        t.SetParent(root.transform, false);
        return t;
    }
    internal bool Ensure()
    {
        if (root && guard && walk && stride && lean && raise && enter && brace && runIn && runOut && bank) return true;
        if (Time.unscaledTime < retry) return false;
        retry = Time.unscaledTime + 5;
        Dispose();
        if (!File.Exists(path)) throw new FileNotFoundException(path);
        bundle = AssetBundle.LoadFromFile(path);
        if (!bundle) throw new InvalidDataException(path);
        guard = Load("guard"); stride = Load("stride"); lean = Load("lean"); raise = Load("raise");
        runIn = Load("sprintin"); runOut = Load("sprintout");
        walk = Load("walk"); enter = Load("enter"); brace = Load("brace");
        root = new GameObject("G52 armature") { hideFlags = HideFlags.HideAndDontSave };
        bones.Create(root.transform);
        Object.DontDestroyOnLoad(root);
        l = Child("L"); r = Child("R"); pl = Child("PoleL"); pr = Child("PoleR"); bank = Child("Bank");
        retry = 0;
        return true;
    }
    private Pose Read(AnimationClip clip, float time)
    {
        clip.SampleAnimation(root, time);
        return new Pose { Left=l.localPosition, Right=r.localPosition, L=l.localRotation, R=r.localRotation,
            PoleL=pl.localPosition, PoleR=pr.localPosition, Bank=bank.localRotation };
    }
    internal Pose Sample(GuardMotion curve, float tilt, GuardBones output, float wall)
    {
        var pose = Read(guard, Time.time % guard.length);
        bones.Read(output,1);
        void Blend(AnimationClip clip, float t, float w, bool armsOnly=false)
        {
            if (w<=0) return;
            var next=Read(clip,t*clip.length);
            if(!armsOnly) pose=Pose.Mix(pose,next,w);
            bones.Read(output,w);
        }
        Blend(walk,curve.WalkPhase/(2*Mathf.PI),curve.Walk);
        var hip = pose;
        Blend(raise,curve.Aim,Mathf.Clamp01(curve.Aim*6));
        float sprint=curve.Sprint;
        if (sprint>0)
        {
            Blend(curve.Running ? runIn : runOut,curve.Running ? sprint : 1-sprint,DrawPath.Ramp(sprint,0,.26f));
            Blend(stride,curve.Phase/(2*Mathf.PI),DrawPath.Ramp(sprint,.68f,1));
        }
        // Wall translation is already applied to the props by PhysX. Only tuck the elbows here.
        Blend(brace,Mathf.Clamp01(wall/.22f),Mathf.Clamp01(wall/.13f)*(1-curve.Aim),true);
        Blend(enter,curve.Draw,1-DrawPath.Ramp(curve.Draw,.70f,1),true);
        // Keep the unraised anchor so the ADS route does not inherit Raise's lateral sweep.
        pose.HipRight = hip.Right;
        pose.HipRotation = hip.R;
        pose.Bank = Read(lean, Mathf.InverseLerp(-5,5,tilt)*lean.length).Bank;
        return pose;
    }
    public void Dispose()
    {
        if (root) Object.Destroy(root);
        root = null!;
        if (bundle) bundle!.Unload(true);
        bundle = null;
    }
}
