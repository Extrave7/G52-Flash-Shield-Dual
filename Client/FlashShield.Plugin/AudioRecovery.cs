using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEngine;

namespace FlashShield.Plugin;

public sealed partial class Plugin
{
    // EFT calls AudioSettings.Reset at startup and around raids. Generated AudioClips can
    // survive as Unity objects but lose their sample data; hideFlags do not prevent that.
    private readonly Dictionary<string, (float[] samples, int peak)> movementPcm = new(StringComparer.OrdinalIgnoreCase);
    private readonly float[] readback = new float[128], meter = new float[1024];
    private int audioInvalidated;
    private double nextProbe, meterUntil;
    private AudioSource? metered;
    private float measuredPeak;
    private bool wasPlaying, wasVirtual;

    private float[] CacheMovementPcm(string folder, string name)
    {
        var samples = Wav.DecodeMovement(Path.Combine(folder, name));
        int peak = 0;
        for (int i = 1; i < samples.Length; ++i)
            if (Math.Abs(samples[i]) > Math.Abs(samples[peak])) peak = i;
        movementPcm[name] = (samples, peak);
        return samples;
    }

    private void OnOutputChanged(bool deviceChanged) => Interlocked.Exchange(ref audioInvalidated, 1);
    private void UnbindLocalAudio() => AudioSettings.OnAudioConfigurationChanged -= OnOutputChanged;

    private bool CheckClip(AudioClip? clip, (float[] samples, int peak) data)
    {
        var (samples, loud) = data;
        if (!clip || clip!.loadState != AudioDataLoadState.Loaded || clip.samples != samples.Length) return false;
        int offset = Math.Max(0, Math.Min(loud - readback.Length/2, samples.Length - readback.Length));
        try
        {
            return clip.GetData(readback, offset) && Math.Abs(readback[loud-offset] - samples[loud]) < .001f;
        }
        catch (Exception) { return false; }
    }

    // Main thread only. Do not replay scheduled steps after the DSP clock resets.
    private void EnsureMovementAudio(bool forceProbe)
    {
        var now = Time.unscaledTimeAsDouble;
        bool reset = Interlocked.Exchange(ref audioInvalidated, 0) != 0;
        if (reset)
        {
            StopMovementAudio();
            ReleaseActions();
            ResetImpactAudio();
        }
        if (movementPcm.Count == 0) return;
        if (!reset && !forceProbe && now < nextProbe) return;
        nextProbe = now + 5;
        int rebuilt = 0, failed = 0;
        string? error = null;
        foreach (var pair in movementPcm)
        {
            clips.TryGetValue(pair.Key, out var old);
            if (!reset && CheckClip(old, pair.Value)) continue;
            AudioClip? replacement = null;
            try
            {
                replacement = AudioClip.Create(pair.Key, pair.Value.samples.Length, 1, 48000, false);
                if (!replacement || !replacement.SetData(pair.Value.samples, 0) || !CheckClip(replacement, pair.Value))
                    throw new InvalidDataException("PCM readback failed");
                replacement.hideFlags = HideFlags.DontUnloadUnusedAsset;
                clips[pair.Key] = replacement;
                replacement = null;
                ++rebuilt;
                if (old) Destroy(old);
            }
            catch (Exception ex)
            {
                if (replacement) Destroy(replacement);
                ++failed;
                error ??= pair.Key + ": " + ex.Message;
            }
        }
        if (bank == null && clips.Count != 0) bank = new MovementBank(movementPcm.Keys);
        if (failed > 0) Logger.LogWarning($"G52 PCM failures={failed}, retry in 5s: {error}");
        if (rebuilt > 0 || forceProbe || reset)
            Logger.LogInfo($"G52 PCM readback={movementPcm.Count-failed}/{movementPcm.Count} reset={reset} rebuilt={rebuilt} rate={AudioSettings.outputSampleRate}Hz");
    }

    private static void ConfigureLocalSource(AudioSource source, bool audition)
    {
        source.spatialBlend = 0;
        source.ignoreListenerPause = audition;
        source.priority = audition ? 16 : 48;
        source.dopplerLevel = 0;
        var mixer = BetterAudio.Instantiated ? BetterAudio.Instance : null;
        var group = mixer ? (audition ? mixer!.NonSpatialBypassMixer : mixer!.ClientPlayerMovementMixer) : null;
        source.outputAudioMixerGroup = group ? group : mixer ? mixer!.MasterMixerGroup : null;
    }

    private void BeginMeter(AudioSource source, double delay = 0)
    {
        if (metered && source != previewSource) return;
        metered = source;
        measuredPeak = 0;
        wasPlaying = wasVirtual = false;
        meterUntil = Time.unscaledTimeAsDouble + delay + .32;
    }

    private void ReadMeter()
    {
        var source = metered;
        if (!source) return;
        wasPlaying |= source!.isPlaying;
        wasVirtual |= source.isVirtual;
        source.GetOutputData(meter, 0);
        foreach (var sample in meter) measuredPeak = Math.Max(measuredPeak, Math.Abs(sample));
        if (Time.unscaledTimeAsDouble < meterUntil) return;
        metered = null;
        Logger.LogInfo($"G52 {(source == previewSource ? "preview" : "movement")} playing={wasPlaying} virtual={wasVirtual} peak={measuredPeak:F5} mixer={source.outputAudioMixerGroup?.name ?? "default"} muted={source.mute} Listener={AudioListener.volume:F2} paused={AudioListener.pause}");
    }
}
