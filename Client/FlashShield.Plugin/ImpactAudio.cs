using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace FlashShield.Plugin;

public sealed partial class Plugin
{
    private sealed class ImpactSound
    {
        private readonly ImpactPcm pcm;
        private readonly string name;
        private AudioClip? clip;
        internal float Length => (float)pcm.Frames/pcm.Frequency;

        internal ImpactSound(string path,ImpactPcm samples)
        {
            name=Path.GetFileNameWithoutExtension(path);
            pcm=samples;
        }

        internal ImpactSound(string path, bool bass)
        {
            name = Path.GetFileNameWithoutExtension(path);
            pcm = new ImpactPcm(path, bass);
        }

        // The game can reset the audio device on raid entry, leaving seemingly valid but silent clips.
        internal AudioClip Ready(float[] probe)
        {
            int frame = Math.Min(pcm.Peak / pcm.Channels, pcm.Frames - probe.Length / pcm.Channels);
            bool Valid(AudioClip source) => source && source.loadState==AudioDataLoadState.Loaded &&
                source.GetData(probe,frame) && Math.Abs(probe[pcm.Peak-frame*pcm.Channels]-pcm.Samples[pcm.Peak])<.001f;
            try { if (clip && Valid(clip!)) return clip!; }
            catch (UnityException) { /* Audio device invalidated a surviving clip. Recreate below. */ }
            Release();
            clip = AudioClip.Create(name, pcm.Frames, pcm.Channels, pcm.Frequency, false);
            if (!clip || !clip.SetData(pcm.Samples, 0) || !Valid(clip))
            {
                Release();
                throw new InvalidDataException("G52 impact PCM unavailable: " + name);
            }
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return clip;
        }

        internal void Release()
        {
            if (clip) UnityEngine.Object.Destroy(clip);
            clip = null;
        }
    }

    private readonly List<ImpactSound> transientSounds = new(6);
    private readonly System.Random impactRandom = new();
    private AudioSource? localImpact;
    private readonly Dictionary<int,AudioSource> worldImpacts=new();
    private ImpactSound? bassSound;
    private AudioSource? impactMeter;
    private float impactPeak;
    private double readUntil;
    private bool playing, virtualized;

    private void LoadImpacts()
    {
        string root = Path.Combine(Path.GetDirectoryName(Info.Location)!, "Audio", "Impact");
        foreach (var suffix in new[] { "01", "02", "03", "04", "05", "06", "Rumble" })
        {
            string path = Path.Combine(root, ImpactPcm.Prefix + suffix + ".wav");
            try
            {
                bool bass = suffix == "Rumble";
                var sound = new ImpactSound(path, bass);
                if (bass) bassSound = sound;
                else transientSounds.Add(sound);
                sound.Ready(readback);
            }
            catch (Exception ex) { Logger.LogWarning($"G52 impact {path}: {ex.Message}"); }
        }
        Logger.LogInfo($"G52 impact PCM: {transientSounds.Count}/6, rumble={bassSound != null}");
    }

    private void ResetImpactAudio()
    {
        ReleaseImpactAudio(false);
        int restored=0;
        foreach (var sound in transientSounds) Recreate(sound);
        if (bassSound!=null) Recreate(bassSound);
        Logger.LogInfo($"G52 impact audio reset, rebuilt={restored}/7");

        void Recreate(ImpactSound sound)
        {
            sound.Release();
            try { sound.Ready(readback); restored++; }
            catch (Exception ex) { Logger.LogWarning("G52 impact audio recovery failed: "+ex.Message); }
        }
    }

    private void UpdateImpactAudio()
    {
        if (previewImpact.Value)
        {
            previewImpact.Value=false;
            EnsureMovementAudio(false);
            PlayImpact(Time.unscaledTimeAsDouble,0,true);
        }
        var source=impactMeter;
        if (!source) return;
        playing|=source!.isPlaying;
        virtualized|=source.isVirtual;
        source.GetOutputData(meter,0);
        foreach (float sample in meter) impactPeak=Math.Max(impactPeak,Math.Abs(sample));
        if (Time.unscaledTimeAsDouble<readUntil) return;
        impactMeter=null;
        Logger.LogInfo($"G52 impact playing={playing} virtual={virtualized} peak={impactPeak:F5} mixer={source.outputAudioMixerGroup?.name ?? "default"} Listener={AudioListener.volume:F2} paused={AudioListener.pause}");
    }

    private void PlayImpact(double now,float x,bool audition=false,Vector3 point=default,bool first=true,int emitterId=0)
    {
        if (System.Threading.Volatile.Read(ref audioInvalidated)!=0) EnsureMovementAudio(false);
        int index=impacts.Choose(impactRandom,transientSounds.Count);
        var transient=index>=0 ? transientSounds[index].Ready(readback) : null;
        var bass=bassSound?.Ready(readback);
        AudioSource? monitor=null;
        if (!audition && worldVolume.Value>0)
        {
            if (!worldImpacts.TryGetValue(emitterId,out var worldImpact) || !worldImpact)
            {
                var emitter=new GameObject("G52.ShieldImpact");
                emitter.transform.SetParent(transform,false);
                worldImpact=emitter.AddComponent<AudioSource>();
                worldImpacts[emitterId]=worldImpact;
                worldImpact.playOnAwake=false;
                worldImpact.spatialBlend=1;
                worldImpact.dopplerLevel=0;
                worldImpact.rolloffMode=AudioRolloffMode.Linear;
                worldImpact.minDistance=2;
                worldImpact.maxDistance=32;
                worldImpact.priority=24;
            }
            worldImpact!.transform.position=point;
            if (transient) worldImpact.PlayOneShot(transient!,worldVolume.Value);
            if (bass) worldImpact.PlayOneShot(bass!,worldVolume.Value*.8f);
            monitor=worldImpact;
        }
        if ((first || audition) && impactVolume.Value>0)
        {
            if (!localImpact) localImpact=gameObject.AddComponent<AudioSource>();
            localImpact!.playOnAwake=false;
            ConfigureLocalSource(localImpact,true);
            localImpact.ignoreListenerPause=audition;
            localImpact.priority=12;
            localImpact.panStereo=Mathf.Clamp(x*.35f,-.35f,.35f);
            if (transient) localImpact.PlayOneShot(transient!,impactVolume.Value);
            if (bass) localImpact.PlayOneShot(bass!,impactVolume.Value);
            monitor=localImpact;
        }
        if (impactLog.Value && !audition)
            Logger.LogInfo($"G52 impact audio hit={index} bass={bass!=null} local={first && impactVolume.Value>0} world={worldVolume.Value>0} point={point}");
        if (monitor && (audition || ((diagnosis.Value || impactLog.Value) && !impactMeter)))
        {
            impactMeter=monitor;
            readUntil=now+.25;
            playing=virtualized=false;
            impactPeak=0;
        }
    }

    private void ReleaseImpactAudio(bool dispose)
    {
        if (localImpact) { localImpact!.Stop(); Destroy(localImpact); }
        foreach (var source in worldImpacts.Values)
            if (source) { source.Stop(); Destroy(source.gameObject); }
        worldImpacts.Clear();
        localImpact=null;
        impactMeter = null;
        if (!dispose) return;
        foreach (var sound in transientSounds) sound.Release();
        transientSounds.Clear();
        bassSound?.Release();
        bassSound = null;
    }
}
