using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using CommonAssets.Scripts.Audio;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace FlashShield.Plugin;

[BepInPlugin(Guid, "G52 Flash Shield Dual", Version)]
[BepInDependency(PoseConfig.ShieldId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(PoseConfig.PistolId, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency("com.fika.core", BepInDependency.DependencyFlags.SoftDependency)]
public sealed partial class Plugin : BaseUnityPlugin
{
    internal const string Guid = "com.extrave.flashshield";
    internal const string Version = "0.7.0";
    private static Plugin? instance;
    private readonly Harmony harmony = new Harmony(Guid);
    private readonly Dictionary<string, AudioClip> clips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Player, Voice> voices = new();
    private readonly List<Player> expired = new();
    private ConfigEntry<bool> sound = null!, remote = null!;
    private ConfigEntry<float> volume = null!;
    private MovementBank? bank;
    private Action? detach;
    private int pendingReset;
    private bool warned, warnedVisuals;
    private ShieldVisuals? visuals;
    private static readonly MongoID templateId = G52.TemplateId;
    internal static bool IsDedicated(Item? item) => item != null && item.TemplateId == templateId;
    internal static bool IsG52(Item? item) => IsDedicated(item);

    internal static Item? Equipped(Player player)
    {
        var equipment = player.InventoryController?.Inventory?.Equipment ?? player.PlayerBody?.Equipment;
        var first = equipment?.GetSlot(EquipmentSlot.FirstPrimaryWeapon)?.ContainedItem;
        if (IsG52(first)) return first;
        var second = equipment?.GetSlot(EquipmentSlot.SecondPrimaryWeapon)?.ContainedItem;
        return IsG52(second) ? second : null;
    }

    private void Awake()
    {
        instance = this;
        // BepInEx rewrites the file on the very first Bind; preserve the unmodified legacy file first.
        try { PoseConfig.BackupLegacy(Config.ConfigFilePath); }
        catch (Exception ex) { Logger.LogWarning("G52 pose backup unavailable; retaining legacy entries: " + ex.Message); }
        SettingsLanguage.Initialize(Config);
        const string section = "G52 移动音效";
        sound = Config.BindSetting(section, "持盾摇晃声", true, "仅在手持 G52 时叠加音效，不替换游戏脚步声。");
        remote = Config.BindSetting(section, "远端玩家", true, "为其他人类玩家播放跟随角色的空间音效。");
        volume = Config.BindSetting(section, "音量", 0.65f, new ConfigDescription("本机播放音量。", new AcceptableValueRange<float>(0, 1)));
        BindLocalAudio(section);
        if (Chainloader.PluginInfos.ContainsKey("com.fika.core"))
        {
            try { detach = FikaBridge.Attach(() => Interlocked.Exchange(ref pendingReset, 1)); }
            catch (Exception e) { Logger.LogWarning("Fika lifecycle unavailable: " + e); }
        }
        try { ShieldSelection.Install(harmony, Logger); }
        catch (Exception ex) { Logger.LogError("G52 selection failed: " + ex); }
        try { ShieldStance.Install(harmony, Logger); }
        catch (Exception ex) { Logger.LogWarning("G52 stance unavailable: " + ex); }
        try { ShieldActions.Install(harmony, Logger); }
        catch (Exception ex) { Logger.LogError("G52 actions unavailable: " + ex); }
        InstallProtection();
        try { InstallActionAudio(); }
        catch (Exception ex) { Logger.LogWarning("G52 action audio: "+ex); }
        try { InstallBash(); }
        catch (Exception ex) { Logger.LogError("G52 shield bash unavailable: " + ex); }
        try { InstallBlindHooks(); }
        catch (Exception ex) { Logger.LogError("G52 flash AI unavailable: "+ex); }
        TryPatch(typeof(Slot), nameof(Slot.CheckCompatibility), nameof(Compatibility));
        try { LoadAudio(); }
        catch (Exception e) { Logger.LogWarning("G52 audio unavailable: " + e); }
        if (clips.Count != 0)
        {
            bank = new MovementBank(clips.Keys);
            TryPatch(typeof(Player), nameof(Player.PlayStepSound), nameof(Step));
            TryPatch(typeof(Player), nameof(Player.UpdateStepSourceRolloff), nameof(Sprint));
        }
        Logger.LogInfo($"G52 {Version}: {clips.Count}/75 WAV; Fika lifecycle={detach != null}");
        try { visuals = new ShieldVisuals(Logger, Config, Path.GetDirectoryName(Info.Location)!); }
        catch (Exception ex) { Logger.LogWarning("G52 visuals unavailable: " + ex); }
        if (visuals != null)
        {
            ItemViews.Install(harmony, Logger, visuals.PreviewModel);
            try { DisplayViews.Install(harmony, Logger, visuals.PreviewModel); }
            catch (Exception ex) { Logger.LogWarning("G52 display unavailable: " + ex); }
            try { visuals.Attach(harmony); }
            catch (Exception ex) { Logger.LogWarning("G52 arm IK unavailable: " + ex); }
        }
    }

    private void TryPatch(Type type, string method, string handler)
    {
        try
        {
            harmony.Patch(AccessTools.DeclaredMethod(type, method), postfix: new HarmonyMethod(typeof(Plugin), handler));
            Logger.LogInfo("G52 attached: " + type.Name + "." + method);
        }
        catch (Exception ex) { Logger.LogError($"G52 failed to patch {method}: {ex}"); }
    }

    private void LoadAudio()
    {
        var path = Path.Combine(Path.GetDirectoryName(Info.Location)!, "Audio");
        var available = new MovementBank(Directory.GetFiles(path, "*.wav", SearchOption.TopDirectoryOnly));
        foreach (var gait in new[] { Gait.Sneak, Gait.Walk, Gait.Run, Gait.Sprint })
        foreach (var name in available.Clips(gait))
        {
            AudioClip? clip = null;
            try
            {
                var data = CacheMovementPcm(path, name);
                clip = AudioClip.Create(name, data.Length, 1, 48000, false);
                if (!clip || !clip.SetData(data, 0)) throw new InvalidDataException("AudioClip.SetData failed");
                clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
                clips.Add(name, clip);
            }
            catch (Exception ex)
            {
                if (clip) Destroy(clip);
                Logger.LogWarning($"Skipped {name}: {ex.Message}");
            }
        }
        if (clips.Count != 75) Logger.LogWarning("Expected 75 flat WAV files at " + path);
    }

    // PlayStepSound uses Run/Duck only. In EFT 4.1.6 CG_Sprint.MoveNext and
    // FikaPlayer.TickSprintState call (Sprint, false) once just before the bank
    // plays, as does DefaultPlay for a short sprint's final step. Setup uses Run.
    private static void Step(Player __instance, bool __runOriginal)
    {
        if (__runOriginal) instance?.Footfall(__instance, false);
    }
    private static void Sprint(Player __instance, EAudioMovementState __0, bool __1, bool __runOriginal)
    {
        if (__runOriginal && __0 == EAudioMovementState.Sprint && !__1) instance?.Footfall(__instance, true);
    }

    private bool CanPlay(Player player)
    {
        if (!isActiveAndEnabled || !player || !player.isActiveAndEnabled || !player.HandsController ||
            player.HandsController.Destroyed || player.MovementContext == null || player.Pose == EPlayerPose.Prone ||
            Time.timeScale <= 0 || AudioListener.pause || Volatile.Read(ref pendingReset) != 0 ||
            Volatile.Read(ref audioInvalidated) != 0) return false;
        if (IsLocal(player)) return LocalGate(player) == Ready;
        return sound.Value && volume.Value > 0 && remote.Value && !player.IsAI &&
            player.HealthController?.IsAlive == true && IsDedicated(player.HandsController.Item);
    }

    private void Footfall(Player player, bool sprint)
    {
        try
        {
            if (bank == null || !player) return;
            double now = AudioSettings.dspTime;
            var local = IsLocal(player);
            if (local)
            {
                localPlayer = player;
                ++nativeEvents;
            }
            if (!CanPlay(player))
            {
                StopVoice(player);
                return;
            }
            var voice = GetVoice(player);
            var gait = GetGait(player, sprint);
            var source = voice.Schedule(bank.Clips(gait), clips, now, stepDelayMs.Value,
                MovementBank.Gain(gait) * (local ? LocalVolume : volume.Value), local);
            if (!local || !source) return;
            ++nativeScheduled;
            if (diagnosis.Value && Time.unscaledTimeAsDouble >= meterUntil + 2.5)
                BeginMeter(source!, stepDelayMs.Value / 1000d);
        }
        catch (Exception e) { WarnOnce(e); }
    }

    private void LateUpdate()
    {
        bool reset = Interlocked.Exchange(ref pendingReset, 0) != 0;
        if (reset) { ResetLocalAudio(); ShieldSelection.Reset(); ForgetImpacts(); visuals?.ClearMarks(); }
        else ShieldSelection.Tick();
        // Shared discovery also runs with movement audio disabled, for standalone hideout views.
        try { if (!reset) FindLocal(Time.unscaledTimeAsDouble); }
        catch (Exception ex) { WarnOnce(ex); }
        try { DisplayViews.Tick(); }
        catch (Exception ex) { WarnOnce(ex); }
        try { TickBash(reset); }
        catch (Exception ex) { ResetBash(); WarnOnce(ex); }
        try { visuals?.LateUpdate(localPlayer); }
        catch (Exception ex)
        {
            if (!warnedVisuals) Logger.LogWarning("G52 visuals update: " + ex);
            warnedVisuals = true;
        }
        // Resolve the emitter once, after this frame's model pose and before rendering.
        try { if (!reset && Time.timeScale>0) TickFlash(); }
        catch (Exception ex) { flash.Interrupt(); Logger.LogWarning("G52 flash: "+ex); }
        try { if (preview.Value) PreviewOnce(); }
        catch (Exception e) { Logger.LogWarning("G52 preview: " + e); }
        try { if (!reset) UpdateLocalAudio(); }
        catch (Exception e) { WarnOnce(e); }
        if (voices.Count == 0) return;
        expired.Clear();
        foreach (var pair in voices)
        {
            try
            {
                // Standing still is valid: do not cancel the last delayed footfall.
                if (!reset && CanPlay(pair.Key) && pair.Value.Matches(pair.Key)) continue;
            }
            catch (Exception e) { WarnOnce(e); }
            expired.Add(pair.Key);
        }
        foreach (var player in expired) StopVoice(player);
        expired.Clear();
    }

    private static void Compatibility(Slot __instance, Item __0, ref bool __result)
    {
        if (!__result || __0 == null) return; // Never bypass another mod's denial.
        try { if (!SlotPolicy.Allows(__instance, __0)) __result = false; }
        catch (Exception e) { instance?.WarnOnce(e); }
    }

    private void WarnOnce(Exception error)
    {
        if (warned) return;
        warned = true;
        Logger.LogWarning("G52 adapter: " + error);
    }

    private void OnDestroy()
    {
        instance = null;
        ReleaseActions();
        ResetBash();
        foreach (var effect in flashEffects) effect.Dispose();
        flashEffects.Clear();
        ShieldSelection.Reset();
        ForgetImpacts();
        UnbindLocalAudio();
        try { ItemViews.Dispose(); }
        catch (Exception ex) { Logger.LogWarning("G52 preview disposal: " + ex); }
        try { DisplayViews.Dispose(); }
        catch (Exception ex) { Logger.LogWarning("G52 display disposal: " + ex); }
        try { visuals?.Dispose(); }
        catch (Exception ex) { Logger.LogWarning("G52 visuals disposal: " + ex); }
        visuals = null;
        if (previewSource) Destroy(previewSource);
        detach?.Invoke();
        harmony.UnpatchSelf();
        StopMovementAudio();
        foreach (var clip in clips.Values) if (clip) Destroy(clip);
        clips.Clear();
    }

    private void StopMovementAudio()
    {
        foreach (var voice in voices.Values) voice.Dispose();
        voices.Clear();
    }

    private void StopVoice(Player player)
    {
        if (!voices.TryGetValue(player, out var voice)) return;
        voice.Dispose();
        voices.Remove(player);
    }

    private Voice GetVoice(Player player)
    {
        if (voices.TryGetValue(player, out var voice))
        {
            if (voice.Matches(player)) return voice;
            StopVoice(player);
        }
        return voices[player] = new Voice(player);
    }

    private sealed class Voice : IDisposable
    {
        private readonly StepDelay delay = new();
        private readonly List<AudioSource> sources = new(4);
        private readonly GameObject node;
        private readonly Player.AbstractHandsController hands;
        private readonly Item? shield;
        private readonly System.Random random;
        private string? previous;

        private static Item? HeldItem(Player player) => IsDedicated(player.HandsController.Item)
            ? player.HandsController.Item : Equipped(player);

        internal Voice(Player player)
        {
            hands = player.HandsController;
            shield = HeldItem(player);
            random = new System.Random(player.GetInstanceID());
            node = new GameObject("G52.Movement");
            node.transform.SetParent(((Component)player).transform, false);
            node.transform.localPosition = Vector3.up;
        }

        internal bool Matches(Player player) => node && ReferenceEquals(hands, player.HandsController) &&
            ReferenceEquals(shield, HeldItem(player));

        internal AudioSource? Schedule(IReadOnlyList<string> names, IReadOnlyDictionary<string, AudioClip> cache,
            double now, int ms, float gain, bool local)
        {
            if (names.Count == 0) return null;
            // The legacy actor plays immediately and rejects steps within 140 ms.
            // Pick once here instead, preserving its no-consecutive-repeat policy.
            int index = random.Next(names.Count);
            if (names.Count > 1 && names[index] == previous)
                index = (index + random.Next(1, names.Count)) % names.Count;
            var name = names[index];
            if (!cache.TryGetValue(name, out var clip) || !clip ||
                !delay.TrySchedule(Time.frameCount, now, ms, clip.length, out var step)) return null;
            if (step.Channel == sources.Count)
            {
                var channel = node.AddComponent<AudioSource>();
                channel.playOnAwake = channel.loop = false;
                channel.spatialBlend = local ? 0 : 1;
                channel.dopplerLevel = 0;
                channel.minDistance = 1.5f;
                channel.maxDistance = 22;
                channel.rolloffMode = AudioRolloffMode.Linear;
                sources.Add(channel);
            }
            var source = sources[step.Channel];
            if (local) ConfigureLocalSource(source, false);
            source.clip = clip;
            source.volume = gain;
            if (ms == 0) source.Play();
            else source.PlayScheduled(step.Start);
            previous = name;
            return source;
        }

        public void Dispose()
        {
            foreach (var source in sources) if (source) source.Stop(); // Includes future DSP starts.
            if (node) Destroy(node);
        }
    }
}
