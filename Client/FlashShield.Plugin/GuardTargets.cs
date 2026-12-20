using System;
using BepInEx.Configuration;
using EFT;
using EFT.CameraControl;
using UnityEngine;

namespace FlashShield.Plugin;

internal sealed partial class ShieldVisuals
{
    private readonly GuardAnimator animator;
    private readonly ConfigEntry<bool> independent, wall;

    private bool ReadTargets(MotionState state, float tiltInput)
    {
        if (!independent.Value) return false;
        if (state.PoseFrame == Time.frameCount) return true;
        try
        {
            if (!animator.Ensure()) return false;
            state.Sample = animator.Sample(state.Curve, tiltInput, state.Bones, wall.Value ? state.Wall.Pull : 0);
            state.PoseFrame = Time.frameCount;
            return true;
        }
        catch (Exception ex) { Warn("clips", "G52 motion fallback: " + ex.Message); return false; }
    }

    private static float ViewRoll(Player player, float fallback)
    {
        if (player.IsLooking) return fallback;
        var camera = CameraManager.Instance?.Camera;
        if (!camera) return fallback;
        var t = camera!.transform;
        var vertical = Vector3.ProjectOnPlane(Vector3.up, t.forward);
        if (vertical.sqrMagnitude < .001f) return fallback;
        return Mathf.Clamp(Vector3.SignedAngle(vertical, t.up, t.forward), -30, 30);
    }

    // Only the left hand follows the bounded panel. The right hand follows the full view pitch.
    // Only the sight-aligned endpoint and native hand interactions need EFT's animated transform.
    private void PoseTargets(Rig rig, Player player, Vector3 origin, Quaternion axes, Quaternion view, float lean,
        Vector3 rest, Vector3 lag, Vector3 aimPos, Quaternion aimRot, float draw, float reload,
        bool fp, ref Vector3 position, ref Quaternion rotation)
    {
        var m = rig.Motion;
        var s = m.Sample;
        float a = m.Curve.Aim;
        float weight = 1-reload;
        if (!rig.Transfer.Active && (m.Reloading || BusyHands(player))) weight = 0;
        float bank = GuardMotion.Delta(s.Bank.eulerAngles.z) * leanGain.Value;
        float camera = (fp ? ViewRoll(player,lean) : lean) * Mathf.Clamp01(Mathf.Abs(player.MovementContext.SmoothedTilt));
        var mount = fp ? first : third;
        var palm = fp ? firstPalm : thirdPalm;
        var neutral = axes * Quaternion.AngleAxis(camera + bank, Vector3.forward);
        lag *= (1-a)*(1-.7f*m.Curve.Sprint);
        var frame = neutral * Quaternion.Euler(-lag.y*3,lag.x*4,-lag.x*1.6f);
        var shared = origin + neutral * (lag*.023f);
        m.ArmFrame = frame;
        m.PoleL = frame * s.PoleL;
        var rightFrame = view * Quaternion.Inverse(axes) * frame;
        m.RightArmFrame = rightFrame;
        m.PoleR = rightFrame * s.PoleR;
        // Stable sweep reference: no gait, breathing or camera-turn overshoot.
        float run = Mathf.SmoothStep(0,1,m.Curve.Sprint);
        m.ReferenceCenter = Vector3.Lerp(origin + neutral*(rest + new Vector3(0,-.045f*run,-.038f+.007f*run)),aimPos,a);
        m.ReferenceRotation = Quaternion.Slerp(neutral*mount.Angles,aimRot,a);
        var rot = frame * mount.Angles * s.L;
        var left = shared + frame * (rest + mount.Angles * Grip + s.Left);
        // The shared progress already eases out. A second delayed smoothstep used to hold
        // the shield still on reversal while the camera was already moving.
        float bind = a * (.42f + .58f*a);
        rot = Quaternion.Slerp(rot,aimRot,bind);
        left = Vector3.Lerp(left,aimPos + aimRot * Grip,bind);
        rotation = Quaternion.Slerp(rotation, rot, weight);
        position = Vector3.Lerp(position, left - rot * Grip, weight);

        var prop = rig.Pistol;
        // The shield and its virtual eye share one bounded frame. Only the right
        // arm rotates its eye offset through the player's full pitch range.
        if (!fp) shared += view * MotionC.ThirdEye - axes * MotionC.ThirdEye;
        var aligned = prop.position;
        var local = s.Right;
        float extend = 1-DrawPath.Ramp(m.Curve.Sprint,0,.32f);
        if (edgeAssist.Value)
        {
            float edge = rest.x + .345f + .026f;
            local.x += Mathf.Clamp(edge-local.x,0,.12f) * extend * (1-Mathf.SmoothStep(0,1,a*3));
        }
        var hipOffset = fp ? Vector3.ClampMagnitude(rightHip.Offset,.16f) : Vector3.zero;
        var hipAngles = fp ? rightHip.Angles : Quaternion.identity;
        local += hipOffset * ((1-a)*extend);
        var qr = rightFrame * s.R * Quaternion.Slerp(Quaternion.identity, hipAngles,(1-a)*extend) * Quaternion.Slerp(Quaternion.identity,palm.Angles,extend);
        var point = shared + rightFrame * local + qr * (Vector3.ClampMagnitude(palm.Offset,.12f)*extend-RightCenter);
        float authored = weight * (1-bind);
        var target = Vector3.Lerp(aligned, point, authored);
        var propRotation = Quaternion.Slerp(prop.rotation, qr, authored);
        if (a > 0 && a < 1 && weight > 0 && (!rig.Transfer.Active || rig.Transfer.Window && !rig.Transfer.Recovering))
        {
            var path = GuardMotion.BehindShield(a);
            float blend = weight * draw * (1-run);
            var hip = s.HipRight;
            if (edgeAssist.Value) hip.x += Mathf.Clamp(rest.x + .371f - hip.x, 0, .12f);
            hip += hipOffset;
            hip += s.HipRotation * hipAngles * palm.Angles * (Vector3.ClampMagnitude(palm.Offset, .12f) - RightCenter);
            var route = Vector3.Lerp(hip, Quaternion.Inverse(rightFrame) * (aligned - shared), path.cross);
            route.x += path.side;
            route.y -= path.drop;
            route.z = Mathf.Lerp(route.z, .164f + .052f * path.cross, path.tuck);
            target = Vector3.Lerp(target, shared + rightFrame * route, blend);
            m.Binding.Refresh(player, m);
            var wrist = m.Binding.Right;
            if (Chain(wrist, out var upper, out var lower))
                FollowRightArm(upper, lower, wrist!, rightFrame, m.PoleR, path.tuck * path.tuck * blend,
                    ref target, ref propRotation);
            var advance = frame * Vector3.forward * (path.push * blend);
            position += advance;
            m.ReferenceCenter += advance;
        }
        prop.SetPositionAndRotation(target, propRotation);
    }
}
