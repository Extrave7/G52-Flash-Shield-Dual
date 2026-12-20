using System;
using EFT;
using UnityEngine;

namespace FlashShield.Plugin;

internal sealed partial class ShieldVisuals
{
    // EFT rebuilds PlayerLoop after plugin Awake. Subscribe to its first/last PostLateUpdate events
    // rather than setting another loop. EarlyUpdate also releases a pose if the previous frame aborted.
    private readonly RenderPose skinPose = new();
    private int lastPhase = -1;
    private void SetMotionLoop(bool install)
    {
        CustomPlayerLoopSystem.StartOfPostLateUpdate.OnUpdate -= BeforeSkin;
        CustomPlayerLoopSystem.EndOfFrame.OnUpdate -= ReleaseSkin;
        CustomPlayerLoopSystem.StartOfFrame.OnUpdate -= ReleaseSkin;
        if (!install) return;
        CustomPlayerLoopSystem.StartOfPostLateUpdate.OnUpdate += BeforeSkin;
        CustomPlayerLoopSystem.EndOfFrame.OnUpdate += ReleaseSkin;
        CustomPlayerLoopSystem.StartOfFrame.OnUpdate += ReleaseSkin;
        log.LogInfo("G52 armature subscribed: EFT StartOfPostLateUpdate / EndOfFrame");
    }
    private void ReleaseSkin()
    {
        try { if (skinPose.Busy) skinPose.Restore(); }
        catch (Exception ex) { Warn("restore",ex.Message); }
    }

    private void BeforeSkin()
    {
        lastPhase = Time.frameCount;
        if (disposed || rigs.Count == 0 || !enabled.Value) return;
        try
        {
            // A camera may have rendered before this phase. Its temporary pose is not an animation input.
            if (renderPose.Busy) renderPose.Restore();
            foreach (var entry in rigs)
            {
                var p = entry.Key;
                var rig = entry.Value;
                var m = rig.Motion;
                if (p && rig.Root && rig.View == View.Back)
                {
                    Position(rig,p,p.PlayerBones,View.Back,false);
                    continue;
                }
                if (p && rig.Root && m.Exiting)
                {
                    ExitArms(rig,p);
                    continue;
                }
                if (!p || !rig.Root || m.SkinFrame == Time.frameCount ||
                    !IsCurrent(p, rig)) continue;
                if (!independent.Value || !Position(rig, p, p.PlayerBones, rig.View, p.HandsController.IsAiming) || !m.Animated) continue;
                if (!AnimateArms(rig, p, skinPose, true)) continue;
                m.SkinFrame = Time.frameCount;
                rig.Mount.Shadow(p,rig.Shield,rig.View==View.First,rig.Layer);
            }
        }
        catch (Exception ex) { skinPose.Restore(); Warn("pre-skin", ex.ToString()); }
        Plugin.ResolveBash();
    }

    private sealed class HandBinding
    {
        internal Transform? Left, Right;
        internal bool FromSkin;
        private int refresh = -1;
        internal void Invalidate() => refresh=-1;
        internal void Refresh(Player p, MotionState m)
        {
            if (Time.frameCount < refresh && Left && Right) return;
            Left = Right = null;
            var body = p.PlayerBody;
            if (body && body.BodySkins != null && body.BodySkins.TryGetValue(EBodyModelPart.Hands, out var skin) && skin != null)
            {
                foreach (var renderer in skin.GetRenderers())
                {
                    if (renderer is not SkinnedMeshRenderer smr || !smr || !smr.enabled || !smr.gameObject.activeInHierarchy) continue;
                    foreach (var node in smr.bones)
                    {
                        if (!node) continue;
                        if (node.name == "Base HumanLPalm") Left = node;
                        if (node.name == "Base HumanRPalm") Right = node;
                    }
                    if (Left && Right) break;
                }
            }
            FromSkin = Left && Right;
            refresh = Time.frameCount + (FromSkin ? 150 : 24);
            if (!Left) Left = m.Left?.bone3?.transform ?? p.PlayerBones.LeftPalm;
            if (!Right) Right = m.Right?.bone3?.transform ?? p.PlayerBones.RightPalm;
        }
    }

    // Skeleton.bundle has three forearm segments; the elbow is Forearm1, not the wrist parent.
    private static bool Chain(Transform? palm, out Transform upper, out Transform lower)
    {
        lower = upper = null!;
        if (!palm) return false;
        var node = palm!.parent;
        for (int i=0; node && i<6; i++,node=node.parent)
        {
            if (node.name.EndsWith("Forearm1",StringComparison.Ordinal)) lower = node;
            if (node.name.EndsWith("Upperarm",StringComparison.Ordinal)) { upper = node; break; }
        }
        return upper && lower;
    }

    // After EFT begins a controller swap its outgoing weapon is no longer current.
    // Continue the left arm; never drive the new controller's right hand.
    private void ExitArms(Rig rig,Player p)
    {
        var m=rig.Motion;
        if(!leftArm.Value || m.GripWeight<=0 || p.LeftHandController?.InAction==true) return;
        m.Binding.Refresh(p,m);
        var l=m.Binding.Left!;
        if(!Chain(l,out var lu,out var ll)) return;
        float k=m.GripWeight;
        var old=l.position; var q=l.rotation;
        if(m.Animated && m.Bones.Bind(l,false)) m.Bones.Apply(false,m.ArmFrame,k,fingers.Value,skinPose.Capture);
        else if(fingers.Value) m.Fingers.Apply(skinPose,l,k);
        skinPose.Solve(lu,ll,l,Vector3.Lerp(old,WristPoint(rig),k),Quaternion.Slerp(q,WristRotation(rig),k),m.PoleL);
        var r=m.Binding.Right!;
        if(!m.Animated || !rig.Pistol.gameObject.activeSelf || !Chain(r,out var ru,out var rl) || !m.Bones.Bind(r,true)) return;
        var targetRot=rig.Pistol.rotation*RightFrame;
        float reach=DrawPath.Ramp(m.Curve.Draw,.70f,.77f);
        var right=Vector3.Lerp(r.position,rig.Pistol.TransformPoint(RightCenter)-targetRot*FistCenter,reach);
        var rot=Quaternion.Slerp(r.rotation,targetRot,reach);
        m.Bones.Apply(true,m.ArmFrame,reach,fingers.Value,skinPose.Capture);
        skinPose.Solve(ru,rl,r,right,rot,m.PoleR);
    }

    // Mirrored palm: fingers along -X on both sides, thumb on -Z for the right glove.
    private static readonly Quaternion RightFrame = Quaternion.LookRotation(new Vector3(-.12f,-1,0), Vector3.right);
    private static readonly Vector3 RightCenter = new(0,.003f,-.006f);

    private static Vector3 GripCorrection(Vector3 residual, float weight, float aim, float attached) =>
        Vector3.ClampMagnitude(residual, .12f) * Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.9f, 1, weight)) * (1-aim) * attached;

    // When looking steeply up the hand can leave the usual shoulder sphere. Use the
    // already captured collar rotation to recover reach without moving the sight line.
    private static void ReachFromCollar(Transform upper,Transform lower,Transform wrist,Vector3 goal)
    {
        float length=Vector3.Distance(upper.position,lower.position)+Vector3.Distance(lower.position,wrist.position)-.002f;
        var collar=upper.parent;
        if (!collar || (goal-upper.position).sqrMagnitude<=length*length) return;
        var shoulder=upper.position-collar.position;
        var line=goal-collar.position;
        float span=shoulder.magnitude*line.magnitude;
        if (span<.0001f) return;
        float cosine=(line.sqrMagnitude+shoulder.sqrMagnitude-length*length)/(2*span);
        float limit=Mathf.Acos(Mathf.Clamp(cosine,-1,1))*Mathf.Rad2Deg;
        float delta=Mathf.Clamp(Vector3.Angle(shoulder,line)-limit,0,24);
        collar.rotation=Quaternion.AngleAxis(delta,Vector3.Cross(shoulder,line))*collar.rotation;
    }

    // Rate-independent: sample the elbow for this grip position, including the player's
    // arm lengths and elbow pole. Keep a little wrist freedom instead of locking it to the forearm.
    private static void FollowRightArm(Transform upper, Transform lower, Transform wrist,
        Quaternion frame, Vector3 pole, float weight, ref Vector3 target, ref Quaternion rotation)
    {
        var grip = target + rotation * RightCenter;
        var goal = grip - rotation * RightFrame * FistCenter;
        if (!RenderPose.TryBend(upper, lower, wrist, goal, pole, out var bend, out var forearm)) return;

        var inverse = Quaternion.Inverse(frame);
        var direction = inverse * forearm.normalized;
        var arm = inverse * bend.normalized;
        float pitch = -32f * direction.y;
        float yaw = Mathf.Clamp(55f * direction.x, -46f, 12f);
        float roll = 24f * arm.x;
        var follow = Quaternion.Euler(pitch, yaw, roll);
        rotation = frame * Quaternion.Slerp(Quaternion.identity, follow, weight) * inverse * rotation;
        target = grip - rotation * RightCenter;
    }

    private bool AnimateArms(Rig rig, Player p, RenderPose save, bool early)
    {
        var m = rig.Motion;
        if (!m.Animated || m.GripWeight <= 0 || (!rig.Transfer.Active && (m.Reloading || BusyHands(p)))) return false;
        m.Binding.Refresh(p,m);
        var l = m.Binding.Left!;
        var r = m.Binding.Right!;
        if (!Chain(l,out var lu,out var ll) || !Chain(r,out var ru,out var rl))
        {
            Warn("binding", "G52 hand skin chain unavailable; using legacy hand pass");
            return false;
        }
        float k = m.GripWeight;
        var q = rig.Pistol.rotation * RightFrame;
        var right = rig.Pistol.TransformPoint(RightCenter) - q * FistCenter;
        var left = WristPoint(rig);
        var neutralRight = r.position;
        var neutralLeft = l.position;
        var bones = m.Bones;
        if (!bones.Bind(r,true) || (leftArm.Value && !bones.Bind(l,false)))
        {
            Warn("chain", "G52 unexpected collar/forearm hierarchy; using legacy hand pass");
            return false;
        }
        // Absolute baked FK first, then register the hands to the calibrated props. Both targets
        // are computed before touching the hierarchy; no dependency on the opposite wrist.
        var nativeR = r.rotation; var nativeL = l.rotation;
        int rightCount = bones.Apply(true,m.RightArmFrame,k,fingers.Value,save.Capture);
        int leftCount = leftArm.Value ? bones.Apply(false,m.ArmFrame,k,fingers.Value,save.Capture) : 0;
        var shot = rig.Shot.Track;
        var leftTurn=WristRotation(rig);
        if (rig.Transfer.Window)
        {
            rig.Transfer.Articulate(bones,true,m.RightArmFrame,k,fingers.Value);
            if (leftArm.Value)
            {
                rig.Transfer.Articulate(bones,false,m.ArmFrame,k,fingers.Value);
                rig.Transfer.Brace(bones,rig.Pistol,fingers.Value,ref left,ref leftTurn);
            }
        }
        else if (fingers.Value) { bones.Curl(shot.Finger*k); rig.Transfer.Fingers(r,k); }
        var pole = m.PoleR + m.RightArmFrame * new Vector3(.075f,0,-.12f) * (shot.Elbow*k);
        rig.Transfer.Target(ref right,ref q,ref pole);
        if (k>=.999f && Mathf.Abs(GuardMotion.Delta(p.MovementContext.Pitch))>10)
            ReachFromCollar(ru,rl,r,right);
        save.Solve(ru,rl,r,Vector3.Lerp(neutralRight,right,k),Quaternion.Slerp(nativeR,q,k),pole);
        if (leftArm.Value)
        {
            if (rig.View==View.Third && k>=.999f && m.Curve.Aim<1)
                ReachFromCollar(lu,ll,l,left);
            save.Solve(lu,ll,l,Vector3.Lerp(neutralLeft,left,k),Quaternion.Slerp(nativeL,leftTurn,k),m.PoleL);
            var correction=Vector3.ClampMagnitude(l.position-left,.12f);
            if (rig.View==View.Third)
                correction-=Vector3.Project(correction,rig.Shield.forward)*(1-m.Curve.Aim)*(1-Plugin.BashWeight(p));
            rig.Shield.position += correction * (1-rig.Transfer.Support) * Mathf.SmoothStep(0,1,Mathf.InverseLerp(.9f,1,k));
        }
        rig.Pistol.position += GripCorrection(r.position-right, k, m.Curve.Aim, rig.Transfer.Attached);
        if (early)
        {
            m.Applied++;
            m.FinalLeft=l.position; m.FinalRight=r.position;
            m.FinalL=l.rotation; m.FinalR=r.rotation;
        }
        else m.Missed++;
        if (diagnostics.Value && k >= .99f && (early ? !m.LoggedEarly : !m.LogGrip))
        {
            if (early) m.LoggedEarly=true; else m.LogGrip=true;
            log.LogInfo($"G52 dual: preSkin={early}, phase={lastPhase==Time.frameCount}, skin={m.Binding.FromSkin}, bones={leftCount}/{rightCount}, residualMm={(l.position-WristPoint(rig)).magnitude*1000:F1}/{(r.position+q*FistCenter-rig.Pistol.TransformPoint(RightCenter)).magnitude*1000:F1}");
        }
        return true;
    }
}
