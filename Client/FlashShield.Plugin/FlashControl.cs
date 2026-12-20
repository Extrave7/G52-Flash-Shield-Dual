using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace FlashShield.Plugin;

public sealed partial class Plugin
{
    [ThreadStatic] private static Player.FirearmController? blindShot;
    private bool blindFireReady, blindAutoReady;

    private void InstallBlindHooks()
    {
        BindBlindSettings();
        int attached=0,attempted=0;
        bool Hook(Type type,string method,string? prefix=null,string? postfix=null,string? finalizer=null,Type[]? args=null,string? transpiler=null)
        {
            attempted++;
            try
            {
                var target=AccessTools.DeclaredMethod(type,method,args) ?? throw new MissingMethodException(type.Name,method);
                harmony.Patch(target,
                    prefix:prefix==null ? null : new HarmonyMethod(typeof(Plugin),prefix) { priority=Priority.First },
                    postfix:postfix==null ? null : new HarmonyMethod(typeof(Plugin),postfix) { priority=Priority.Last },
                    transpiler:transpiler==null ? null : new HarmonyMethod(typeof(Plugin),transpiler),
                    finalizer:finalizer==null ? null : new HarmonyMethod(typeof(Plugin),finalizer),ilmanipulator:null);
                attached++;
                return true;
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"G52 flash AI hook {type.Name}.{method}: {ex}");
                return false;
            }
        }

        // Keep maintenance, health and weapon operations ticking. Only suspend decisions and sensor updates.
        Hook(typeof(AICoreController),"Update",transpiler:nameof(GuardAgentTick));
        Hook(typeof(BotMover),"ManualUpdate",nameof(AllowBotUpdate));
        Hook(typeof(BotMover),"ManualFixedUpdate",nameof(AllowBotUpdate));
        Hook(typeof(BotSteering),"ManualFixedUpdate",nameof(AllowBotUpdate));
        Hook(typeof(AimingManager),"ManualUpdate",nameof(AllowBotUpdate));
        Hook(typeof(BotNightVisionData),"ManualUpdate",nameof(AllowBotUpdate));
        Hook(typeof(LookSensor),"CheckAllEnemies",nameof(AllowLook));
        Hook(typeof(EnemyInfo),"SetVisible",nameof(LimitDetection));
        Hook(typeof(EnemyInfo),"set_IsVisible",nameof(LimitDetection));
        Hook(typeof(EnemyInfo),"SetCanShoot",nameof(LimitDetection));

        // Shared player inputs below BigBrain, SAIN and third-party movement code.
        Hook(typeof(Player),"Rotate",nameof(AllowFreeInput),args:new[]{typeof(Vector2),typeof(bool)});
        Hook(typeof(Player),"EnableSprint",nameof(AllowSprint));
        Hook(typeof(Player),"Jump",nameof(AllowFreeInput));
        Hook(typeof(Player),"EnableVaulting",nameof(AllowFreeInput));
        Hook(typeof(MovementContext),"SetRotation",nameof(AllowRotation));
        Hook(typeof(MovementContext),"set_MovementDirection",nameof(FilterDirection));
        Hook(typeof(BotAISteeringImpostorCharacterController),"SetSteerDirection",nameof(FilterSteer));
        Hook(typeof(ShootData),"Shoot",nameof(AllowBotShot),args:Type.EmptyTypes);
        Hook(typeof(ShootData),"set_Shooting",nameof(FilterShooting));
        bool mode=Hook(typeof(Player.FirearmController.Idling),"SetTriggerPressed",transpiler:nameof(GuardFireMode));
        bool cycle=Hook(typeof(Player.FirearmController.AutomaticFireOperation),"InternalOnFireEndEvent",transpiler:nameof(GuardFireMode));
        blindAutoReady=mode && cycle;
        var gun=typeof(Player.FirearmController);
        bool shot=Hook(gun,"Shot",nameof(BeginBlindShot),finalizer:nameof(FinishBlindShot));
        bool scatter=Hook(gun,"AdjustShotVectors",postfix:nameof(ScatterBlindShot));
        blindFireReady=shot && scatter;
        Logger.LogInfo($"G52 {Version} flash AI: hooks={attached}/{attempted} blindFire={blindFireReady} auto={blindAutoReady}");
    }

    private static BlindBot? Blind(Player? player)
    {
        if (instance==null || instance.blinded.Count==0 || !player) return null;
        foreach (var effect in instance.blinded)
            if (ReferenceEquals(effect.Target,player)) return effect;
        return null;
    }

    // HarmonyX runs other prefixes even after a veto. BigBrain executes actions in its
    // prefix, so gate the call site one level earlier and leave the agent list intact.
    private static IEnumerable<CodeInstruction> GuardAgentTick(IEnumerable<CodeInstruction> instructions)
    {
        return ReplaceCalls(instructions,typeof(AICoreAgentBase),"Update",nameof(TickSightedAgent),1);
    }

    private static IEnumerable<CodeInstruction> GuardFireMode(IEnumerable<CodeInstruction> instructions,System.Reflection.MethodBase original)
    {
        int expected=original.DeclaringType==typeof(Player.FirearmController.Idling) ? 3 : 1;
        return ReplaceCalls(instructions,typeof(Weapon),"get_SelectedFireMode",nameof(BlindFireMode),expected);
    }

    private static IEnumerable<CodeInstruction> ReplaceCalls(IEnumerable<CodeInstruction> instructions,Type type,string name,string replacement,int expected)
    {
        var method=AccessTools.DeclaredMethod(type,name);
        var guarded=AccessTools.DeclaredMethod(typeof(Plugin),replacement);
        int calls=0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(method))
            {
                instruction.opcode=OpCodes.Call;
                instruction.operand=guarded;
                calls++;
            }
            yield return instruction;
        }
        if (calls!=expected) throw new InvalidOperationException($"Unexpected {type.Name}.{name} calls: {calls}");
    }

    private static void TickSightedAgent(AICoreAgentBase agent)
    {
        if (instance!=null)
        {
            foreach (var effect in instance.blinded)
            {
                if (!ReferenceEquals(effect.Bot?.Brain?.Agent,agent)) continue;
                effect.SkippedDecisions++;
                return;
            }
        }
        agent.Update();
    }

    private static bool AllowBotUpdate(BotData __instance) => Blind(__instance._owner?.GetPlayer)==null;
    private static bool AllowLook(LookSensor __instance)
    {
        if (Blind(__instance._botOwner?.GetPlayer)==null) return true;
        __instance._cacheToLookEnemyInfos?.Clear();
        return false;
    }
    private static void LimitDetection(EnemyInfo __instance,ref bool __0)
    {
        if (__0 && Blind(__instance.Owner?.GetPlayer)!=null) __0=false;
    }

    private static bool AllowFreeInput(Player __instance) => Blind(__instance)==null;
    private static bool AllowRotation(Player ____player) => Blind(____player)?.DrivingRotation!=false;
    private static bool AllowSprint(Player __instance,bool __0)
    {
        if (Stunned(__instance)) return !__0;
        if (__0 && SprintLocked(__instance)) return false;
        var effect=Blind(__instance);
        return effect==null || __0==effect.Motion.Sprint(Time.time);
    }
    private static void FilterDirection(Player ____player,ref Vector2 __0) => StopMovement(____player,ref __0);
    private static void FilterSteer(BotAISteeringImpostorCharacterController __instance,ref Vector3 __0)
    {
        if (instance==null) return;
        foreach (var effect in instance.blinded)
            if (effect.Target && effect.Target.MovementContext!=null && ReferenceEquals(effect.Target.CharacterController,__instance))
                __0=Stunned(effect.Target) ? Vector3.zero : effect.Motion.Travel(Time.time);
    }
    // SAIN's own Shoot prefix can still run, even when the original method is skipped.
    private static void FilterShooting(ShootData __instance,ref bool __0)
    {
        if (__0 && Blind(__instance._owner?.GetPlayer)!=null) __0=false;
    }
    private static bool AllowBotShot(ShootData __instance,ref bool __result)
    {
        if (Blind(__instance._owner?.GetPlayer)==null) return true;
        __result=false;
        return false;
    }
    private static bool AllowAim(Player.FirearmController __instance,bool __0) =>
        !__0 || (!BlockedHands(__instance._player) && Blind(__instance._player)==null);

    // Only the two firing operations see the temporary mode. Leave the item and UI untouched.
    private static Weapon.EFireMode BlindFireMode(Weapon weapon)
    {
        if (instance!=null)
        {
            foreach (var effect in instance.blinded)
                if (ReferenceEquals(effect.Automatic,weapon)) return Weapon.EFireMode.fullauto;
        }
        return weapon.SelectedFireMode;
    }

    // SAIN also samples AdjustShotVectors outside actual shots.
    private static void BeginBlindShot(Player.FirearmController __instance,out Player.FirearmController? __state)
    {
        __state=blindShot;
        blindShot=Blind(__instance._player)!=null ? __instance : null;
    }
    private static void FinishBlindShot(Player.FirearmController? __state) => blindShot=__state;
    private static void ScatterBlindShot(Player.FirearmController __instance,ref Vector3 __1)
    {
        if (!ReferenceEquals(blindShot,__instance)) return;
        var effect=Blind(__instance._player);
        if (effect==null) return;
        var rng=instance!.blindRandom;
        var jitter=new Vector2((float)rng.NextDouble()*2-1,(float)rng.NextDouble()*2-1);
        __1=effect.Motion.Scatter(Time.time,jitter);
        effect.Shots++;
    }
}
