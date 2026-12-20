using System;
using System.Collections.Generic;
using System.IO;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace FlashShield.Plugin;

public sealed partial class Plugin
{
    private readonly List<ImpactSound> indoorShots=new(), outdoorShots=new(), swings=new(), hits=new();
    private AudioSource? swingSource, hitSource;
    private int lastIndoor=-1,lastOutdoor=-1,lastSwing=-1,lastHit=-1;
    [ThreadStatic] private static WeaponSoundPlayer? shotScope;

    private void InstallActionAudio()
    {
        string folder=Path.Combine(Path.GetDirectoryName(Info.Location)!,"Audio","Actions");
        void Load(List<ImpactSound> group,string name,bool shot=false)
        {
            try
            {
                var path=Path.Combine(folder,name+".wav");
                var clip=new ImpactSound(path,shot ? ActionPcm.Shot(path) : new ImpactPcm(ActionPcm.Decode(path)));
                clip.Ready(readback);
                group.Add(clip);
            }
            catch (Exception ex) { Logger.LogWarning("G52 audio "+name+": "+ex.Message); }
        }
        for (int id=1;id<=3;id++)
        {
            // Public archives have ASCII paths. Also accept the original RC5 room mixes.
            Load(indoorShots,File.Exists(Path.Combine(folder,"Indoor"+id+".wav")) ? "Indoor"+id : "室内"+id,true);
            Load(outdoorShots,File.Exists(Path.Combine(folder,"Outdoor"+id+".wav")) ? "Outdoor"+id : "室外"+id,true);
        }
        foreach (var id in new[]{"01","02"})
        {
            Load(triggers,ActionPcm.Trigger+id);
            Load(bursts,ActionPcm.Burst+id);
        }
        Load(charging,ActionPcm.Charge);
        Load(readySounds,ActionPcm.Ready);
        for (int i=1;i<=3;i++)
        {
            Load(swings,ActionPcm.Melee+"Missed_0"+i);
            Load(hits,ActionPcm.Melee+"BodyFlesh_0"+i);
        }
        Logger.LogInfo($"G52 {Version} audio: indoor={indoorShots.Count} outdoor={outdoorShots.Count} swing={swings.Count} body={hits.Count} flash={triggers.Count}/{bursts.Count}/{charging.Count}/{readySounds.Count}");
        if (indoorShots.Count+outdoorShots.Count==0) return;
        harmony.Patch(AccessTools.DeclaredMethod(typeof(WeaponSoundPlayer),"FireBullet"),
            prefix:new HarmonyMethod(typeof(Plugin),nameof(EnterShot)),
            finalizer:new HarmonyMethod(typeof(Plugin),nameof(LeaveShot)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(SoundBank),"PickClipsByDistance"),
            postfix:new HarmonyMethod(typeof(Plugin),nameof(ReplaceShot)));
    }

    // Limit the replacement to the local dedicated controller's own sound bank.
    private static void EnterShot(WeaponSoundPlayer __instance,out WeaponSoundPlayer? __state)
    {
        __state=shotScope;
        shotScope=null;
        var self=instance;
        if (self==null || !self.isActiveAndEnabled) return;
        try
        {
            var p=self.bashWorld?.MainPlayer ?? self.localPlayer;
            if (p && p!.HandsController is Player.FirearmController fc && !fc.Destroyed &&
                IsDedicated(fc.Item) && fc.WeaponSoundPlayer==__instance) shotScope=__instance;
        }
        catch (Exception ex) { self.WarnOnce(ex); }
    }
    private static void LeaveShot(WeaponSoundPlayer? __state) => shotScope=__state;
    private static void ReplaceShot(SoundBank __instance,ref AudioClip __0,ref AudioClip __1,ref float __2,int __3)
    {
        var source=shotScope;
        var self=instance;
        if (!source || self==null || (__instance!=source!.Body && __instance!=source.Doublet &&
            __instance!=source.BodySilenced && __instance!=source.DoubletSilenced)) return;
        try
        {
            var environment=(EnvironmentType)__3;
            var clip=environment==EnvironmentType.Indoor
                ? self.PickAction(self.indoorShots,ref self.lastIndoor)
                : self.PickAction(self.outdoorShots,ref self.lastOutdoor);
            if (!clip) return;
            __0=clip!;
            __1=null!;
            __2=1;
            if (self.diagnosis.Value) self.Logger.LogInfo($"G52 USP45 replacement: {clip!.name} environment={environment}");
        }
        catch (Exception ex) { self.WarnOnce(ex); }
    }

    private AudioClip? PickAction(List<ImpactSound> group,ref int previous)
    {
        if (group.Count==0) return null;
        int index=impactRandom.Next(group.Count);
        if (index==previous) index=(index+1)%group.Count;
        previous=index;
        return group[index].Ready(readback);
    }
    internal void PlayBash(bool hit)
    {
        try
        {
            var clip=hit ? PickAction(hits,ref lastHit) : PickAction(swings,ref lastSwing);
            if (!clip) return;
            ref var source=ref (hit ? ref hitSource : ref swingSource);
            if (!source) source=gameObject.AddComponent<AudioSource>();
            source!.playOnAwake=false;
            ConfigureLocalSource(source,true);
            source.ignoreListenerPause=false;
            source.volume=hit ? .95f : .68f;
            source.clip=clip;
            source.Play();
        }
        catch (Exception ex) { WarnOnce(ex); }
    }
    private void ReleaseActions()
    {
        if (swingSource) swingSource!.Stop();
        if (hitSource) hitSource!.Stop();
        foreach (var clip in indoorShots) clip.Release();
        foreach (var clip in outdoorShots) clip.Release();
        ReleaseFlashAudio();
        foreach (var clip in swings) clip.Release();
        foreach (var clip in hits) clip.Release();
    }
}
