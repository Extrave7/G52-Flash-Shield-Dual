using System;
using System.Collections.Generic;
using EFT;
using RootMotion.FinalIK;
using UnityEngine;

namespace FlashShield.Plugin;

internal sealed partial class ShieldVisuals
{
    private static void Arc(ref Vector3 pos, ref Quaternion rot, Quaternion basis, float t)
    {
        // t=0 is the held pose. Rotate around the grip, sweeping out to the side before dropping.
        float bow = 4 * t * (1 - t);
        var hand = pos + rot * Grip + basis * new Vector3(-.63f * t - .09f * bow, -.51f * t * t, -.22f * t + .055f * bow);
        rot *= Quaternion.Euler(20 * t, 67 * t + 15 * bow, 32 * t - 12 * bow);
        pos = hand - rot * Grip;
    }

    private void DrawAt(Rig rig, Vector3 origin, Quaternion basis, bool dedicated)
    {
        var m=rig.Motion;
        var center=m.ExitPoint; var q=m.ExitRotation;
        DrawPath.Panel(m.Curve.Draw,Grip+Vector3.ClampMagnitude(leftGrip.Offset,.08f),ref center,ref q);
        rig.Shield.SetPositionAndRotation(origin+basis*center,basis*q);
        if(!dedicated) return;
        center=m.ExitProp; q=m.ExitPropRotation;
        DrawPath.Prop(m.Curve.Draw,RightCenter,ref center,ref q);
        rig.Pistol.SetPositionAndRotation(origin+basis*center,basis*q);
    }

    private bool Stow(Player p, Rig rig)
    {
        var m = rig.Motion;
        bool fp = rig.View == View.First;
        var eye = fp ? p.CameraPosition : p.PlayerBones.Ribcage?.Original ?? p.PlayerBones.Spine3?.Original;
        if (!eye || p.MovementContext == null) return false;
        var basis = MotionC.ShieldFrame(p.HandsRotation,m.Curve.Aim);
        rig.Transfer.Reset();
        rig.Shot.Unbind();
        // Reverse the same draw channel even if the player switches again mid-arc.
        m.Curve.Stow(Time.deltaTime, stowTime.Value);
        if (m.Curve.Draw <= 0) return false;
        m.Exiting = true;
        var hands=p.HandsController;
        bool dedicated = Plugin.IsDedicated(rig.Item);
        bool same = hands && dedicated && ReferenceEquals(hands.Item,rig.Item);
        if (same && hands.HandsHierarchy && hands.HandsHierarchy.Transforms != null)
        {
            var root=hands.HandsHierarchy.GetTransformOutOfRangeSafe(ECharacterWeaponBones.Weapon_root);
            if(root && hands.ControllerGameObject && root!=hands.ControllerGameObject.transform && root.IsChildOf(hands.ControllerGameObject.transform)) Mask(root);
        }
        m.Reloading=false;
        m.GripWeight=DrawPath.Ramp(m.Curve.Draw,0,.14f);
        if(m.Animated && ReadTargets(m,p.MovementContext.SmoothedTilt))
        {
            m.ArmFrame=basis; m.PoleL=basis*m.Sample.PoleL; m.PoleR=basis*m.Sample.PoleR;
        }
        DrawAt(rig,fp ? eye!.position : MotionC.ThirdOrigin(eye!.position,basis),basis,dedicated);
        rig.Mount.Shadow(p,rig.Shield,false,rig.Layer);
        rig.Pistol.gameObject.SetActive(dedicated && m.Curve.Draw>.70f && (same || !hands));
        rig.Frame = frame;
        return true;
    }

    private static bool BusyHands(Player p) => p.LeftHandController?.InAction == true || p.HandsController.IsInInteraction();
    // EFT palm frame: fingers extend along -X, curl toward -Y and the thumb
    // is on +Z for the left hand. Keep the handle inside the fist when rotated.
    private static readonly Quaternion HandleFrame = Quaternion.LookRotation(new Vector3(-.23f, 1, 0), Vector3.left);
    private static readonly Vector3 FistCenter = new(-.092f, -.035f, 0);
    private Quaternion WristRotation(Rig rig) => rig.Shield.rotation * leftGrip.Angles * HandleFrame;
    private Vector3 WristPoint(Rig rig) => rig.Shield.TransformPoint(Grip + Vector3.ClampMagnitude(leftGrip.Offset, .08f)) - WristRotation(rig) * FistCenter;

    private void EndCamera(Camera camera)
    {
        if (ReferenceEquals(camera, renderPose.Camera)) renderPose.Restore();
    }

    // Borrow bones for a single camera only; never feed the adjusted prop into the next animation tick.
    private sealed class RenderPose
    {
        internal Camera? Camera;
        internal readonly Action<Transform> Capture;
        internal RenderPose() { Capture = Save; }
        internal bool Busy => saved.Count > 0;
        private readonly List<(Transform node, Transform parent, Vector3 pos, Quaternion rot)> saved = new(52);
        internal void Save(Transform node) => saved.Add((node, node.parent, node.localPosition, node.localRotation));
        internal void Restore()
        {
            for (int i = saved.Count - 1; i >= 0; --i)
            {
                var s = saved[i];
                if (!s.node || s.node.parent != s.parent) continue;
                s.node.localPosition = s.pos;
                s.node.localRotation = s.rot;
            }
            saved.Clear();
            Camera = null;
        }

        // Analytic two-link correction using the native elbow plane. Never scale or translate arm bones.
        internal void Reach(IKSolverLimb? arm, Vector3 goal, Quaternion rotation)
        {
            if (arm == null) return;
            var upper = arm.bone1?.transform;
            var lower = arm.bone2?.transform;
            var wrist = arm.bone3?.transform;
            if (upper == null || lower == null || wrist == null || !lower.IsChildOf(upper) || !wrist.IsChildOf(lower)) return;
            Solve(upper, lower, wrist, goal, rotation, Vector3.zero);
        }

        internal void Solve(Transform upper, Transform lower, Transform wrist, Vector3 goal, Quaternion rotation, Vector3 pole)
        {
            var elbow = lower.position - upper.position;
            if (!TryBend(upper, lower, wrist, goal, pole, out var bend, out var forearm)) return;
            Save(upper); Save(lower); Save(wrist);
            upper.rotation = Quaternion.FromToRotation(elbow, bend) * upper.rotation;
            lower.rotation = Quaternion.FromToRotation(wrist.position - lower.position, forearm) * lower.rotation;
            wrist.rotation = rotation;
        }

        // Preview the same elbow and forearm directions without touching the live bones.
        internal static bool TryBend(Transform upper, Transform lower, Transform wrist, Vector3 goal,
            Vector3 pole, out Vector3 bend, out Vector3 forearm)
        {
            bend = forearm = Vector3.zero;
            var start = upper.position;
            var elbow = lower.position - start;
            var dir = goal - start;
            float a = elbow.magnitude, b = (wrist.position - lower.position).magnitude;
            if (a < .05f || b < .05f || dir.sqrMagnitude < .001f || dir.sqrMagnitude > 1.44f) return false;
            float d = Mathf.Clamp(dir.magnitude, Mathf.Abs(a - b) + .001f, a + b - .001f);
            dir.Normalize();
            var normal = Vector3.ProjectOnPlane(elbow, (wrist.position - start).normalized);
            normal = Vector3.ProjectOnPlane(pole.sqrMagnitude > .001f ? pole : normal, dir);
            if (normal.sqrMagnitude < .000001f) normal = Vector3.ProjectOnPlane(Vector3.down, dir);
            float along = (a * a + d * d - b * b) / (2 * d);
            bend = dir * along + normal.normalized * Mathf.Sqrt(Mathf.Max(0, a * a - along * along));
            forearm = dir * d - bend;
            return true;
        }
    }

    private void ApplyRenderPose(Rig rig, Player p)
    {
        var m = rig.Motion;
        if (m.Exiting || (m.Animated && ((!rig.Transfer.Active && (m.Reloading || BusyHands(p))) || AnimateArms(rig, p, renderPose, false)))) return;
        var right = m.Right?.bone3?.transform;
        var left = m.Left?.bone3?.transform;
        var weapon = m.Weapon;
        if (weapon && right != null && (!BusyHands(p) || m.Reloading))
        {
            Vector3 Shift(Vector3 v) => m.RightDestination + m.RightRotation * (v - m.RightSource);
            var handGoal = Shift(right.position);
            var handAngle = m.RightRotation * right.rotation;
            float hold = m.GripWeight * (1 - Mathf.SmoothStep(0, 1, m.Curve.Sprint));
            if (hold > 0)
            {
                // The supplied P12 mesh has a different origin than the native prop.
                // Align its grip to the closed palm instead of the native sight node.
                var center = rig.Pistol.TransformPoint(new Vector3(0, .003f, -.006f));
                handGoal = Vector3.Lerp(handGoal, center - handAngle * FistCenter, hold);
            }
            renderPose.Reach(m.Right, handGoal, handAngle);
            // Compensate for unreachable goals once in world space. Position() always
            // rebuilds from the original frame, so the residual cannot accumulate.
            var residual = right.position - handGoal;
            rig.Pistol.position += residual;
            if (m.Curve.Reload > 0 && left != null)
                renderPose.Reach(m.Left, Shift(left.position) + residual, m.RightRotation * left.rotation);
        }
        if (!leftArm.Value || left == null || m.GripWeight <= 0 || m.Reloading || BusyHands(p)) return;
        var target = WristPoint(rig);
        renderPose.Reach(m.Left, Vector3.Lerp(left.position, target, m.GripWeight),
            Quaternion.Slerp(left.rotation, WristRotation(rig), m.GripWeight));
        int count = fingers.Value ? m.Fingers.Apply(renderPose, left, m.GripWeight) : 0;
        if (diagnostics.Value && !m.LogGrip && m.GripWeight >= .99f)
        {
            m.LogGrip = true;
            log.LogInfo($"G52 grip: joints={count}, wrist={left.name}, errorMm={Vector3.Distance(left.position, target) * 1000:F1}");
        }
    }

    private sealed class FingerPose
    {
        private Transform? palm;
        private readonly List<(Transform node, Quaternion pose)> joints = new(15);
        // Absolute local rotations, not offsets from an arbitrary frame of the idle animation.
        private static readonly Vector3[] Angles =
        {
            new(54, 74, 62), new(0, 0, 24), new(0, 0, 32),
            new(0, -2, 55), new(0, 0, 79), new(0, 0, 48),
            new(0, -2, 61), new(0, 0, 80), new(0, 0, 47),
            new(0, -2, 62), new(0, 0, 78), new(0, 0, 48),
            new(0, -4, 64), new(0, 0, 75), new(0, 0, 46)
        };
        internal int Apply(RenderPose render, Transform hand, float weight, bool right = false)
        {
            if (palm != hand)
            {
                joints.Clear();
                palm = hand;
                for (int digit = 1; digit <= 5; ++digit)
                {
                    var parent = hand;
                    for (int link = 1; link <= 3; ++link)
                    {
                        var node = parent.Find($"Base Human{(right ? "R" : "L")}Digit{digit}{link}");
                        if (!node) break;
                        var angle = Angles[(digit - 1) * 3 + link - 1];
                        if (right)
                        {
                            angle.x *= -1; angle.y *= -1;
                            if (digit == 2) angle.z = link == 1 ? 18 : 28;
                        }
                        joints.Add((node, Quaternion.Euler(angle)));
                        parent = node;
                    }
                }
            }
            foreach (var joint in joints)
            {
                if (!joint.node || !joint.node.IsChildOf(hand)) continue;
                render.Save(joint.node);
                joint.node.localRotation = Quaternion.Slerp(joint.node.localRotation, joint.pose, weight);
            }
            return joints.Count;
        }
    }
}
