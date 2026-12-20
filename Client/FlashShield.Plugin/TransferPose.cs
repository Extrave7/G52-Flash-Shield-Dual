using UnityEngine;
using Route = FlashShield.Plugin.TransferClock.Route;
using static FlashShield.Plugin.TransferClock;

namespace FlashShield.Plugin;

internal sealed partial class ShieldVisuals
{
    private sealed partial class TransferPresentation
    {
        private Vector3 hand, elbow;
        private Quaternion handRotation;
        private float detach, open, grasp;
        private struct LocalPose
        {
            internal bool Valid;
            internal Vector3 Center, Palm, Pole;
            internal Quaternion Prop, Wrist;
            internal float Detach, Open, Grasp;
        }
        private LocalPose previous, reconnect;
        private float blendElapsed;
        private static readonly Vector3 TrimBase = new(0,-.045f,-.015f);
        private static readonly Vector3 TrimGrip = new(0,-.023f,-.010f);

        internal void Pose(Transform shield, Transform prop, Vector3 origin, Quaternion axes)
        {
            if (!owner) return;
            BindTrim(prop);
            if (!Active) { RestoreTrim(hasTrim); return; }
            float t=clock.Phase;
            bool drop=clock.Path==Route.Drop, insert=clock.Path==Route.Insert, remove=clock.Path==Route.Remove;
            float easeIn=Ease(0,.204f,t), easeOut=Ease(.83f,1,t);
            float rest=easeIn*(1-easeOut)*clock.Weight;
            float take=Ease(.19f,.277f,t), give=Ease(.744f,.844f,t);
            detach=take*(1-give)*clock.Weight;
            float press=Ease(.678f,.709f,t)*(1-Ease(.709f,.753f,t));
            float beat=clock.Empty && !remove ? Ease(.766f,.794f,t)*(1-Ease(.794f,.84f,t)) : 0;

            // Use the *current* handle, after lean, wall correction and impulse. The dock
            // never drives the shield or its left wrist. Clear the outer edge before crossing.
            var basis=shield.rotation;
            var normal=axes*Vector3.forward;
            var dock=shield.TransformPoint(Grip+new Vector3(.139f,.037f,-.031f));
            dock += basis*new Vector3(.003f*beat,.005f*press-.003f*beat,0);
            dock += normal*Mathf.Max(0,.147f-Vector3.Dot(dock-origin,normal));
            var parked=basis*Quaternion.Euler(-2+beat*3,-89,4+press*2-beat*4);
            var start=prop.TransformPoint(RightCenter);
            var swing=Ease(.039f,.201f,t)*(1-Ease(.823f,.95f,t))*clock.Weight;
            var center=Vector3.Lerp(start,dock,swing);
            float arc=4*rest*(1-rest);
            center+=basis*new Vector3(.047f*arc,-.027f*arc,0);
            center+=normal*(Vector3.Dot(Vector3.Lerp(start,dock,Mathf.Sqrt(rest))-center,normal));
            var q=Quaternion.Slerp(prop.rotation,parked,rest);
            float resume=reconnect.Valid ? (1-Ease(0,.184f,blendElapsed))*clock.Weight : 0;
            if (resume>0)
            {
                center=Vector3.Lerp(center,origin+axes*reconnect.Center,resume);
                q=Quaternion.Slerp(q,axes*reconnect.Prop,resume);
            }
            prop.SetPositionAndRotation(center-q*RightCenter,q);

            // Independent, asymmetric right-hand path. A retained old trim travels down with
            // the hand. A quick exchange leaves it falling while the palm goes straight down.
            float descend=insert || drop ? Ease(.235f,.445f,t) : Ease(.314f,.491f,t);
            float lift=remove ? Ease(.568f,.787f,t) : Ease(.53f,.7f,t);
            float low=descend*(1-lift);
            float outArc=4*descend*(1-descend), inArc=4*lift*(1-lift);
            var pocket=origin+axes*new Vector3(.213f,-.466f,.151f);
            var contact=prop.TransformPoint(TrimGrip);
            var carry=Vector3.Lerp(contact,pocket,low)+basis*new Vector3(.017f*outArc+.008f*inArc,-.042f*outArc-.021f*inArc,.003f*inArc);
            var tilt=Quaternion.Slerp(q,axes*Quaternion.Euler(12,-55,19),low);
            handRotation=tilt*RightFrame;
            hand=carry-handRotation*FistCenter;
            elbow=basis*new Vector3(.87f,-.74f,-.48f+low*.13f);
            float spread=Ease(.172f,.224f,t)*(1-Ease(.231f,.292f,t));
            float recover=Ease(.71f,.771f,t)*(1-Ease(.779f,.857f,t));
            float emptyHand=insert || drop ? 1-Ease(.455f,.53f,t) : remove ? Ease(.455f,.53f,t) : 0;
            open=Mathf.Max(Mathf.Max(spread,recover),.56f*emptyHand*low)*clock.Weight;
            grasp=detach*(1-emptyHand);

            if (resume>0)
            {
                hand=Vector3.Lerp(hand,origin+axes*reconnect.Palm,resume);
                handRotation=Quaternion.Slerp(handRotation,axes*reconnect.Wrist,resume);
                elbow=Vector3.Lerp(elbow,axes*reconnect.Pole,resume);
                detach+=(reconnect.Detach-detach)*resume;
                grasp+=(reconnect.Grasp-grasp)*resume;
                open+=(reconnect.Open-open)*resume;
            }
            var inv=Quaternion.Inverse(axes);
            previous=new LocalPose {Valid=true, Center=inv*(center-origin), Prop=inv*q,
                Palm=inv*(hand-origin), Wrist=inv*handRotation, Pole=inv*elbow,
                Detach=detach, Open=open, Grasp=grasp};
            if (clock.Returning) { RestoreTrim(hasTrim); return; }
            bool fresh=!remove && t>=.514f;
            bool old=!insert && t<(drop ? .438f : .486f);
            RestoreTrim(old || fresh);
            if ((!old && !fresh) || !trim) return;
            if (drop && old)
            {
                float d=Ease(.30f,.453f,t);
                var basePoint=prop.TransformPoint(TrimBase)+basis*new Vector3(.03f*d,-.49f*d,.013f*d);
                var turn=q*Quaternion.Euler(27*d,13*d,74*d);
                trim!.SetPositionAndRotation(basePoint-turn*TrimBase,turn);
            }
            else trim!.SetPositionAndRotation(carry-tilt*TrimGrip,tilt);
            moved=true;
        }

        internal void Target(ref Vector3 right, ref Quaternion q, ref Vector3 pole)
        {
            if (!Active || detach<=0) return;
            right=Vector3.Lerp(right,hand,detach);
            q=Quaternion.Slerp(q,handRotation,detach);
            pole=Vector3.Lerp(pole,elbow,detach);
        }

        private Transform? palm;
        private readonly Transform?[] digits=new Transform?[15];
        // Call only after GuardBones.Apply has captured these same right-hand channels.
        internal void Fingers(Transform wrist, float k)
        {
            if (!Active || (open<=0 && grasp<=0)) return;
            if (palm!=wrist)
            {
                palm=wrist;
                for (int i=0;i<digits.Length;++i)
                {
                    var parent=i%3==0 ? wrist : digits[i-1];
                    digits[i]=parent ? parent!.Find(GuardBones.Name(GuardBones.Side+6+i)) : null;
                }
            }
            for (int i=0;i<digits.Length;++i)
            {
                var bone=digits[i];
                if (!bone || !bone!.IsChildOf(wrist)) continue;
                float spread=i<3 ? 10 : i<6 ? 14 : i%3==0 ? 21 : 29;
                float curl=i<3 ? 4 : i<6 ? 22 : 3;
                bone.localRotation*=Quaternion.AngleAxis(k*(grasp*curl-open*spread),Vector3.forward);
            }
        }
    }
}
