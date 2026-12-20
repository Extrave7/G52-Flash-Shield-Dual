using System;

namespace FlashShield.Plugin;

// Only for committed local events with an empty native ID. Compare vectors exactly, not by
// approximate Unity operator ==, so distinct same-frame impacts retain their feedback.
internal sealed class ImpactDuplicates<T> where T : struct, IEquatable<T>
{
    private readonly (int frame, int index, object? source, T origin, T direction)[] entries =
        new (int, int, object?, T, T)[32];
    private int cursor;

    internal bool Seen(int frame, int index, object source, T origin, T direction)
    {
        foreach (var e in entries)
            if (e.frame == frame && e.index == index && ReferenceEquals(e.source, source) &&
                e.origin.Equals(origin) && e.direction.Equals(direction)) return true;
        entries[cursor] = (frame, index, source, origin, direction);
        cursor = (cursor + 1) % entries.Length;
        return false;
    }

    internal void Clear()
    {
        Array.Clear(entries, 0, entries.Length);
        cursor = 0;
    }
}

// One local recipient. Presentation uses wall-clock seconds, never frame increments or game health.
internal sealed class ImpactState
{
    internal const double Recovery = 5, Duration = 1.5, BurstGap = .30, MaxPressure = 15, Threshold = 10;
    private const double Lifetime = .32;
    private readonly (double time, float x, float y, float gain)[] impulses = new (double,float,float,float)[8];
    private int cursor;
    private double last, pressure, until;
    private int previous = -1;

    internal void Clear()
    {
        Array.Clear(impulses, 0, impulses.Length);
        cursor = 0;
        previous = -1;
        last = pressure = until = 0;
    }

    internal double Pressure(double now) => pressure * Math.Clamp(1 - (now - last) / Recovery, 0, 1);
    internal bool Suppressed(double now) => now < until;
    internal float Shade(double now) => (float)Math.Clamp((until - now) / .32, 0, 1);

    internal double Hit(double now, float x, float y)
    {
        // Sample decay from the last hit, not the last render. Within a sustained burst,
        // retain each whole hit so the eleventh hit triggers even at nonzero intervals.
        if (now < last) Clear();
        double start = now - last <= BurstGap + 1e-8 ? pressure : Pressure(now);
        pressure = Math.Min(MaxPressure, start + 1);
        last = now;
        // The union of independent, equal-strength visual windows ends at the latest expiry.
        if (pressure > Threshold) until = Math.Max(until, now + Duration);
        float gain = 1 + .055f * (float)Math.Clamp(pressure - 5, 0, 5);
        impulses[cursor] = (now, Math.Clamp(x, -1, 1), Math.Clamp(y, -1, 1), gain);
        cursor = (cursor + 1) % impulses.Length;
        return pressure;
    }

    internal bool SprintLocked(double now) => Pressure(now)>=12;

    internal int Choose(System.Random random, int count)
    {
        if (count < 2) return previous = count - 1;
        if (previous < 0 || previous >= count) return previous = random.Next(count);
        int choice = random.Next(count - 1);
        return previous = choice < previous ? choice : choice + 1;
    }

    internal (float push, float x, float y, float shake) Sample(double now)
    {
        double push = 0, x = 0, y = 0, shake = 0;
        foreach (var e in impulses)
        {
            double age = now - e.time;
            if (e.gain == 0 || age < 0 || age >= Lifetime) continue;
            // Peak at 34 ms; a short opposite rebound, then settle. No accumulated transforms.
            double t = age / .034;
            double k = e.gain * t * Math.Exp(1 - t) * Math.Cos(age * 14) * (1 - age / Lifetime);
            push += k; x += k * e.x; y += k * e.y;
            shake += e.gain * Math.Sin(72 * age) * Math.Exp(-19 * age);
        }
        float Bound(double v) => (float)Math.Clamp(v, -1.35, 1.35);
        return (Bound(push), Bound(x), Bound(y), Bound(shake));
    }
}
