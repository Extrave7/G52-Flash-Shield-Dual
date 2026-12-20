using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.InputSystem;
using EFT.InventoryLogic;
using EFT.ItemInHandSubsystem;
using HarmonyLib;
using UnityEngine;

namespace FlashShield.Plugin;

internal sealed partial class ShieldVisuals
{
    internal MeshFilter? BashPanel(Player p, Item item)
    {
        if (!ActiveShield(p,item,false)) return null;
        var rig=rigs[p];
        if (rig.Transfer.Active || rig.Motion.Curve.Draw<1 || !rig.Healthy) return null;
        return rig.Panel;
    }
}

public sealed partial class Plugin
{
    private readonly BashClock bash = new();
    private Player? striker;
    private Item? bashItem;
    private GameWorld? bashWorld;
    private ConfigEntry<float> stunSeconds = null!;
    private bool bashReady, pendingContact;
    private float vReleaseUntil;

    private void InstallBash()
    {
        stunSeconds=Config.BindSetting("G52 盾击", "击倒控制秒数", 1.5f,
            new ConfigDescription("AI 和玩家受击后双手忙碌的秒数。已卧倒者只受控制，免本次盾击伤害和击飞。",new AcceptableValueRange<float>(0,4)));
        void Hook(Type type,string method,string prefix,params Type[] args)
        {
            var target=AccessTools.DeclaredMethod(type,method,args) ?? throw new MissingMethodException(type.Name,method);
            harmony.Patch(target,prefix:new HarmonyMethod(typeof(Plugin),prefix));
        }
        void Busy(Type type,string method,string handler)
        {
            var target=AccessTools.DeclaredMethod(type,method,Type.EmptyTypes) ?? throw new MissingMethodException(type.Name,method);
            harmony.Patch(target,postfix:new HarmonyMethod(typeof(Plugin),handler));
        }
        Busy(typeof(Player.AbstractHandsController),"IsHandsProcessing",nameof(HandsBusy));
        Busy(typeof(Player.FirearmController),"IsHandsProcessing",nameof(HandsBusy));
        Busy(typeof(LeftHandController),"get_InAction",nameof(LeftBusy));
        Busy(typeof(MovementContext),"IsHandsProcessing",nameof(ContextBusy));
        Busy(typeof(MovementContext),"get_BlockFirearms",nameof(ContextBusy));
        Hook(typeof(LeftHandController),"ToggleHand",nameof(AllowLeft),typeof(Item));
        Hook(typeof(MovementContext),"set_IsInPronePose",nameof(HoldProne),typeof(bool));
        Hook(typeof(Player),"Move",nameof(StopMovement),typeof(Vector2));
        Hook(typeof(Player.FirearmController),"CanPressTrigger",nameof(AllowReload));
        Hook(typeof(Player.FirearmController),"CanInteract",nameof(AllowReload));
        Hook(typeof(Player.FirearmController),"SetTriggerPressed",nameof(AllowInput),typeof(bool));
        Hook(typeof(Player.FirearmController),"SetAim",nameof(AllowAim),typeof(bool));
        Hook(typeof(Player.FirearmController),"CanStartReload",nameof(AllowNewReload));
        Hook(typeof(Player.KnifeController),"MakeKnifeKick",nameof(AllowKick));
        Hook(typeof(Player.KnifeController),"MakeAlternativeKick",nameof(AllowKick));
        Hook(typeof(BotWeaponManager),"CanChangeHands",nameof(AllowBotAction));
        Hook(typeof(BotFirstAid),"ShallStartUse",nameof(AllowBotAction));
        Hook(typeof(BotSurgicalKit),"ShallStartUse",nameof(AllowBotAction));
        Hook(typeof(BotStimulators),"CanUseNow",nameof(AllowBotAction));
        Hook(typeof(BotGrenadeController),"CanThrowGrenade",nameof(AllowBotAction),typeof(Vector3));
        Hook(typeof(BotGrenadeController),"CanThrowGrenade",nameof(AllowBotAction),typeof(Vector3),typeof(Vector3));
        Hook(typeof(GamePlayerOwner),"TranslateCommand",nameof(BashInput),typeof(ECommand));
        Hook(typeof(KnifeCollider),"ManualUpdate",nameof(AllowMeleeContact));
        bashReady=true;
        Logger.LogInfo($"G52 {Version} shield bash: V, contact 429, hands busy, melee deflect, flash on active slot");
    }

    private bool CanHold(Player p, Item? item) => bashReady && isActiveAndEnabled && p && IsLocal(p) &&
        p.isActiveAndEnabled && (p.HealthController?.IsAlive==true || p is HideoutPlayer) && !p.IsInventoryOpened &&
        !GamePlayerOwner.IgnoreInputInNPCDialog && !GamePlayerOwner.IgnoreInputWithKeepResetLook &&
        !p.IsInBufferZone && p.MovementContext is { IsAnimatorInteractionOn:false, IsStationaryWeaponInHands:false } &&
        !p.IsInPronePose && p.HandsController is { Destroyed:false } hands && !hands.IsInventoryOpen() &&
        !Stunned(p) && item!=null && ReferenceEquals(hands.Item,item);

    private static bool BashInput(GamePlayerOwner __instance,ECommand __0,ref InputNode.ETranslateResult __result)
    {
        var self=instance;
        if (self==null || Time.timeScale<=0) return true;
        var p=__instance.Player;
        if ((__0==ECommand.ToggleSprinting && SprintLocked(p)) || (Stunned(p) && HandCommand(__0)))
        {
            __result=InputNode.ETranslateResult.Block;
            return false;
        }
        if (__0 is ECommand.SelectFirstPrimaryWeapon or ECommand.SelectSecondPrimaryWeapon or ECommand.SelectSecondaryWeapon)
        {
            try
            {
                if (!p || !__instance.CanTranslateCommand(__0) || !self.ShieldSlot(p,__0)) return true;
                __result=InputNode.ETranslateResult.Block;
                return false;
            }
            catch (Exception ex) { self.WarnOnce(ex); return true; }
        }
        if (__0 is not (ECommand.SelectKnife or ECommand.QuickKnifeKick)) return true;
        if (!p || self.visuals==null || !self.bashReady) return true;
        if (!Input.GetKey(KeyCode.V) && !Input.GetKeyUp(KeyCode.V) && Time.unscaledTime>=self.vReleaseUntil) return true;
        try
        {
            var item=Equipped(p);
            if (item==null || !self.CanHold(p,item) || !self.visuals.ActiveShield(p,item,false)) return true;
        }
        catch (Exception ex) { self.WarnOnce(ex); return true; }
        __result=InputNode.ETranslateResult.Block;
        return false;
    }

    private readonly Dictionary<Player,BashClock> remoteSwings=new();
    private readonly List<Player> finishedSwings=new();
    private readonly Dictionary<Player,float> remotePulses=new();

    internal void RemoteContact(Player p) => RemoteCue(p,PickAction(hits,ref lastHit),.65f);

    internal void RemoteSwing(Player p)
    {
        if (!remoteSwings.TryGetValue(p,out var clock)) remoteSwings.Add(p,clock=new BashClock());
        clock.Begin();
    }

    internal static float BashFrame(Player p)
    {
        var self=instance;
        if (self==null) return 0;
        if (ReferenceEquals(self.striker,p)) return self.bash.Frame;
        return self.remoteSwings.TryGetValue(p,out var swing) ? swing.Frame : 0;
    }

    private void TickRemoteSwings()
    {
        finishedSwings.Clear();
        foreach (var entry in remoteSwings)
        {
            var p=entry.Key;
            var clock=entry.Value;
            if (p && p.HealthController?.IsAlive==true && IsDedicated(p.HandsController?.Item))
            {
                bool pushed=clock.Pushing;
                clock.Advance(Time.deltaTime);
                if (!pushed && clock.Pushing) RemoteCue(p,PickAction(swings,ref lastSwing),.5f);
                if (clock.Active) continue;
            }
            finishedSwings.Add(p);
        }
        foreach (var p in finishedSwings) remoteSwings.Remove(p);
        finishedSwings.Clear();
    }

    private void RemoteCue(Player p,AudioClip? clip,float gain)
    {
        if (!clip || !remote.Value || !sound.Value) return;
        var anchor=p.PlayerBones.Ribcage?.Original?.position ?? p.Transform.position;
        AudioSource.PlayClipAtPoint(clip!,anchor,gain*volume.Value);
    }
    internal static float BashWeight(Player p)
    {
        float sample=BashFrame(p);
        return DrawPath.Ramp(sample,406,416)*(1-DrawPath.Ramp(sample,457,479));
    }

    private void CancelSwing()
    {
        striker=null;
        bashItem=null;
        pendingContact=false;
        bash.Cancel();
    }

    private void ResetBash()
    {
        CancelSwing();
        ResetFlash();
        remoteSwings.Clear();
        remotePulses.Clear();
        glareStrength=glareUntil=0;
        TickBlindBots(Time.time,true);
        bashWorld=null;
        if (detach!=null) FikaBridge.ClearSwings();
        vReleaseUntil=0;
        while (knocked.Count>0)
        {
            var effect=knocked[knocked.Count-1];
            knocked.RemoveAt(knocked.Count-1);
            try { effect.Release(); }
            catch (Exception ex) { WarnOnce(ex); }
        }
    }

    private void TickBash(bool reset)
    {
        if (!bashReady) return;
        var current=Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
        if (!current) current=null;
        if (reset || !ReferenceEquals(current,bashWorld))
        {
            ResetBash();
            bashWorld=current;
            if (reset) return;
        }
        if (Time.timeScale<=0 || Time.deltaTime<=0) return;
        if (detach!=null && current)
        {
            try { FikaBridge.Process(this,current!); }
            catch (Exception ex) { Logger.LogWarning("G52 Fika bash: "+ex); }
        }
        for (int i=knocked.Count-1;i>=0;i--)
        {
            var effect=knocked[i];
            try { if (effect.Tick()) continue; }
            catch (Exception ex) { Logger.LogWarning("G52 control: "+ex); }
            knocked.RemoveAt(i);
            try { effect.Release(); }
            catch (Exception ex) { WarnOnce(ex); }
        }
        TickRemoteSwings();
        bool pressed=Input.GetKeyDown(KeyCode.V);
        if (!pressed && !bash.Active) return;
        var p=current?.MainPlayer ?? localPlayer;
        if (!p || !Application.isFocused || AudioListener.pause) { CancelSwing(); return; }
        var item=Equipped(p!);
        if (item==null || !CanHold(p!,item) || visuals==null || !visuals.BashPanel(p!,item) ||
            p!.LeftHandController?.InAction==true || p.HandsController.IsInInteraction() ||
            p.HandsController is Player.FirearmController fc && (fc.IsInReloadOperation() || fc.IsInRemoveOperation()))
        {
            CancelSwing();
            return;
        }
        if (bash.Active)
        {
            if (p!=striker || !ReferenceEquals(item,bashItem)) { CancelSwing(); return; }
            bool pushed=bash.Pushing;
            pendingContact=bash.Advance(Time.deltaTime);
            if (!pushed && bash.Pushing) PlayBash(false);
            if (!bash.Active) CancelSwing();
            return;
        }
        vReleaseUntil=Time.unscaledTime+.45f;
        striker=p;
        bashItem=item;
        bash.Begin();
        StopHands(p);
        if (detach!=null && !FikaBridge.Solo() && p is not HideoutPlayer) FikaBridge.Swing(p,item.Id.ToString());
    }

    // Run after the rendered frame has been posed, never from a per-camera callback.
    internal static void ResolveBash()
    {
        var self=instance;
        if (self==null || !self.pendingContact) return;
        self.pendingContact=false;
        try { self.Contact(); }
        catch (Exception ex) { self.Logger.LogWarning("G52 bash contact: "+ex); }
    }

    private void Contact()
    {
        var world=bashWorld;
        var p=striker;
        var item=bashItem;
        if (!world || !p || p is HideoutPlayer || world!.MainPlayer!=p || item==null || visuals==null ||
            !CanHold(p!,item) || !ReferenceEquals(Equipped(p!),item)) return;
        var panel=visuals.BashPanel(p!,item);
        var shield=visuals.ActiveShield(p!,item,false);
        var chest=p!.PlayerBones.Ribcage?.Original ?? p.PlayerBones.Spine3?.Original;
        if (!panel || !shield || !chest) return;
        var box=new BashBox(shield!,panel!);
        int sequence=0;
        if (detach!=null && FikaBridge.Request(p,chest!.position,box,out sequence)) return;
        ResolveContacts(world,p,item,box,chest!.position,sequence);
    }

    internal bool ResolveContacts(GameWorld world,Player p,Item item,BashBox box,Vector3 origin,int sequence)
    {
        var seen=new HashSet<Player>();
        int walls=LayersMaskController.HighPolyWithTerrainMask | (1 << LayersMaskController.DoorLayer);
        foreach (var collider in box.Contacts(LayersMaskController.HitColliderMask))
        {
            if (!collider) continue;
            var target=collider.GetComponent<BodyPartCollider>()?.Player as Player ?? world.GetPlayerByCollider(collider);
            if (!target || target==p || target.HealthController?.IsAlive!=true || seen.Contains(target)) continue;
            var point=collider.ClosestPoint(box.Center);
            if (Vector3.Dot(point-origin,box.Forward)<=0 || Physics.Linecast(origin,point,walls,QueryTriggerInteraction.Ignore)) continue;
            seen.Add(target);
            try
            {
                if (detach!=null && FikaBridge.Forward(p,target,point,box.Rotation,stunSeconds.Value,sequence)) continue;
                Strike(world,p,item,target,collider,point,box.Forward,origin,stunSeconds.Value);
            }
            catch (Exception ex) { Logger.LogWarning("G52 bash target: "+ex); }
        }
        if (seen.Count>0)
        {
            if (p.IsYourPlayer) PlayBash(true);
            else RemoteContact(p);
            if (detach!=null && !FikaBridge.Solo()) FikaBridge.ContactSound(p,item.Id.ToString());
        }
        if (impactLog.Value) Logger.LogInfo($"G52 bash frame=429 center={box.Center} half={box.HalfSize} targets={seen.Count}");
        return seen.Count>0;
    }

    private static readonly (EBodyPart Part,EBodyPartColliderType Region)[] parts = {
        (EBodyPart.LeftArm,EBodyPartColliderType.LeftUpperArm), (EBodyPart.RightArm,EBodyPartColliderType.RightUpperArm),
        (EBodyPart.LeftLeg,EBodyPartColliderType.LeftThigh), (EBodyPart.RightLeg,EBodyPartColliderType.RightThigh),
        (EBodyPart.Stomach,EBodyPartColliderType.Pelvis), (EBodyPart.Chest,EBodyPartColliderType.RibcageUp),
        (EBodyPart.Head,EBodyPartColliderType.HeadCommon)
    };

    internal void Strike(GameWorld world,Player owner,Item item,Player target,Collider collider,Vector3 point,Vector3 direction,Vector3 origin,float duration)
    {
        var health=target.ActiveHealthController;
        if (target.MovementContext==null) return;
        bool prone=target.IsInPronePose;
        if (prone || health==null)
        {
            if (target.HealthController?.IsAlive==true) Control(target,direction,duration,prone);
            if (impactLog.Value)
                Logger.LogInfo($"G52 bash role={target.Profile?.Info?.Settings?.Role} side={target.Side} local={target.IsYourPlayer} prone={prone} budget=0 stun={duration:F2}");
            return;
        }
        var damage=new DamageInfo {
            DamageType=EDamageType.Melee, Player=world.GetAlivePlayerBridgeByProfileID(owner.ProfileId), Weapon=item,
            HitPoint=point, HitCollider=collider, Direction=direction, HitNormal=-direction, MasterOrigin=origin,
            HittedBallisticCollider=collider.GetComponent<BallisticCollider>(), SourceId=item.TemplateId.ToString()
        };
        var budget=new float[parts.Length];
        float remaining=0;
        for (int i=0;i<parts.Length;i++)
        {
            budget[i]=health.GetBodyPartHealth(parts[i].Part,false).Current;
            remaining+=budget[i];
        }
        BashClock.Distribute(budget);
        try
        {
            for (int i=0;i<parts.Length && health.IsAlive;i++)
            {
                if (budget[i]<=0) continue;
                damage.Damage=budget[i];
                damage.BodyPartColliderType=parts[i].Region;
                target.ApplyDamageInfo(damage,parts[i].Part,parts[i].Region,0);
            }
        }
        finally
        {
            if (target && health.IsAlive) Control(target,direction,duration,prone);
        }
        if (impactLog.Value)
        {
            float after=0;
            if (health.IsAlive)
                foreach (var part in parts) after+=health.GetBodyPartHealth(part.Part,false).Current;
            Logger.LogInfo($"G52 bash role={target.Profile?.Info?.Settings?.Role} side={target.Side} local={target.IsYourPlayer} prone={prone} budget=300 health={remaining:F1}->{after:F1} alive={health.IsAlive} stun={(health.IsAlive ? duration : 0):F2}");
        }
        if (!health.IsAlive)
        {
            var corpse=collider ? collider.GetComponentInParent<EFT.Interactive.Corpse>() : null;
            if (corpse && corpse!.Ragdoll!=null)
            {
                var body=corpse.Ragdoll;
                body.ApplyImpulse(collider,(direction+Vector3.up*.28f).normalized,point,8f);
                if (corpse.HasRagdoll) body.TryToApplyImpulse();
            }
        }
    }

    private void Control(Player target,Vector3 direction,float duration,bool prone)
    {
        var active=knocked.Find(effect=>effect.Target==target);
        if (active==null)
        {
            active=new Knockdown(target,prone);
            knocked.Add(active);
        }
        active.Begin(direction,duration,prone);
    }
}
