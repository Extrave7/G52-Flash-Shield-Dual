using System;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using EFT;
using EFT.Ballistics;
using HarmonyLib;
using UnityEngine;
using Vec = System.Numerics.Vector3;

namespace FlashShield.Plugin;

public sealed partial class Plugin
{
    private ConfigEntry<bool> frontShield = null!, rearShield = null!, impactLog = null!;
    private bool fikaInstalled;
    private readonly (int owner, ShotId id, double expiry, MaterialType material)[] recent = new (int, ShotId, double, MaterialType)[32];
    private int cursor;

    private void ForgetImpacts()
    {
        Array.Clear(recent, 0, recent.Length);
        cursor = 0;
        try { ClearFeedback(dispose: instance == null); }
        catch (Exception ex) { WarnOnce(ex); }
    }

    private void InstallProtection()
    {
        const string section = "G52 单人联调";
        frontShield = Config.BindSetting(section, "手持盾面判定", true, "单人及 Fika 战局手持判定。" );
        rearShield = Config.BindSetting(section, "背负盾面判定", true, "收盾完成后按背部模型判定胸腹和手臂。");
        impactLog = Config.BindSetting(section, "命中日志", false, "记录盾身或观察窗、局部坐标和持盾者。" );
        fikaInstalled = Chainloader.PluginInfos.ContainsKey("com.fika.core");
        void Hook(Type t,string methodName=nameof(Player.ApplyShot))
        {
            var method = AccessTools.DeclaredMethod(t, methodName, new[] {typeof(DamageInfo), typeof(EBodyPart),
                typeof(EBodyPartColliderType), typeof(EArmorPlateCollider), typeof(ShotId)});
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(Plugin), nameof(Intercept)) { priority = Priority.Last });
            Logger.LogInfo("G52 shield attached: " + t.FullName);
        }
        try
        {
            Hook(typeof(Player));
            if (fikaInstalled)
            {
                Hook(AccessTools.TypeByName("Fika.Core.Main.Players.FikaPlayer") ?? throw new TypeLoadException("FikaPlayer"));
                var observed=AccessTools.TypeByName("Fika.Core.Main.Players.ObservedPlayer") ?? throw new TypeLoadException("ObservedPlayer");
                Hook(observed);
                Hook(observed,"ApplyClientShot");
            }
        }
        catch (Exception ex) { Logger.LogError("G52 shield not fully installed: " + ex); }
        try { InstallFeedback(); }
        catch (Exception ex) { Logger.LogWarning("G52 impact feedback unavailable: " + ex); }
    }

    private static bool Intercept(Player __instance, DamageInfo __0, EBodyPart __1, ShotId __4, ref PlayerHitInfo __result)
    {
        var self = instance;
        if (self == null || (!self.frontShield.Value && !self.rearShield.Value) || __0.DamageType != EDamageType.Bullet || !__instance || __instance.IsAI) return true;
        try { return self.PassThrough(__instance, __0, __1, __4, ref __result); }
        catch (Exception ex) { self.WarnOnce(ex); return true; }
    }

    private bool PassThrough(Player player, DamageInfo hit, EBodyPart body, ShotId shot, ref PlayerHitInfo result)
    {
        if (visuals == null || player is HideoutPlayer || player.HealthController?.IsAlive != true ||
            hit.Player == null) return true;
        bool multiplayer=detach!=null && !FikaBridge.Solo();
        if (!multiplayer && (!player.IsYourPlayer || !hit.Player.IsAI)) return true;
        if (multiplayer && !FikaBridge.AcceptShot(player,hit)) return true;
        int owner = player.GetInstanceID();
        double now = Time.unscaledTimeAsDouble;
        bool track = !shot.Equals(default(ShotId)) && !shot.Equals(ShotId.EMPTY_SHOT_ID);
        if (track)
            foreach (var seen in recent)
                if (seen.owner == owner && seen.expiry > now && seen.id.Equals(shot))
                {
                    result = Blocked(player, seen.material);
                    return false;
                }
        var item = Equipped(player);
        var hands = player.HandsController;
        if (item == null) return true;
        bool onBack = !hands || hands.Destroyed || !ReferenceEquals(hands.Item, item);
        if (onBack ? !rearShield.Value : !frontShield.Value) return true;
        var region = body switch
        {
            EBodyPart.Head => Region.Head, EBodyPart.Chest => Region.Chest, EBodyPart.Stomach => Region.Stomach,
            EBodyPart.LeftArm or EBodyPart.RightArm => Region.Arm, _ => Region.Unknown
        };
        if (region == Region.Unknown) return true;
        var shield = visuals.ActiveShield(player, item, onBack);
        if (!shield) return true;
        var dir = -hit.Direction.normalized;
        float length = Vector3.Dot(hit.MasterOrigin - hit.HitPoint, dir);
        static Vec Local(Vector3 x) => new Vec(x.x,x.y,x.z);
        var contact = shield!.InverseTransformPoint(hit.HitPoint);
        var reverse = shield.InverseTransformDirection(dir);
        if (!onBack) RemoveImpactPose(player, shield, ref contact, ref reverse);
        var surface = ShieldMesh.Trace(Local(contact), Local(reverse), length, out var point);
        if (!G52.Covers(onBack ? Carry.Back : hands.IsAiming ? Carry.Aim : Carry.Guard, region, surface != Surface.Miss)) return true;
        var material = surface == Surface.Glass ? MaterialType.GlassVisor : MaterialType.MetalThick;
        var response = Blocked(player, material);
        result = response;
        if (track) recent[cursor++ & 31] = (owner, shot, now + .5, material);
        try
        {
            if (track || !anonymous.Seen(Time.frameCount, hit.FireIndex, hit.Player, hit.MasterOrigin, hit.Direction))
            {
                var localPoint=new Vector3(point.X,point.Y,point.Z);
                if (multiplayer)
                {
                    try { FikaBridge.Impact(player,item.Id.ToString(),localPoint,onBack,surface==Surface.Glass); }
                    catch (Exception ex) { WarnOnce(ex); }
                }
                ShieldFeedback(player,item,shield,localPoint,onBack,surface==Surface.Glass,track);
                if (impactLog.Value) Logger.LogInfo($"G52 {surface} back={onBack} local={player.IsYourPlayer} point={localPoint}");
            }
        }
        catch (Exception ex) { WarnOnce(ex); }
        return false;
    }

    private void ShieldFeedback(Player p,EFT.InventoryLogic.Item item,Transform shield,Vector3 point,bool back,bool glass,bool tracked)
    {
        if (glass)
        {
            try { visuals?.MarkGlass(shield,item,point.x,point.y); }
            catch (Exception ex) { WarnOnce(ex); }
        }
        var location=shield.TransformPoint(point);
        if (p.IsYourPlayer) PresentImpact(p,tracked,Time.unscaledTimeAsDouble,point.x,point.y,back,location);
        else if (feedbackReady) PlayImpact(Time.unscaledTimeAsDouble,0,false,location,false,p.GetInstanceID());
    }

    internal void NetworkImpact(Player p,string id,Vector3 point,bool back,bool glass)
    {
        var item=Equipped(p);
        if (item==null || item.Id.ToString()!=id) return;
        var shield=visuals?.ActiveShield(p,item,back);
        if (shield) ShieldFeedback(p,item,shield!,point,back,glass,true);
        else if (p.IsYourPlayer)
        {
            // A confirmed event may arrive during a switch or a camera transition.
            PresentImpact(p,true,Time.unscaledTimeAsDouble,point.x,point.y,back,p.Transform.position);
        }
        if (impactLog.Value) Logger.LogInfo($"G52 network impact local={p.IsYourPlayer} glass={glass} back={back} model={shield!=null}");
    }

    private static PlayerHitInfo Blocked(Player player, MaterialType material) =>
        new() { Penetrated = false, Material = material, PoV = player.PointOfView };
}
