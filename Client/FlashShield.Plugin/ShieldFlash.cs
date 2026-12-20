using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.InputSystem;
using EFT.InventoryLogic;
using UnityEngine;

namespace FlashShield.Plugin;

internal sealed partial class ShieldVisuals
{
    internal bool FlashReady(Player player,Item item) => BashPanel(player,item) &&
        FlashClock.CanFlash(player.HandsController.IsAiming,rigs[player].Motion.Curve.Aim);

    internal Transform? FlashAnchor(Player player) => rigs.TryGetValue(player,out var rig) &&
        rig.View!=View.Back && rig.Healthy && !rig.Motion.Exiting ? rig.Shield : null;
}

public sealed partial class Plugin
{
    private readonly FlashClock flash=new();
    private readonly List<ImpactSound> triggers=new(), bursts=new(), charging=new(), readySounds=new();
    private int lastTrigger=-1, lastBurst=-1;
    private AudioSource? flashVoice;
    private readonly List<FlashBurst> flashEffects=new();
    private Player? flashOwner;
    private Item? flashItem;

    // Consume the current primary command even during cooldown. Every other primary
    // is still a normal switch.
    private bool ShieldSlot(Player p,ECommand command)
    {
        if (!IsLocal(p) || p.IsInventoryOpened || p.HandsController is not { Destroyed:false } hands ||
            hands.IsInventoryOpen() || !Application.isFocused || AudioListener.pause) return false;
        var item=Equipped(p);
        if (item==null) return false;
        if (command==ECommand.SelectSecondaryWeapon) return false;
        var slot=command==ECommand.SelectFirstPrimaryWeapon ? EquipmentSlot.FirstPrimaryWeapon : EquipmentSlot.SecondPrimaryWeapon;
        var equipment=p.InventoryController?.Inventory?.Equipment ?? p.PlayerBody?.Equipment;
        if (!ReferenceEquals(equipment?.GetSlot(slot)?.ContainedItem,item) ||
            !(IsDedicated(item) && ReferenceEquals(hands.Item,item))) return false;
        if (!FlashAllowed(p,item) || !flash.Trigger(Time.time)) return true;
        flashOwner=p;
        flashItem=item;
        FlashCue(triggers,ref lastTrigger,.59f);
        return true;
    }

    private bool FlashAllowed(Player p,Item item) => CanHold(p,item) && !bash.Active && !p.IsSprintEnabled &&
        p.LeftHandController?.InAction!=true && !p.HandsController.IsInInteraction() &&
        !(p.HandsController is Player.FirearmController fc && (fc.IsInReloadOperation() || fc.IsInRemoveOperation())) &&
        visuals!=null && visuals.FlashReady(p,item);

    private float glareUntil,glareStrength;

    private void DrawShieldGlare()
    {
        float left=glareUntil-Time.time;
        if (left<=0 || glareStrength<=0 || Event.current.type!=EventType.Repaint) return;
        var color=GUI.color;
        int depth=GUI.depth;
        try
        {
            GUI.depth=-10;
            GUI.color=new Color(1,1,1,glareStrength*Mathf.SmoothStep(0,1,Mathf.Clamp01(left/1.25f)));
            GUI.DrawTexture(new Rect(0,0,Screen.width,Screen.height),Texture2D.whiteTexture);
        }
        finally { GUI.color=color; GUI.depth=depth; }
    }

    private void ResetFlash()
    {
        flash.Reset();
        flashOwner=null;
        flashItem=null;
        StopFlashAudio();
        foreach (var effect in flashEffects) effect.Stop();
    }

    private void TickFlash()
    {
        float now=Time.time;
        if (now>=glareUntil) glareStrength=0;
        TickBlindBots(now);
        foreach (var effect in flashEffects) effect.Tick(now);
        var p=flashOwner;
        var item=flashItem;
        if (item==null) return;
        if (!p || !p!.isActiveAndEnabled || (p is not HideoutPlayer && p.HealthController?.IsAlive!=true))
        {
            ResetFlash();
            return;
        }
        if (flash.Complete(now))
        {
            int index=-1;
            FlashCue(readySounds,ref index,.61f);
            if (diagnosis.Value) Logger.LogInfo("G52 flash ready");
            flashOwner=null;
            flashItem=null;
            return;
        }
        if (charging.Count>0 && flash.StartCharge(now,charging[0].Length))
        {
            int chargeIndex=-1;
            FlashCue(charging,ref chargeIndex,.33f);
        }
        if (!flash.Recovering && !flash.Pending) return;
        if (!ReferenceEquals(Equipped(p),item) || !FlashAllowed(p,item) ||
            flash.Recovering && flash.Elapsed(now)>=FlashClock.Recovery)
        {
            flash.Interrupt();
            if (!flash.Charging)
            {
                flashOwner=null;
                flashItem=null;
                StopFlashAudio();
            }
            return;
        }
        if (!flash.Pending || flash.Elapsed(now)<0) return;
        var shield=visuals!.ActiveShield(p,item,false);
        var chest=p.PlayerBones.Ribcage?.Original ?? p.PlayerBones.Spine3?.Original;
        if (!shield || !chest || (p is not HideoutPlayer && (!bashWorld || bashWorld!.MainPlayer!=p)))
        {
            ResetFlash();
            return;
        }
        var rotation=shield!.rotation;
        var origin=shield.TransformPoint(FlashBurst.Emitter);
        if (!flash.Emit(now)) return;
        FlashCue(bursts,ref lastBurst,.86f);
        ShowPulse(p,origin,rotation);
        if (impactLog.Value) Logger.LogInfo($"G52 flash burst origin={origin} cone={FlashClock.Cone} range={FlashClock.Range} cooldown={FlashClock.Cooldown}");
        if (p is HideoutPlayer) return;
        if (detach!=null && !FikaBridge.Solo())
        {
            if (FikaBridge.EmitFlash(p,origin-chest!.position,rotation) || FikaBridge.ClientOnly()) return;
        }
        ResolveFlash(bashWorld!,p,origin,rotation,false);
    }

    internal static void ApplyFlashPose(Player p,ref Vector3 position,ref Quaternion rotation)
    {
        var self=instance;
        if (self==null) return;
        float amount;
        if (self.remotePulses.TryGetValue(p,out float start))
        {
            if (Time.time-start>=FlashClock.Recovery || p.HandsController.IsAiming || p.IsSprintEnabled || BashFrame(p)>0)
            {
                self.remotePulses.Remove(p);
                return;
            }
            amount=FlashClock.RecoilAt(Time.time-start);
        }
        else
        {
            if (self.flashOwner!=p || !self.flash.Recovering || self.bash.Active || p.HandsController.IsAiming || p.IsSprintEnabled) return;
            amount=self.flash.Recoil(Time.time);
        }
        position+=rotation*new Vector3(0,.009f,-.048f)*amount;
        rotation*=Quaternion.Euler(-5*amount,0,1.3f*amount);
    }

    // Multiple Fika players may emit during the same frame. Reuse completed effects.
    internal void ShowPulse(Player owner,Vector3 origin,Quaternion rotation)
    {
        try
        {
            if (!IsLocal(owner))
            {
                remotePulses[owner]=Time.time;
                RemoteCue(owner,PickAction(triggers,ref lastTrigger),.35f);
                RemoteCue(owner,PickAction(bursts,ref lastBurst),.72f);
            }
            var effect=flashEffects.Find(candidate=>!candidate.Active);
            if (effect==null)
            {
                var lenses=visuals?.PreviewModel()?.transform.Find("Shield/Lenses")?.GetComponent<MeshFilter>()?.sharedMesh;
                if (!lenses || !lenses!.isReadable || lenses.vertexCount!=96) throw new InvalidOperationException("G52 Lenses mesh");
                effect=new FlashBurst(transform,lenses);
                flashEffects.Add(effect);
            }
            effect.Play(origin,rotation,Time.time,visuals?.FlashAnchor(owner));
        }
        catch (Exception ex) { WarnOnce(ex); }
    }

    // Fika observers only process their own screen. The host resolves each live body once.
    internal void ResolveFlash(GameWorld world,Player owner,Vector3 origin,Quaternion rotation,bool localOnly)
    {
        var head=owner.PlayerBones.Head;
        if (head==null || Physics.Linecast(head.position,origin,LayersMaskController.HighPolyWithTerrainMask |
            (1<<LayersMaskController.DoorLayer),QueryTriggerInteraction.Ignore)) return;
        var forward=rotation*Vector3.forward;
        var candidates=new Dictionary<Player,BotOwner?>();
        void Include(Player? player,BotOwner? controller=null)
        {
            if (!player || player==owner) return;
            if (!candidates.ContainsKey(player!) || controller) candidates[player!]=controller;
        }
        void IncludeActor(IPlayer? actor)
        {
            if (actor is Player player) Include(player);
            else if (actor is BotOwner bot && bot) Include(bot.GetPlayer,bot);
            else if (actor?.AIData is { } ai) Include(ai.BotOwner?.GetPlayer ?? ai.Player,ai.BotOwner);
        }
        Include(world.MainPlayer);
        if (!localOnly)
        {
            // The native bot registry also covers spawners with incomplete AIData.
            try
            {
                if (Singleton<IBotGame>.Instantiated && Singleton<IBotGame>.Instance?.BotsController?.Bots?.BotOwners is { } bots)
                {
                    foreach (var controller in bots)
                        if (controller) Include(controller.GetPlayer,controller);
                }
            }
            catch (Exception ex) { WarnOnce(ex); }
            foreach (var player in world.AllAlivePlayersList) Include(player);
            foreach (var actor in world.RegisteredPlayers)
            {
                try { IncludeActor(actor); }
                catch (Exception ex) { WarnOnce(ex); }
            }
            // Modded spawners can register hitboxes before the living-player list catches up.
            foreach (var hit in Physics.OverlapSphere(origin,FlashClock.Range,LayersMaskController.HitColliderMask,QueryTriggerInteraction.Collide))
            {
                try
                {
                    var actor=hit.GetComponent<BodyPartCollider>()?.Player;
                    if (actor!=null) IncludeActor(actor);
                    else Include(world.GetPlayerByCollider(hit));
                }
                catch (Exception ex) { WarnOnce(ex); }
            }
        }
        foreach (var pair in candidates)
        {
            try { ExposeTarget(pair.Key,pair.Value,pair.Key==world.MainPlayer,origin,forward); }
            catch (Exception ex) { Logger.LogWarning("G52 flash target: "+ex); }
        }
    }

    private static bool HasAIControl(Player target,BotOwner? bot) =>
        !target.IsYourPlayer && (target.IsAI || (bot && bot!.GetPlayer==target));

    private void ExposeTarget(Player target,BotOwner? bot,bool local,Vector3 origin,Vector3 forward)
    {
        if (!target || target.HealthController?.IsAlive==false) return;
        if (!local)
        {
            if (!bot) bot=target.AIData?.BotOwner;
            if (!bot) bot=target.GetComponent<BotOwner>();
            if (bot && bot!.GetPlayer!=target) bot=null;
            if (!HasAIControl(target,bot))
            {
                if (impactLog.Value && target.PlayerBones?.Head is { } head && (head.position-origin).sqrMagnitude<FlashClock.Range*FlashClock.Range)
                    Logger.LogInfo($"G52 flash skip role={target.Profile?.Info?.Settings?.Role} id={target.GetInstanceID()} no AI flag or owner");
                return;
            }
            if (bot?.IsDead==true) return;
        }
        var eyes=target.PlayerBones?.Head ?? bot?.MyHead;
        var body=target.PlayerBones?.BodyTransform;
        var position=eyes?.position ?? target.CameraPosition?.position ??
            (body?.position ?? ((Component)target).transform.position)+Vector3.up*1.55f;
        var delta=position-origin;
        float distance=delta.magnitude;
        if (!(distance>=.001f && distance<FlashClock.Range)) return;
        var direction=delta/distance;
        var look=target.MovementContext!=null ? target.LookDirection : Vector3.zero;
        if (look.sqrMagnitude<.01f) look=body?.forward ?? ((Component)target).transform.forward;
        float cone=Vector3.Dot(forward,direction), gaze=Vector3.Dot(look.normalized,-direction);
        float exposure=FlashClock.Strength(distance,cone,gaze);
        bool blocked=exposure>0 && Physics.Linecast(origin,position,LayersMaskController.GrenadeObstaclesColliderMask |
            (1<<LayersMaskController.DoorLayer),QueryTriggerInteraction.Ignore);
        if (impactLog.Value) Logger.LogInfo($"G52 flash role={target.Profile?.Info?.Settings?.Role} id={target.GetInstanceID()} local={local} distance={distance:F2} cone={cone:F2} gaze={gaze:F2} blocked={blocked} exposure={exposure:F2}");
        if (exposure<=0 || blocked) return;
        const float visualSeconds=3;
        if (local)
        {
            glareUntil=Mathf.Max(glareUntil,Time.time+visualSeconds*exposure);
            glareStrength=Mathf.Max(glareStrength,Mathf.Sqrt(exposure));
        }
        else BlindTarget(target,bot,look);
        // Native afterimage is optional. AI control does not depend on a particular health controller.
        target.ActiveHealthController?.DoBurnEyes(origin,1-distance/FlashClock.Range,exposure,visualSeconds);
    }

    private void FlashCue(List<ImpactSound> clips,ref int previous,float volume)
    {
        try
        {
            var cue=PickAction(clips,ref previous);
            if (!cue) return;
            if (!flashVoice) flashVoice=gameObject.AddComponent<AudioSource>();
            flashVoice!.playOnAwake=false;
            ConfigureLocalSource(flashVoice,true);
            flashVoice.ignoreListenerPause=false;
            flashVoice.PlayOneShot(cue!,volume);
            if (diagnosis.Value) Logger.LogInfo("G52 flash cue: "+cue!.name);
        }
        catch (Exception ex) { WarnOnce(ex); }
    }
    private void StopFlashAudio()
    {
        if (flashVoice) flashVoice!.Stop();
    }
    private void ReleaseFlashAudio()
    {
        StopFlashAudio();
        foreach (var clip in triggers) clip.Release();
        foreach (var clip in bursts) clip.Release();
        foreach (var clip in charging) clip.Release();
        foreach (var clip in readySounds) clip.Release();
    }
}
