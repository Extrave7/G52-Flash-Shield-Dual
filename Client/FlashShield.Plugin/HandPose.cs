using System;
using EFT;
using EFT.Animations;
using HarmonyLib;
using RootMotion.FinalIK;
using UnityEngine;

namespace FlashShield.Plugin;

internal sealed partial class ShieldVisuals
{
    private static ShieldVisuals? active;
    private readonly RenderPose renderPose = new();

    internal void Attach(Harmony harmony)
    {
        active = this;
        SetMotionLoop(true);
        Camera.onPreCull += BeforeCull;
        Camera.onPostRender += EndCamera;
        var method = AccessTools.DeclaredMethod(typeof(Player), "IkApply", new[] { typeof(float) });
        harmony.Patch(method, postfix: new HarmonyMethod(typeof(ShieldVisuals), nameof(CaptureLimbs)));
        log.LogInfo("G52 arm IK attached: Player.IkApply (read only)");
        try
        {
            var camera = AccessTools.DeclaredMethod(typeof(ProceduralWeaponAnimation), "LerpCamera", new[] { typeof(float) });
            harmony.Patch(camera, prefix: new HarmonyMethod(typeof(ShieldVisuals), nameof(CameraStart)),
                finalizer: new HarmonyMethod(typeof(ShieldVisuals), nameof(CameraEnd)));
            log.LogInfo("G52 camera timing attached");
        }
        catch (Exception ex) { Warn("timing", ex.Message); }
    }

    private void Detach()
    {
        SetMotionLoop(false);
        skinPose.Restore();
        animator.Dispose();
        Camera.onPreCull -= BeforeCull;
        Camera.onPostRender -= EndCamera;
        renderPose.Restore();
        if (ReferenceEquals(active, this)) active = null;
    }

    private sealed class MotionState
    {
        internal int Tick = -1, Search = -1;
        internal readonly GuardMotion Curve = new();
        internal readonly MotionC.Run Run = new();
        internal Quaternion RightRotation, ExitRotation;
        internal Vector3 RightSource, RightDestination, ExitPoint, ExitProp;
        internal Quaternion ExitPropRotation;
        internal bool Reloading, LogGrip, LogCamera;
        internal bool Exiting;
        internal float Ergo, GripWeight;
        internal IKSolverLimb? Left, Right;
        internal readonly FingerPose Fingers = new();
        internal Transform? Weapon, Rear, Front;
        internal bool LastAim, LoggedIk, LoggedPair;
        internal Vector3 EyeOffset;
        internal bool HasEye, Animated, LoggedWall;
        internal int SkinFrame = -1, PoseFrame = -1;
        internal readonly WallClearance Wall = new();
        internal readonly HandBinding Binding = new();
        internal readonly GuardBones Bones = new();
        internal Quaternion ArmFrame, RightArmFrame, ReferenceRotation, FinalL, FinalR;
        internal Vector3 ReferenceCenter, FinalLeft, FinalRight;
        internal int Verified, Missed, Applied;
        internal bool LoggedEarly;
        internal GuardAnimator.Pose Sample;
        internal Vector3 PoleL, PoleR;

        internal void Step(Player p, bool aim, ShieldVisuals settings)
        {
            if (Tick == Time.frameCount) return;
            Tick = Time.frameCount;
            float pitch = p.MovementContext.Pitch;
            var fc = p.HandsController as Player.FirearmController;
            Reloading = fc != null && fc.IsInReloadOperation();
            Ergo = fc?.TotalErgonomics ?? 50;
            Curve.Update(Time.deltaTime, aim && !Reloading, p.IsSprintEnabled, Reloading, settings.duration.Value, Vector3.ProjectOnPlane(p.Velocity, Vector3.up).magnitude,
                p.MovementContext.Yaw, pitch, settings.drawTime.Value, settings.exitDuration.Value, settings.easeStrength.Value);
            Run.Step(Curve.Running,Time.deltaTime);
        }

        // Only resolve descendants of this controller's animated prop. Some attachments arrive later.
        internal void Resolve(Transform? weapon)
        {
            if (weapon != Weapon)
            {
                Weapon = weapon;
                Front = Rear = null;
                Search = -1;
                LoggedPair = false;
            }
            if (!weapon || (Rear && Front) || Time.frameCount < Search) return;
            Search = Time.frameCount + 60;
            Rear = Descendant(weapon!, "mod_align_rear");
            Front = Descendant(weapon!, "mod_align_front");
        }

        private static Transform? Descendant(Transform parent, string name)
        {
            var direct = parent.Find(name);
            if (direct) return direct;
            for (int i = 0; i < parent.childCount; i++)
            {
                var t = Descendant(parent.GetChild(i), name);
                if (t) return t;
            }
            return null;
        }
    }

    // Re-evaluate after EFT's VisualPass, including when BepInEx.LateUpdate ran first.
    // The camera is only a timing signal, never the source of the rig's orientation.
    private void BeforeCull(Camera camera)
    {
        if (disposed || rigs.Count == 0 || renderPose.Busy || !enabled.Value ||
            camera.cameraType != CameraType.Game) return;
        renderPose.Camera = camera;
        try
        {
            foreach (var pair in rigs)
            {
                var p = pair.Key;
                var rig = pair.Value;
                if (!p || !rig.Root || rig.View == View.Back || !IsCurrent(p, rig)) continue;
                if ((camera.cullingMask & (1 << rig.Layer)) == 0) continue;
                bool posed = rig.Motion.SkinFrame == Time.frameCount;
                if (posed || Position(rig, p, p.PlayerBones, rig.View, p.HandsController.IsAiming))
                {
                    if (!posed) ApplyRenderPose(rig, p);
                    else if (diagnostics.Value && rig.Motion.Binding.Left && rig.Motion.Binding.Right && camera.pixelWidth>0)
                    {
                        var m = rig.Motion;
                        var l=m.Binding.Left!; var r=m.Binding.Right!;
                        float mm=1000*Mathf.Max(Vector3.Distance(l.position,m.FinalLeft),Vector3.Distance(r.position,m.FinalRight));
                        float deg=Mathf.Max(Quaternion.Angle(l.rotation,m.FinalL), Quaternion.Angle(r.rotation,m.FinalR));
                        if (++m.Verified==1 || m.Verified==120)
                            log.LogInfo($"G52 cull: camera={camera.name}, applied={m.Applied}, fallback={m.Missed}, driftMm={mm:F2}, driftDeg={deg:F2}");
                        if (mm>3 || deg>2) Warn("pose-drift",$"G52 pose changed before {camera.name}: {mm:F2} mm / {deg:F2} deg");
                    }
                    if (diagnostics.Value && rig.View == View.First && !rig.Motion.LogCamera && rig.Motion.Curve.Draw >= 1 && camera.pixelWidth > 0)
                    {
                        rig.Motion.LogCamera = true;
                        var eyeSpace = camera.transform.InverseTransformPoint(rig.Shield.position);
                        log.LogInfo($"G52 camera={camera.name}, near={camera.nearClipPlane:F3}, depth={eyeSpace.z:F3}, layer={rig.Layer}, mesh={rig.Healthy}, forward={rig.ForwardCount}, scene={rig.Root.scene.name}");
                    }
                }
            }
        }
        catch (Exception ex) { renderPose.Restore(); Warn("render", ex.Message); }
    }

    private static bool IsCurrent(Player p, Rig rig)
    {
        var hands = p.HandsController;
        return hands && !hands.Destroyed && (
            Plugin.IsDedicated(rig.Item) && ReferenceEquals(hands.Item, rig.Item));
    }

    // Measured on the supplied mesh, in G52Rig local space (+Z forward, +Y up).
    private static readonly Vector3 RearPivot = new(0, .09793f, -.017f);
    private static readonly Quaternion MeshCorrection = Quaternion.FromToRotation(
        new Vector3(0, .09778f, .15664f) - RearPivot, Vector3.forward);
    private static readonly Vector3 Grip = new(-.028f, .135f, -.060f);
    private static readonly Vector3 WindowEdge = new(-.223f, .297f, 0);

    private bool HandPose(Rig rig, Player player, PlayerBones bones, Transform chest, bool fp, bool aiming)
    {
        var m = rig.Motion;
        var hands = player.HandsController;
        var links = hands.HandsHierarchy;
        bool empty = hands is IEmptyHandsController;
        var weapon = !empty && links && links.Transforms != null ? links.GetTransformOutOfRangeSafe(ECharacterWeaponBones.weapon) : null;
        if (!empty && !weapon) weapon = player.ProceduralWeaponAnimation?.HandsContainer?.Weapon;
        if (!weapon) return false;
        m.Resolve(weapon);
        var context = player.MovementContext;
        if (context == null) return false;
        m.Step(player, aiming && !rig.Transfer.Recovering, this);
        var curve = m.Curve;
        float a = curve.Aim;
        float draw = Mathf.SmoothStep(0, 1, curve.Draw);
        float run = Mathf.SmoothStep(0, 1, curve.Sprint);
        float reload = Mathf.SmoothStep(0, 1, curve.Reload);
        bool local = player.IsYourPlayer || player is HideoutPlayer;
        m.Animated = ReadTargets(m, context.SmoothedTilt);
        bool previousTransfer = rig.Transfer.Active;
        rig.Transfer.Step(m.Animated && !m.Exiting && curve.Draw > .9f ? hands as Player.FirearmController : null, fp);
        if (rig.Transfer.Active || previousTransfer) reload = curve.Reload = 0;
        var raw = m.Animated ? Quaternion.Euler(context.Pitch,context.Yaw,0) : player.HandsRotation;
        var axes = MotionC.ShieldFrame(raw,a);
        var inv = Quaternion.Inverse(raw);
        var origin = chest.position;
        if (fp)
        {
            // Track the actor's eye height and lean. Freeze the local offset during independent head turns.
            var eye = player.CameraPosition;
            if (!m.HasEye || !player.IsLooking)
            {
                m.EyeOffset = eye && (eye.position - origin).sqrMagnitude < .64f ? inv * (eye.position - origin) : new Vector3(0, .21f, .03f);
                m.HasEye = true;
            }
            origin += raw * m.EyeOffset;
        }
        else origin=MotionC.ThirdOrigin(chest.position,axes);

        var mount = fp ? first : third;
        var axis = axes;
        var pivot = origin + axes * (fp ? new Vector3(0, 0, .43f) : new Vector3(0, .18f, .43f));
        bool pair = false;
        if (weapon)
        {
            // Native animation coordinates: -Y forward, Z up. The static supplied mesh uses Z forward, Y up.
            axis = Quaternion.LookRotation(-weapon!.up, weapon.forward);
            pivot = weapon.TransformPoint(new Vector3(0, -.4395f, .0349f));
            if (m.Rear && m.Front)
            {
                var d = m.Front!.position - m.Rear!.position;
                if (d.sqrMagnitude > .0004f && d.sqrMagnitude < .36f && Vector3.Dot(d.normalized, -weapon.up) > .7f)
                {
                    axis = Quaternion.LookRotation(d, weapon.forward);
                    // Project to the original prop frame to avoid translating the whole mesh with a moving slide.
                    pivot = m.Rear.position + Vector3.Project(pivot - m.Rear.position, d);
                    pair = true;
                }
            }
            if ((pivot - chest.position).sqrMagnitude > 2.25f)
            {
                // Preview rigs can be parked outside the hideout while the controller is loading.
                return false;
            }
            // Keep the original animation as input. The first-person offset is applied to
            // both the rendered prop and the right arm, never to the controller's aim data.
            // The independent layer owns the offset. Its native hand-off must be unshifted,
            // including the first reload frame before the transition channel has risen.
            float hip = m.Animated ? 0 : (1 - a) * (1 - run) * (1 - reload) * draw;
            m.RightSource = pivot;
            var offset = fp ? rightHip.Offset : Vector3.zero;
            if (edgeAssist.Value && hip > 0)
            {
                // The mesh spans +/- .345 m. Use its rest edge, not the inertial lag, to avoid dragging the hand on turns.
                var localTip = inv * (pivot + axis * Vector3.forward * .16f - origin);
                float shift = GuardMotion.EdgeShift(mount.Offset.x, localTip.x);
                offset.x += shift;
                offset.z -= .24f * shift;
            }
            m.RightDestination = pivot + raw * (Vector3.ClampMagnitude(offset, .32f) * hip);
            m.RightRotation = raw * Quaternion.Slerp(Quaternion.identity, fp ? rightHip.Angles : Quaternion.identity, hip) * inv;
            {
                // Move the entire visual assembly, not just the mesh, when tuning P12.
                var adjust = fp ? firstPalm : thirdPalm;
                m.RightDestination += m.RightRotation * (axis * Vector3.ClampMagnitude(adjust.Offset, .12f));
                m.RightRotation *= axis * adjust.Angles * Quaternion.Inverse(axis);
                var meshRotation = m.RightRotation * axis * MeshCorrection;
                rig.Pistol.SetPositionAndRotation(m.RightDestination - meshRotation * RearPivot, meshRotation);
            }
        }
        // Body-relative guard, driven by the animated hands. Never feed last frame's solved left wrist back into IK.
        var basePos = mount.Offset - (!fp ? MotionC.ThirdEye : Vector3.zero);
        // No right-hand animation, calibration offset or solved wrist drives the idle shield.
        // Use the configured Z verbatim. Actual obstructions still retract the render rig.
        float stride = Mathf.Sin(curve.Phase), bounce = Mathf.Sin(2 * curve.Phase - .6f);
        var sway = new Vector3(-.031f + .020f * stride, -.046f + .016f * bounce, .012f * Mathf.Cos(curve.Phase)) * run;
        var proc = player.ProceduralWeaponAnimation;
        float lean = proc != null ? proc.SmoothedTilt * proc.PossibleTilt : context.SmoothedTilt;
        if (Mathf.Abs(lean) < .01f) lean = context.SmoothedTilt;
        var lag = new Vector3(curve.LagX, curve.LagY, 0) * inertia.Value;
        var leanFrame = axes * Quaternion.AngleAxis(Mathf.Clamp(lean * leanGain.Value, -35, 35), Vector3.forward);
        var guard = origin + leanFrame * (basePos + sway * (1 - reload) + lag * .038f + new Vector3(-.06f, -.06f, -.025f) * reload);
        var guardRot = leanFrame * Quaternion.Euler(-lag.y * 3, lag.x * 4, -lag.x * 1.6f + reload * 12) * mount.Angles;
        var runRotation = guardRot * Quaternion.Euler(run * (6 + bounce * 2.8f), run * (-12 + stride * 5), run * (9 - stride * 4));
        guard += guardRot * Grip - runRotation * Grip;
        guardRot = runRotation;
        // Pin the tapered edge beside the window below the animated prop, rather than lowering the whole shield.
        var roll = Quaternion.AngleAxis(-tilt.Value, Vector3.forward);
        var aimRot = axis * roll;
        var contact = pivot + axis * new Vector3(0, -clearance.Value, .085f + reach.Value);
        // Leave room for the glove at registration. Move the panel, never the sight.
        var edge = m.Animated ? WindowEdge + Vector3.left * .063f : WindowEdge;
        var aimPos = contact - aimRot * edge;
        var rotation = Quaternion.Slerp(guardRot, aimRot, a);
        var position = Vector3.Lerp(guard, aimPos, a);
        // Blend around the left hand, with a short draw arc instead of popping in at full height.
        var hand = Vector3.Lerp(guard + guardRot * Grip, aimPos + aimRot * Grip, a);
        position = Vector3.Lerp(position, hand - rotation * Grip, .8f);
        if (m.Animated) PoseTargets(rig, player, origin, axes, raw, lean, basePos, lag, aimPos, aimRot, draw, reload, fp, ref position, ref rotation);
        if (!fp)
        {
            var depth=MotionC.ThirdDepthCorrection(axes,mount.Offset,a);
            position+=depth;
            m.ReferenceCenter+=depth;
        }
        ReviewTargets(rig, player, origin, axes, leanFrame, ref position, ref rotation);
        if (a==0 && draw>=1 && Plugin.BashFrame(player)==0) rotation=MotionC.ShieldFrame(rotation,0);
        if (!fp)
        {
            var drop=MotionC.ThirdLowering(fp,m.Run.Weight*(1-a),Mathf.Max(reload,rig.Transfer.LowerWeight),Plugin.BashWeight(player));
            position+=drop;
            m.ReferenceCenter+=drop;
            if (m.Animated) rig.Pistol.position+=drop;
        }
        if (local)
        {
            var inverse = Quaternion.Inverse(axes);
            m.ExitPoint = inverse * (position - origin);
            m.ExitRotation = inverse * rotation;
            m.ExitProp = inverse * (rig.Pistol.position - origin);
            m.ExitPropRotation = inverse * rig.Pistol.rotation;
        }
        m.GripWeight = DrawPath.Ramp(curve.Draw,0,.14f) * (1-reload);
        if (m.Reloading && !rig.Transfer.Active) m.GripWeight = 0;
        if (curve.Draw < 1) DrawAt(rig,origin,axes,true);
        else rig.Shield.SetPositionAndRotation(position, rotation);
        if (local && wall.Value && curve.Draw >= .60f)
        {
            var before = rig.Pistol.position;
            if (m.Animated && draw >= .95f && (rig.Transfer.Active || (!m.Reloading && !BusyHands(player))))
                m.Wall.Apply(origin, axes, rig.Shield, rig.Pistol, m.ReferenceCenter, m.ReferenceRotation);
            else m.Wall.Apply(origin, axes, rig.Shield, rig.Pistol);
            m.RightDestination += rig.Pistol.position - before;
            if (diagnostics.Value && !m.LoggedWall && m.Wall.Pull > .02f && draw >= .99f)
            {
                m.LoggedWall = true;
                log.LogInfo($"G52 clearance: pullMm={m.Wall.Pull*1000:F1}");
            }
        }
        position = rig.Shield.position;
        rotation = rig.Shield.rotation;
        Plugin.ApplyFlashPose(player,ref position,ref rotation);
        Plugin.ApplyImpact(player, ref position, ref rotation);
        rig.Shield.SetPositionAndRotation(position, rotation);
        // Sample only after clearance. The visual impulse must never become input to the next sweep.
        try
        {
            bool authored = m.Animated && !m.Reloading && !BusyHands(player);
            rig.Shot.Sync(hands as Player.FirearmController, rig.Pistol, authored, a, draw,
                rig.Transfer.DrivesSlide ? rig.Transfer.SlideHold : null);
        }
        catch (Exception ex) { rig.Shot.Unbind(); Warn("shot", ex.Message); }
        // Also restore Trim when the game completes or interrupts a transfer this frame.
        if (!rig.Transfer.ReviewHand(rig.Pistol,origin,axes))
            rig.Transfer.Pose(rig.Shield, rig.Pistol, origin, axes);
        // Start a switch from the visible pose, even midway through the hand-off or at a wall.
        if (curve.Draw >= 1)
        {
            var inverse = Quaternion.Inverse(axes);
            m.ExitPoint = inverse * (rig.Shield.position-origin);
            m.ExitRotation = inverse * rig.Shield.rotation;
            m.ExitProp = inverse * (rig.Pistol.position-origin);
            m.ExitPropRotation = inverse * rig.Pistol.rotation;
        }
        if (diagnostics.Value && (m.LastAim != aiming || (pair && !m.LoggedPair)))
        {
            log.LogInfo($"G52 pose: ADS={aiming}, tilt={tilt.Value:F0}, node={weapon?.name}, pair={pair}, empty={empty}, ergo={m.Ergo:F1}, duration={curve.Seconds:F3}");
            m.LoggedPair |= pair;
            m.LastAim = aiming;
        }
        return true;
    }

    // Only observe the solver chains after the native hand poser has run. Never lend
    // targets to FinalIK: the next animation update must see unmodified inputs.
    private static void CaptureLimbs(Player __instance, LimbIK[] ____limbs)
    {
        var self = active;
        if (self == null || ____limbs == null || ____limbs.Length < 2 || !____limbs[0] || !____limbs[1] ||
            !self.rigs.TryGetValue(__instance, out var rig) || rig.View == View.Back) return;
        var m = rig.Motion;
        var left = ____limbs[0].solver;
        var right = ____limbs[1].solver;
        if (left?.bone3?.transform == null || right?.bone3?.transform == null) return;
        if (left.bone3.transform == __instance.PlayerBones?.RightPalm) (left, right) = (right, left);
        m.Left = left; m.Right = right;
        if (self.diagnostics.Value && !m.LoggedIk)
        {
            m.LoggedIk = true;
            self.log.LogInfo($"G52 render IK: {rig.View}, left={left.bone3.transform.name}, right={right.bone3.transform.name}");
        }
    }

    // EFT 4.1.6 uses different XY gain on exit and multiplies the depth gain by
    // CameraSmoothOut as well. Borrow the three gains only during this invocation.
    private struct CameraGains
    {
        internal float In, Out, Depth;
        internal bool Applied;
    }
    private static void CameraStart(ProceduralWeaponAnimation __instance, float __0, float ____overweightAimingMultiplier,
        ref float ____aimingSpeed, out CameraGains __state)
    {
        __state = default;
        var self = active;
        if (self == null || !self.enabled.Value || __0 <= 0) return;
        try
        {
            foreach (var entry in self.rigs)
            {
                var p = entry.Key;
                var rig = entry.Value;
                if (!p || rig.View != View.First || !ReferenceEquals(__instance, p.ProceduralWeaponAnimation) ||
                    !IsCurrent(p, rig) || p.MovementContext == null) continue;
                bool aiming = __instance.IsAiming;
                var m = rig.Motion;
                m.Step(p, aiming && !rig.Transfer.Recovering, self);
                float k = m.Curve.StepFraction;
                if (rig.Transfer.Recovering || k < 0 || aiming != p.HandsController.IsAiming || m.Reloading || p.IsSprintEnabled) return;
                float speed = k / __0;
                float xy = aiming ? __instance.CameraSmoothBlender.Value * ____overweightAimingMultiplier : 1;
                if (!(xy > .0001f)) return;
                float depth = aiming ? 1 + 100 * __instance.HandsContainer.HandsPosition.GetRelative().y +
                    10 * __instance.TurnAway.Position.y : speed;
                __state = new CameraGains { In = ____aimingSpeed, Out = __instance.CameraSmoothOut,
                    Depth = __instance.CameraSmoothTime, Applied = true };
                if (aiming) ____aimingSpeed = speed / xy;
                else __instance.CameraSmoothOut = speed;
                if (depth > .001f) __instance.CameraSmoothTime = speed / depth;
                return;
            }
        }
        catch (Exception ex) { self.Warn("camera", ex.Message); }
    }

    private static void CameraEnd(ProceduralWeaponAnimation __instance, ref float ____aimingSpeed, CameraGains __state)
    {
        if (!__state.Applied) return;
        ____aimingSpeed = __state.In;
        __instance.CameraSmoothOut = __state.Out;
        __instance.CameraSmoothTime = __state.Depth;
    }
}
