using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace FlashShield.Plugin;

public sealed partial class Plugin
{
    private sealed class BlindBot
    {
        internal readonly Player Target;
        internal BotOwner? Bot;
        internal readonly FlashDisorientation Motion;
        internal readonly float Start;
        internal readonly string Role;
        internal bool DrivingTrigger, DrivingRotation, Warned;
        internal float? PreviousSpeed;
        internal float NextPress;
        internal Weapon? Automatic;
        internal int Shots, SkippedDecisions;
        internal BlindBot(Player target,BotOwner? bot,FlashDisorientation motion,float start,string role)
        {
            Target=target;
            Bot=bot;
            Motion=motion;
            Start=start;
            Role=role;
        }
    }

    private readonly List<BlindBot> blinded=new();
    private readonly System.Random blindRandom=new();
    private ConfigEntry<float> scavBlind=null!, otherBlind=null!, nvgFactor=null!, pmcFreeze=null!;
    private ConfigEntry<float> coastWeight=null!, fireWeight=null!, panicWeight=null!, fleeWeight=null!;

    private void BindBlindSettings()
    {
        ConfigEntry<float> Setting(string key,float value,string description,float min=0,float max=100) =>
            Config.BindSetting("G52 AI 致盲",key,value,new ConfigDescription(description,new AcceptableValueRange<float>(min,max)));
        scavBlind=Setting("Scav 秒数",5,"盾闪命中普通 Scav 后的控制时间。",.5f,30);
        otherBlind=Setting("其他 AI 秒数",3,"PMC、首领、随从及未识别角色的控制时间。",.5f,30);
        nvgFactor=Setting("夜视仪倍率",2,"按命中瞬间夜视仪的开关状态计算，适用全部 AI。",1,5);
        pmcFreeze=Setting("PMC 放弃操作概率",10,"百分比。其余情况为原有的间歇扫射。");
        const string weights="四项权重按比例抽取。全为零时沿惯性前进。";
        coastWeight=Setting("Scav 惯性移动权重",25,weights);
        fireWeight=Setting("Scav 惯性射击权重",25,weights);
        panicWeight=Setting("Scav 恐慌扫射权重",25,weights);
        fleeWeight=Setting("Scav 转身逃跑权重",25,weights);
    }

    private static bool UsingNightVision(Player p,BotOwner? bot) =>
        p.NightVisionObserver?.CurrentValue?.Togglable?.On ?? bot?.NightVision?.UsingNow ?? false;

    private void BlindTarget(Player p,BotOwner? bot,Vector3 look)
    {
        float now=Time.time;
        var info=p.Profile?.Info;
        string role=info?.Settings?.Role.ToString() ?? "unknown";
        var group=FlashResponse.Group(role,info?.Side is EPlayerSide.Usec or EPlayerSide.Bear,
            bot?.Boss?.IamBoss==true || bot?.BotFollower?.HaveBoss==true);
        bool nvg=UsingNightVision(p,bot);
        float seconds=FlashResponse.Duration(group,nvg,scavBlind.Value,otherBlind.Value,nvgFactor.Value);
        var reaction=FlashResponse.Choose(group,blindRandom.NextDouble(),pmcFreeze.Value,
            coastWeight.Value,fireWeight.Value,panicWeight.Value,fleeWeight.Value);
        var context=p.MovementContext;
        var facing=new Vector2(Mathf.Atan2(look.x,look.z)*Mathf.Rad2Deg,0);
        var previous=facing;
        var velocity=Vector3.zero;
        if (context!=null)
        {
            try
            {
                facing=p.Rotation;
                previous=context.PreviousRotation;
                velocity=p.Velocity;
                if (velocity.x*velocity.x+velocity.z*velocity.z<.0025f) velocity=context.AbsoluteMovementDirection;
            }
            catch (Exception ex) { WarnOnce(ex); }
        }
        var turn=new Vector2(Mathf.DeltaAngle(previous.x,facing.x),Mathf.DeltaAngle(previous.y,facing.y))/Mathf.Max(.004f,Time.deltaTime);
        var muzzle=look;
        if (reaction==FlashReaction.RunAndFire && p.HandsController is Player.FirearmController { Destroyed:false } gun)
        {
            try { muzzle=gun.WeaponDirection; }
            catch (Exception ex) { WarnOnce(ex); }
        }
        float end=now+seconds;
        int old=blinded.FindIndex(entry=>entry.Target==p);
        if (old>=0)
        {
            end=Mathf.Max(end,blinded[old].Motion.End);
            ReleaseBlind(old,"refresh");
        }
        var motion=new FlashDisorientation(facing,now,end,(float)blindRandom.NextDouble(),reaction,velocity,turn,muzzle);
        var effect=new BlindBot(p,bot,motion,now,role);
        blinded.Add(effect);
        if (impactLog.Value)
            Logger.LogInfo($"G52 flash AI start role={role} id={p.GetInstanceID()} group={group} flag={p.IsAI} bot={bot!=null} "+
                $"nvg={nvg} mode={reaction} duration={end-now:F2}");
        ClearDetection(effect);
        DriveBlind(effect,now);
    }

    private void ClearDetection(BlindBot effect)
    {
        var bot=effect.Bot;
        try
        {
            StopBlindFire(effect.Target);
            if (bot?.ShootData?.Shooting==true) bot.ShootData.EndShoot();
            bot?.AimingManager?.CurrentAiming?.LoseTarget();
        }
        catch (Exception ex) { WarnBlind(effect,ex); }
        var known=bot?.EnemiesController?.EnemyInfos;
        if (known==null) return;
        foreach (var enemy in new List<EnemyInfo>(known.Values))
        {
            try
            {
                enemy.SetCanShoot(false);
                if (enemy.IsVisible) enemy.SetVisible(false);
            }
            catch (Exception ex) { WarnBlind(effect,ex); }
        }
    }

    private static void StopBlindFire(Player player)
    {
        // Released triggers can still have a queued semi-auto shot or an unfinished burst.
        if (player.HandsController is Player.FirearmController { Destroyed:false } hands)
        {
            if (hands.CurrentOperation is Player.FirearmController.FireOperation single)
                single._secondShotPlanned=false;
            if (hands.CurrentOperation is Player.FirearmController.AutomaticFireOperation automatic &&
                hands.Weapon?.SelectedFireMode==Weapon.EFireMode.burst)
                automatic._shotsInRound=automatic._burstShotsCount;
        }
        StopHands(player);
    }

    private void WarnBlind(BlindBot effect,Exception ex)
    {
        if (!effect.Warned) Logger.LogWarning($"G52 flash AI role={effect.Role}: {ex}");
        effect.Warned=true;
    }

    private void ReleaseBlind(int index,string reason)
    {
        var effect=blinded[index];
        blinded.RemoveAt(index);
        var p=effect.Target;
        if (p)
        {
            try { StopBlindFire(p); }
            catch (Exception ex) { WarnBlind(effect,ex); }
            try
            {
                if (p.MovementContext!=null && p.CurrentManagedState!=null)
                {
                    if (p.IsSprintEnabled) p.EnableSprint(false);
                    p.Move(Vector2.zero);
                    p.CharacterController?.SetSteerDirection(Vector3.zero);
                    if (effect.PreviousSpeed.HasValue) p.ChangeSpeed(effect.PreviousSpeed.Value-p.Speed);
                }
            }
            catch (Exception ex) { WarnBlind(effect,ex); }
        }
        if (impactLog.Value)
            Logger.LogInfo($"G52 flash AI end role={effect.Role} id={p?.GetInstanceID()} reason={reason} elapsed={Time.time-effect.Start:F2} "+
                $"shots={effect.Shots} skipped={effect.SkippedDecisions} warning={effect.Warned}");
    }

    private void TickBlindBots(float now,bool reset=false)
    {
        for (int i=blinded.Count-1;i>=0;i--)
        {
            var effect=blinded[i];
            var p=effect.Target;
            try
            {
                if (reset) ReleaseBlind(i,"reset");
                else if (now>=effect.Motion.End) ReleaseBlind(i,"expired");
                else if (!p || effect.Bot?.IsDead==true || p.HealthController?.IsAlive==false) ReleaseBlind(i,"removed");
                else if (p.isActiveAndEnabled) DriveBlind(effect,now);
            }
            catch (Exception ex) { WarnBlind(effect,ex); }
        }
    }

    private void DriveBlind(BlindBot effect,float now)
    {
        var p=effect.Target;
        try
        {
            if (p.AIData?.BotOwner is { } bot && bot!=effect.Bot && bot && bot.GetPlayer==p)
            {
                effect.Bot=bot;
                ClearDetection(effect);
            }
            if (p.MovementContext!=null && p.CurrentManagedState!=null && !Stunned(p))
                DriveMovement(effect,now);
        }
        catch (Exception ex) { WarnBlind(effect,ex); }
        try { DriveTrigger(effect,now); }
        catch (Exception ex)
        {
            WarnBlind(effect,ex);
            effect.Automatic=null;
            try { StopBlindFire(p); }
            catch (Exception cleanup) { WarnBlind(effect,cleanup); }
        }
    }

    private static void DriveMovement(BlindBot effect,float now)
    {
        var p=effect.Target;
        var motion=effect.Motion;
        effect.DrivingRotation=true;
        try { p.Rotation=motion.Facing(now); }
        finally { effect.DrivingRotation=false; }
        bool sprint=motion.Sprint(now);
        var travel=motion.Travel(now);
        if (travel!=Vector3.zero && p.Speed<.99f)
        {
            effect.PreviousSpeed ??= p.Speed;
            p.ChangeSpeed(1-p.Speed);
        }
        if (p.IsSprintEnabled!=sprint) p.EnableSprint(sprint);
        p.CharacterController?.SetSteerDirection(travel);
        p.Move(motion.Input(now,p.Rotation.x));
    }

    private void DriveTrigger(BlindBot effect,float now)
    {
        var p=effect.Target;
        effect.Automatic=null;
        if (!blindFireReady || !effect.Motion.Burst(now) || Stunned(p) || p.MovementContext==null ||
            (p.IsAI && p.AIData?.BotOwner?.LookSensor==null) ||
            p.HandsController is not Player.FirearmController { Destroyed:false } hands || hands.CurrentOperation==null ||
            hands.IsInLauncherMode() || hands.IsInReloadOperation() || hands.IsInRemoveOperation() || hands.IsInInteraction() ||
            hands.Weapon is not { } weapon || weapon is RocketLauncher || weapon.IsGrenadeLauncher || weapon.IsFlareGun ||
            (weapon.ChamberAmmoCount<=0 && weapon.GetCurrentMagazineCount()<=0))
        {
            StopBlindFire(p);
            return;
        }
        if (hands.IsAiming) hands.SetAim(false);
        bool continuous=effect.Motion.Reaction!=FlashReaction.Sweep;
        if (continuous && blindAutoReady && weapon.FireMode?.AvailableEFireModes is { } modes && Array.IndexOf(modes,Weapon.EFireMode.fullauto)>=0)
            effect.Automatic=weapon;
        bool automatic=BlindFireMode(weapon)==Weapon.EFireMode.fullauto;
        if (hands.IsTriggerPressed)
        {
            if (!automatic) hands.SetTriggerPressed(false);
            return;
        }
        // A press inside FireOperation queues a second shot that outlives the flash.
        if (now<effect.NextPress || hands.CurrentOperation is not Player.FirearmController.Idling) return;
        effect.DrivingTrigger=true;
        try { hands.SetTriggerPressed(true); }
        finally { effect.DrivingTrigger=false; }
        if (!automatic && hands.CurrentOperation is Player.FirearmController.FireOperationBase)
            effect.NextPress=now+60f/weapon.SingleFireRate;
    }
}
