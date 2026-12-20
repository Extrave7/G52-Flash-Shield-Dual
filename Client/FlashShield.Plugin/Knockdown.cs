using System.Collections.Generic;
using EFT;
using EFT.InputSystem;
using EFT.ItemInHandSubsystem;
using UnityEngine;

namespace FlashShield.Plugin;

public sealed partial class Plugin
{
    private readonly List<Knockdown> knocked = new();

    private static void StopHands(Player p)
    {
        if (p.HandsController is not Player.FirearmController controller || controller.Destroyed || controller.CurrentOperation==null) return;
        if (controller.IsTriggerPressed) controller.SetTriggerPressed(false);
        if (controller.IsAiming) controller.SetAim(false);
    }

    private static bool BlockedHands(Player p)
    {
        var self=instance;
        if (self==null || !p) return false;
        if (p==self.striker && self.bash.Active && p.HandsController && ReferenceEquals(Equipped(p),self.bashItem) &&
            (ReferenceEquals(p.HandsController.Item,self.bashItem))) return true;
        return Stunned(p);
    }

    internal static bool Stunned(Player p)
    {
        if (instance==null || instance.knocked.Count==0 || !p) return false;
        foreach (var effect in instance.knocked)
            if (effect.Target==p && effect.Locked) return true;
        return false;
    }

    // Overlay the native busy queries. Timed state never writes a permanent controller flag.
    private static void HandsBusy(Player.AbstractHandsController __instance,ref bool __result)
    {
        if (__result || instance==null) return;
        foreach (var effect in instance.knocked)
            if (effect.Locked && ReferenceEquals(effect.Target.HandsController,__instance)) { __result=true; return; }
    }

    private static bool AllowLeft(LeftHandController __instance)
    {
        if (instance==null) return true;
        foreach (var effect in instance.knocked)
            if (effect.Locked && ReferenceEquals(effect.Target.LeftHandController,__instance)) return false;
        return true;
    }

    private static void LeftBusy(LeftHandController __instance,ref bool __result)
    {
        if (!__result && !AllowLeft(__instance)) __result=true;
    }

    private static void ContextBusy(Player ____player,ref bool __result)
    {
        if (!__result && Stunned(____player)) __result=true;
    }

    private static void StopMovement(Player __instance,ref Vector2 __0)
    {
        if (Stunned(__instance)) __0=Vector2.zero;
        else if (Blind(__instance) is { } effect && __instance.MovementContext!=null)
            __0=effect.Motion.Input(Time.time,__instance.Rotation.x);
    }

    private static bool HoldProne(Player ____player,bool __0) => __0 || !Stunned(____player);

    private static bool HandCommand(ECommand command) => command is
        ECommand.ToggleShooting or ECommand.ToggleAlternativeShooting or ECommand.BeginInteracting or
        ECommand.BeginSpecialInteracting or ECommand.ThrowGrenade or ECommand.PressThrowGrenade or
        ECommand.NextGrenadeStage or ECommand.TryHighThrow or ECommand.TryLowThrow or ECommand.ReloadWeapon or
        ECommand.QuickReloadWeapon or ECommand.NextMagazine or ECommand.PreviousMagazine or ECommand.ChangeWeaponMode or
        ECommand.ForceAutoWeaponMode or ECommand.CheckFireMode or ECommand.SelectKnife or ECommand.QuickKnifeKick or
        ECommand.SelectFirstPrimaryWeapon or ECommand.SelectSecondPrimaryWeapon or ECommand.SelectSecondaryWeapon or
        ECommand.QuickSelectSecondaryWeapon or ECommand.ExamineWeapon or ECommand.CheckChamber or ECommand.CheckAmmo or
        ECommand.ToggleTacticalDevice or ECommand.NextTacticalDevice or ECommand.ToggleTacticalInteraction or
        ECommand.ChangeScope or ECommand.ChangeScopeMagnification or ECommand.ToggleGoggles or ECommand.FoldStock or
        ECommand.LeftStanceToggle or ECommand.SetLeftStance or ECommand.ThrowItem or ECommand.DropBackpack or
        ECommand.ChamberUnload or ECommand.UnloadMagazine or ECommand.WeaponMounting or ECommand.ToggleBipods or
        ECommand.ToggleAnimBlindFireAbove or ECommand.ToggleAnimBlindFireRight or ECommand.ToggleBlindAbove or
        ECommand.ToggleBlindRight or ECommand.ToggleProne or ECommand.ToggleDuck or ECommand.Jump or ECommand.Vaulting or
        ECommand.ToggleSprinting or ECommand.NextWalkPose or ECommand.PreviousWalkPose or
        >= ECommand.SelectFastSlot4 and <= ECommand.SelectFastSlot0 or >= ECommand.PressSlot4 and <= ECommand.PressSlot0;

    private static bool AllowInput(Player.FirearmController __instance,bool __0)
    {
        if (!__0) return true;
        var player=__instance._player;
        return !BlockedHands(player) && Blind(player)?.DrivingTrigger!=false;
    }
    private static bool AllowReload(Player.FirearmController __instance,ref bool __result)
    {
        if (!BlockedHands(__instance._player)) return true;
        __result=false;
        return false;
    }
    private static bool AllowNewReload(Player.FirearmController __instance,ref bool __result)
    {
        if (Blind(__instance._player)==null) return AllowReload(__instance,ref __result);
        __result=false;
        return false;
    }
    private static bool AllowBotAction(BotData __instance,ref bool __result)
    {
        if (instance==null || !__instance._owner) return true;
        var player=__instance._owner.GetPlayer;
        if (!BlockedHands(player) && Blind(player)==null) return true;
        __result=false;
        return false;
    }
    // Let the native operation receive its end events even if the swing was already active.
    private static bool AllowMeleeContact(Player ___Owner) => !Stunned(___Owner) && Blind(___Owner)==null;

    private static bool AllowKick(Player.KnifeController __instance,ref bool __result)
    {
        if (instance==null) return true;
        foreach (var blind in instance.blinded)
        {
            if (!ReferenceEquals(blind.Target.HandsController,__instance)) continue;
            __result=false;
            return false;
        }
        foreach (var effect in instance.knocked)
        {
            if (!effect.Locked || !ReferenceEquals(effect.Target.HandsController,__instance)) continue;
            __result=false;
            return false;
        }
        return true;
    }

    // Alive actors stay on the native character controller. Only undo a prone pose we requested.
    private sealed class Knockdown
    {
        internal readonly Player Target;
        private readonly bool originallyProne;
        private readonly float originalPose;
        private bool requestedProne, requestedDuck, reported, poseFailed;
        private readonly KnockdownClock clock=new();
        private Vector3 away;
        internal bool Locked => Target && Target.isActiveAndEnabled && Target.HealthController?.IsAlive==true && clock.Locked(Time.time);
        internal Knockdown(Player target,bool prone)
        {
            Target=target;
            originallyProne=prone;
            originalPose=target.PoseLevel;
        }
        internal void Begin(Vector3 direction,float duration,bool prone)
        {
            float remaining=clock.Begin(Time.time,duration,prone);
            reported=poseFailed=false;
            away=Vector3.ProjectOnPlane(direction,Vector3.up).normalized;
            if (!Locked) return;
            if (Target.IsSprintEnabled) Target.EnableSprint(false);
            var bot=Target.AIData?.BotOwner;
            StopHands(Target);
            if (bot)
            {
                bot!.ShootData?.EndShoot();
                bot.ShootData?.BlockFor(remaining);
                if (bot.Mover!=null && bot.Mover.RemainPause<remaining) bot.Mover.MovementPause(remaining,false);
            }
            if (Target.HandsController is Player.KnifeController { Destroyed:false, CurrentOperation:Player.KnifeController.Kick kick } melee)
            {
                kick.BrakeCombo();
                melee.SetDeflected(true);
                if (instance?.impactLog.Value==true) instance.Logger.LogInfo("G52 control melee deflected");
            }
            if (!prone && !Target.UsedSimplifiedSkeleton && Target.MovementContext is { CanProne:true } context)
            {
                context.IsInPronePose=true;
                requestedProne|=Target.IsInPronePose;
            }
        }
        internal bool Tick()
        {
            if (!Target || !Target.isActiveAndEnabled || Target.HealthController?.IsAlive!=true) return false;
            if (poseFailed) return Locked;
            try { return ApplyPose(); }
            catch (System.Exception ex)
            {
                // A controller swap or unsupported skeleton must not cancel the timed hand lock.
                poseFailed=true;
                instance?.Logger.LogWarning("G52 pose fallback, retaining hand lock: "+ex);
                return Locked;
            }
        }
        private bool ApplyPose()
        {
            if (clock.Falling)
            {
                var delta=clock.Advance(Time.time);
                var displacement=away*delta.back+Vector3.up*delta.up;
                // Keep each collision sweep short even when a frame spans most of the knockback.
                int steps=Mathf.Max(1,Mathf.CeilToInt(displacement.magnitude/.15f));
                for (int i=0;i<steps;i++)
                    Target.CharacterController?.Move(displacement/steps,Time.deltaTime/steps);
            }
            if (!Locked) return clock.Falling;
            StopHands(Target);
            var bot=Target.AIData?.BotOwner;
            if (bot && bot!.Mover!=null && !bot.Mover.Pause) bot.Mover.MovementPause(.06f,false);
            if (!reported && !clock.Falling && instance?.impactLog.Value==true)
            {
                reported=true;
                instance.Logger.LogInfo($"G52 control role={Target.Profile?.Info?.Settings?.Role} local={Target.IsYourPlayer} prone={Target.IsInPronePose} hands={Target.HandsController?.IsHandsProcessing()} left={Target.LeftHandController?.InAction} simplified={Target.UsedSimplifiedSkeleton}");
            }
            if (!clock.CanLower || Target.IsInPronePose || Target.MovementContext==null) return true;
            var context=Target.MovementContext;
            if (!Target.UsedSimplifiedSkeleton && context.CanProne)
            {
                context.IsInPronePose=true;
                requestedProne|=Target.IsInPronePose;
            }
            if (!Target.IsInPronePose)
            {
                if (bot && bot!.Mover!=null) bot.SetPose(0);
                context.SetPoseLevel(0,true);
                requestedDuck=true;
            }
            return true;
        }
        internal void Release()
        {
            if (reported && instance?.impactLog.Value==true) instance.Logger.LogInfo("G52 control released");
            if ((!requestedDuck && !requestedProne) || originallyProne || !Target || !Target.isActiveAndEnabled || Target.HealthController?.IsAlive!=true ||
                Target.MovementContext==null || !Target.MovementContext.CanStandAt(originalPose)) return;
            var context=Target.MovementContext;
            if (requestedProne && Target.IsInPronePose) context.IsInPronePose=false;
            if (requestedDuck && !Target.IsInPronePose)
            {
                Target.AIData?.BotOwner?.Mover?.SetPose(originalPose);
                context.SetPoseLevel(originalPose,true);
            }
        }
    }
}
