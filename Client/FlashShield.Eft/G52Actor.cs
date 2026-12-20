using System;
using System.Collections.Generic;
using UnityEngine;

namespace FlashShield.Eft
{
    // Created once for each G52 owner. The caller owns the source and shared clip cache.
    public sealed class G52Actor
    {
        readonly AudioSource source;
        readonly IReadOnlyDictionary<string, AudioClip> clips;
        readonly Rattle rattle;

        public G52Actor(AudioSource dedicatedSource, bool local, MovementBank bank,
            IReadOnlyDictionary<string, AudioClip> clipsByWavFilename, int seed)
        {
            source = dedicatedSource;
            source.playOnAwake = false;
            source.loop = false;
            source.spatialBlend = local ? 0f : 1f;
            source.dopplerLevel = 0f;
            clips = clipsByWavFilename;
            rattle = new Rattle(bank, seed);
        }

        // Both event sources share one per-player Rattle gate. True means PlayOneShot was issued.
        public bool OnFootfall(Carry carry, Gait gait, long id, double timeSeconds, float volume)
        {
            if (!(volume > 0) || !source || !source.isActiveAndEnabled) return false;
            var name = rattle.OnFootfall(carry, gait, id, timeSeconds);
            if (name == null || !clips.TryGetValue(name, out var clip) || !clip) return false;
            source.PlayOneShot(clip, MovementBank.Gain(gait) * Mathf.Clamp(volume, 0f, 4f));
            return true;
        }

        public void OnPutAway()
        {
            if (source) source.Stop();
        }

        public static bool Covers(Carry pose, EBodyPart part, bool shieldFirst) =>
            G52.Covers(pose, part switch
            {
                EBodyPart.Head => Region.Head,
                EBodyPart.Chest => Region.Chest,
                EBodyPart.Stomach => Region.Stomach,
                EBodyPart.LeftArm or EBodyPart.RightArm => Region.Arm,
                EBodyPart.LeftLeg or EBodyPart.RightLeg => Region.Leg,
                _ => Region.Unknown
            }, shieldFirst);
    }
}
