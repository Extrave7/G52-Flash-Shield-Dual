using System;

namespace FlashShield
{
    // Per local, held item only. Time is unscaled seconds, positions are root XZ in metres.
    public sealed class LocalStride
    {
        private bool havePosition;
        private double x, z, sampleAt, movedAt, distance;
        private double nativeUntil = double.NegativeInfinity;
        private double lastFallback = double.NegativeInfinity;
        public double Metres { get; private set; }

        // A real footfall always takes the lead, even if a recent synthetic step already voiced it.
        public bool Native(double now, Gait gait)
        {
            distance = 0;
            nativeUntil = now + (gait switch
            {
                Gait.Sneak => .95, Gait.Walk => .68, Gait.Run => .49, _ => .37
            });
            return now - lastFallback >= MinimumInterval(gait);
        }

        public void ResetPosition()
        {
            havePosition = false;
            distance = 0;
        }

        public bool Sample(double now, double px, double pz, Gait gait)
        {
            if (!Finite(now) || !Finite(px) || !Finite(pz) || gait == Gait.Still)
            {
                ResetPosition();
                return false;
            }
            var elapsed = now - sampleAt;
            var dx = px - x;
            var dz = pz - z;
            var delta = Math.Sqrt(dx * dx + dz * dz);
            sampleAt = now;
            // No catch-up after pauses, movement corrections, teleports or an equip transition.
            if (!havePosition || elapsed <= 0 || elapsed > .4 || delta > Math.Min(1.8, .12 + elapsed * 12))
            {
                havePosition = true;
                x = px;
                z = pz;
                movedAt = now;
                distance = 0;
                return false;
            }
            // Anchor until actual displacement exceeds jitter, so slow walking still accumulates.
            if (delta < .008) return false;
            x = px;
            z = pz;
            if (now - movedAt > .3) distance = 0;
            movedAt = now;
            Metres += delta;
            var stride = gait switch
            {
                Gait.Sneak => .40, Gait.Walk => .62, Gait.Run => .92, _ => 1.25
            };
            distance = Math.Min(stride, distance + delta);
            if (now < nativeUntil || distance < stride || now - lastFallback < MinimumInterval(gait)) return false;
            distance = 0;
            lastFallback = now;
            return true;
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        private static double MinimumInterval(Gait gait) => gait switch
        {
            Gait.Sneak => .34, Gait.Walk => .29, Gait.Run => .22, _ => .18
        };
    }
}
