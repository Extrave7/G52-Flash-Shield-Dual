using BepInEx.Configuration;
using EFT;
using UnityEngine;

namespace FlashShield.Plugin;

public sealed partial class Plugin
{
    private const string Ready = "holding G52";
    private ConfigEntry<bool> preview = null!, diagnosis = null!;
    private ConfigEntry<float> localGain = null!;
    private ConfigEntry<int> stepDelayMs = null!;
    private AudioSource? previewSource;
    private Player? localPlayer;
    private double searchAfter, reportAfter;
    private int nativeEvents, nativeScheduled, previewIndex;
    private float LocalVolume => volume.Value * localGain.Value;

    private void BindLocalAudio(string section)
    {
        stepDelayMs = Config.BindSetting(section, "脚步后摇晃声延迟（毫秒）", StepDelay.DefaultMs, new ConfigDescription(
            $"本地和远端仅跟随游戏原生脚步，每步独立延迟一次。默认 {StepDelay.DefaultMs} 毫秒，0 为同步。调整仅影响后续脚步。停步保留末步，收盾即停。",
            new AcceptableValueRange<int>(0, StepDelay.MaxMs)));
        localGain = Config.BindSetting(section, "本地增益", 2f, new ConfigDescription(
            "仅放大本人移动和试听声音，1 为原音量，过高可能失真。", new AcceptableValueRange<float>(0, 4)));
        // Do not bind the old 本地距离兜底 key: even a persisted true cannot synthesize steps.
        diagnosis = Config.BindSetting(section, "音效诊断", false, "每 3 秒在 BepInEx 日志输出本地条件、脚步事件及排程计数。");
        preview = Config.BindSetting(section, "试听一次", false, "勾选后立即复位，单独试听一段本地移动声。无需装备，不影响其他玩家。使用音量和本地增益。");
        preview.Value = false; // Never auto-play a persisted request on launch.
        AudioSettings.OnAudioConfigurationChanged += OnOutputChanged;
    }

    private void PreviewOnce()
    {
        preview.Value = false;
        EnsureMovementAudio(true);
        if (bank == null || LocalVolume <= 0)
        {
            Logger.LogWarning($"G52 preview unavailable: WAV={clips.Count}, localVolume={LocalVolume:F2}");
            return;
        }
        foreach (var gait in new[] { Gait.Run, Gait.Walk, Gait.Sprint, Gait.Sneak })
        {
            var names = bank.Clips(gait);
            if (names.Count == 0) continue;
            var name = names[previewIndex++ % names.Count];
            if (!clips.TryGetValue(name, out var clip) || !clip) continue;
            if (previewSource == null)
            {
                previewSource = gameObject.AddComponent<AudioSource>();
                previewSource.playOnAwake = false;
            }
            previewSource.Stop();
            ConfigureLocalSource(previewSource, true);
            var gain = MovementBank.Gain(gait) * LocalVolume;
            previewSource.PlayOneShot(clip, gain);
            BeginMeter(previewSource);
            Logger.LogInfo($"G52 preview: {name}, gain={gain:F2}, Listener={AudioListener.volume:F2}");
            return;
        }
        Logger.LogWarning("G52 preview unavailable: no valid clips");
    }

    private string LocalGate(Player player)
    {
        if (bank == null) return "WAV bank missing";
        if (!sound.Value || !(LocalVolume > 0)) return "disabled or muted";
        if (!IsDedicated(player.HandsController?.Item)) return "G52 stowed";
        var health = player.HealthController;
        if (health == null && !(player is HideoutPlayer)) return "health unavailable";
        if (health != null && !health.IsAlive) return "dead";
        if (player.MovementContext == null) return "movement unavailable";
        if (player.Pose == EPlayerPose.Prone) return "prone";
        return Ready;
    }

    private static Gait GetGait(Player player, bool sprint)
    {
        if (sprint) return Gait.Sprint;
        var speed = player.MovementContext.ClampedSpeed;
        return player.Pose == EPlayerPose.Duck || speed <= .25f ? Gait.Sneak : speed < .8f ? Gait.Walk : Gait.Run;
    }

    private void ResetLocalAudio()
    {
        localPlayer = null;
        searchAfter = reportAfter = 0;
        nativeEvents = nativeScheduled = 0;
    }

    private static bool IsLocal(Player player) => player is HideoutPlayer || player.IsYourPlayer;

    private Player? FindLocal(double now)
    {
        if (localPlayer != null && localPlayer.isActiveAndEnabled && IsLocal(localPlayer)) return localPlayer;
        localPlayer = null;
        if (now < searchAfter) return null;
        searchAfter = now + 2;
        // Hideout registration and its first native step may both be late.
        foreach (var candidate in UnityEngine.Object.FindObjectsByType<Player>(FindObjectsSortMode.None))
            if (candidate && candidate.isActiveAndEnabled && IsLocal(candidate)) return localPlayer = candidate;
        return null;
    }

    private void UpdateLocalAudio()
    {
        EnsureMovementAudio(false);
        ReadMeter();
        var now = Time.unscaledTimeAsDouble;
        if (!diagnosis.Value || now < reportAfter) return;
        reportAfter = now + 3;
        var player = localPlayer;
        var gate = player == null ? "no local player" : LocalGate(player);
        Logger.LogInfo($"G52 audio player={player?.GetType().Name ?? "-"} state={gate} native steps only " +
            $"callbacks={nativeEvents} scheduled={nativeScheduled} delay={stepDelayMs.Value}ms " +
            $"WAV={clips.Count} localVolume={LocalVolume:F2} Listener={AudioListener.volume:F2} paused={AudioListener.pause}");
    }
}
