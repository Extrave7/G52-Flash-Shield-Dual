using EFT;
using UnityEngine;
using static FlashShield.Plugin.TransferClock;

namespace FlashShield.Plugin;

internal sealed partial class ShieldVisuals
{
    // C1 controls are absolute actor-space targets. Solve both arms after clearance.
    private static void ReviewTargets(Rig rig, Player player, Vector3 origin, Quaternion axes,
        Quaternion lean, ref Vector3 center, ref Quaternion rotation)
    {
        var m=rig.Motion;
        var frame=m.Animated ? m.ArmFrame : lean;
        float sample=Plugin.BashFrame(player);
        float weight;
        if (sample>0) weight=Plugin.BashWeight(player);
        else if (rig.Transfer.Review)
        {
            sample=rig.Transfer.ReviewFrame;
            weight=rig.Transfer.ReviewWeight;
        }
        else
        {
            if (!m.Animated || m.Reloading || rig.Transfer.Active || BusyHands(player)) return;
            sample=m.Run.Frame;
            weight=m.Run.Weight*(1-m.Curve.Aim);
        }
        weight*=DrawPath.Ramp(m.Curve.Draw,.74f,1);
        if (weight<=0 && !rig.Transfer.Review) return;
        var pose=rig.Transfer.Review ? rig.Transfer.ReviewPose : MotionC.Sample(sample);
        center=Vector3.Lerp(center,origin+frame*pose.Shield,weight);
        rotation=Quaternion.Slerp(rotation,frame*pose.ShieldRot,weight);
        m.ReferenceCenter=Vector3.Lerp(m.ReferenceCenter,center,weight);
        m.ReferenceRotation=Quaternion.Slerp(m.ReferenceRotation,rotation,weight);
        m.PoleL=Vector3.Lerp(m.PoleL,frame*pose.LeftPole,weight);
        m.PoleR=Vector3.Lerp(m.PoleR,frame*pose.RightPole,weight);
        m.RightArmFrame=Quaternion.Slerp(m.RightArmFrame,frame,weight);
        var prop=rig.Pistol;
        var point=Vector3.Lerp(prop.position,origin+frame*pose.Prop,weight);
        var turn=Quaternion.Slerp(prop.rotation,frame*pose.PropRot,weight);
        if (rig.Transfer.Review) rig.Transfer.Rejoin(origin,axes,ref point,ref turn);
        prop.SetPositionAndRotation(point,turn);
    }

    private sealed partial class TransferPresentation
    {
        internal bool Review => Active && clock.Path is Route.Swap or Route.Drop;
        internal float LowerWeight => Active ? clock.Weight*Ease(0,.14f,clock.Phase)*(1-Ease(.86f,1,clock.Phase)) : 0;
        internal float ReviewFrame => MotionC.TransferFrame(clock.Phase);
        internal float ReferenceFrame => clock.ReferenceFrame;
        internal MotionC.Pose ReviewPose => FirstPerson
            ? WindowReload.Sample(ReferenceFrame,clock.Empty,clock.Path==Route.Drop)
            : MotionC.Sample(ReviewFrame);
        internal bool Window => Review && FirstPerson;
        internal float Support => Window ? WindowReload.Support(ReferenceFrame,clock.Empty)*clock.Weight : 0;
        internal void Articulate(GuardBones bones,bool right,Quaternion frame,float weight,bool fingers)
        {
            WindowReload.Articulate(bones,right,frame,ReferenceFrame,clock.Empty,clock.Path==Route.Drop,
                weight*ReviewWeight,fingers);
        }
        internal void Brace(GuardBones bones,Transform prop,bool fingers,ref Vector3 wrist,ref Quaternion rotation)
        {
            WindowReload.Brace(bones,prop.position,prop.rotation,ReferenceFrame,clock.Empty,Support,fingers,ref wrist,ref rotation);
        }
        // The pistol clears the panel before the guard/ADS blend. Keep the slide on the
        // same take until the native bolt catch has been released, even on slow reloads.
        private const float GuardStart = 80;
        internal bool Recovering => Window && !clock.Returning && ReferenceFrame<GuardStart;
        internal bool DrivesSlide => Window && clock.Empty && !clock.Returning;
        internal float SlideHold => DrivesSlide
            ? WindowReload.Slide(ReferenceFrame) : 0;
        internal float ReviewWeight => FirstPerson
            ? clock.Weight*Ease(0,2.5f,ReferenceFrame)*(1-Ease(GuardStart,Frames-1,ReferenceFrame))
            : clock.Weight*Ease(193,230,ReviewFrame)*(1-Ease(366,405,ReviewFrame));
        private float Resume => reconnect.Valid ? (1-Ease(0,.184f,blendElapsed))*clock.Weight : 0;

        internal void Rejoin(Vector3 origin, Quaternion axes, ref Vector3 point, ref Quaternion turn)
        {
            if (Resume<=0) return;
            turn=Quaternion.Slerp(turn,axes*reconnect.Prop,Resume);
            var center=Vector3.Lerp(point+turn*RightCenter,origin+axes*reconnect.Center,Resume);
            point=center-turn*RightCenter;
        }

        internal bool ReviewHand(Transform prop,Vector3 origin,Quaternion axes)
        {
            if (!Review) return false;
            BindTrim(prop);
            float t=ReviewFrame;
            var pose=ReviewPose;
            // Rebase the wrist and Trim on the corrected prop so wall pull moves them together.
            var basis=prop.rotation*Quaternion.Inverse(pose.PropRot);
            handRotation=basis*pose.HandRot*RightFrame;
            hand=prop.position+basis*(pose.Hand-pose.Prop)-handRotation*FistCenter;
            elbow=basis*pose.RightPole;
            bool drop=clock.Path==Route.Drop;
            float f=ReferenceFrame;
            bool released=drop && (FirstPerson ? f>=16 && f<WindowReload.Stow(clock.Empty)
                                               : clock.Phase>=.30f && clock.Phase<.526f);
            if (FirstPerson)
            {
                // The take already includes finger release and regrip. Only blend at the
                // two ends where the palm is still registered on the pistol.
                detach=Ease(1,3,f)*(1-Ease(76,GuardStart,f))*clock.Weight;
                open=grasp=0;
            }
            else
            {
                detach=Ease(246,262,t)*(1-Ease(338,352,t))*clock.Weight;
                open=(Ease(244,254,t)*(1-Ease(255,264,t))+Ease(330,338,t)*(1-Ease(339,352,t)))*clock.Weight;
                grasp=released ? 0 : detach;
            }
            if (Resume>0)
            {
                hand=Vector3.Lerp(hand,origin+axes*reconnect.Palm,Resume);
                handRotation=Quaternion.Slerp(handRotation,axes*reconnect.Wrist,Resume);
                elbow=Vector3.Lerp(elbow,axes*reconnect.Pole,Resume);
                detach=Mathf.Lerp(detach,reconnect.Detach,Resume);
                grasp=Mathf.Lerp(grasp,reconnect.Grasp,Resume);
                open=Mathf.Lerp(open,reconnect.Open,Resume);
            }
            var inv=Quaternion.Inverse(axes);
            previous=new LocalPose { Valid=true, Center=inv*(prop.TransformPoint(RightCenter)-origin), Prop=inv*prop.rotation,
                Palm=inv*(hand-origin), Wrist=inv*handRotation, Pole=inv*elbow, Detach=detach, Open=open, Grasp=grasp };
            if (clock.Returning) { RestoreTrim(hasTrim); return true; }
            bool visible=FirstPerson ? f<WindowReload.Stow(clock.Empty) || f>=WindowReload.Fetch(clock.Empty) : t<289.5f || t>=291;
            RestoreTrim(visible);
            if (!visible || !trim || (FirstPerson ? f<16 || f>=WindowReload.Seat(clock.Empty) : t<262 || t>=333)) return true;
            var point=prop.position+basis*(pose.Trim-pose.Prop);
            var turn=basis*pose.TrimRot;
            if (released)
            {
                float fall=FirstPerson ? Ease(16,WindowReload.Stow(clock.Empty),f) : Ease(262,289,t);
                point=FirstPerson ? point+Vector3.down*(fall*.45f) : prop.position+Vector3.down*(fall*.60f);
                turn=prop.rotation*Quaternion.Euler(27*fall,13*fall,74*fall);
            }
            trim!.SetPositionAndRotation(point+turn*restPosition,turn*restRotation);
            moved=true;
            return true;
        }
    }
}
