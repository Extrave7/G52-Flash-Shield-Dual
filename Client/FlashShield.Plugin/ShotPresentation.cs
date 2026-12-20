using EFT;
using UnityEngine;

namespace FlashShield.Plugin;

internal sealed partial class ShieldVisuals
{
    private sealed class ShotPresentation
    {
        internal readonly ShellAnimation Shell = new();
        internal ShotMotion Track = new();
        private readonly MuzzleVisual muzzle = new();
        private Player.FirearmController? source;
        private void Fired() => Track.Fire(Time.time);
        internal void Unbind()
        {
            muzzle.Unbind();
            if (ReferenceEquals(source, null)) return;
            source.OnShot -= Fired;
            source = null;
            Track = new ShotMotion();
            Shell.Pose(0,0,0);
        }
        internal void Sync(Player.FirearmController? fc, Transform prop, bool authored, float aim, float draw, float? slideHold)
        {
            if (!ReferenceEquals(source, fc))
            {
                Unbind();
                source=fc;
                if (fc!=null) fc.OnShot += Fired;
            }
            if (fc==null) return;
            Track.Sample(Time.time,Time.frameCount,Time.deltaTime,fc.IsTriggerPressed,fc.FirearmsAnimator?.GetBoltCatch()==true);
            Shell.Pose(slideHold ?? Track.Cycle,Track.Finger,Track.Accent);
            // Fade added recoil where the original transform already contains most of it.
            if (authored) Track.Apply(prop,RightCenter,draw*(1-.78f*aim));
            muzzle.Sync(fc, prop);
        }
    }
}
