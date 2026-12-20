using FlashShield.Plugin;

internal static class StepDelayTests
{
    internal static void Run()
    {
        int checks = 0;
        void Expect(bool ok, string message)
        {
            if (!ok) throw new Exception($"StepDelay {checks}: {message}");
            ++checks;
        }

        var a = new StepDelay();
        var b = new StepDelay();
        Expect(a.TrySchedule(1, 1, StepDelay.DefaultMs, .4, out var first) && first == (0, 1.13), "first step");
        Expect(!a.TrySchedule(1, 1.001, 150, .4, out _), "duplicate callback in one frame");
        Expect(b.TrySchedule(1, 1, 0, .4, out var other) && other == (0, 1d), "independent player, sync");
        Expect(a.TrySchedule(2, 1.08, 0, .2, out var fast) && fast == (1, 1.08), "fast step, keep previous deadline");
        Expect(a.TrySchedule(3, 1.3, 500, .3, out var next) && next == (1, 1.8), "reuse only finished channel");
        Expect(a.TrySchedule(4, 1.5, 500, .3, out var overlap) && overlap == (2, 2d), "pending clips still reserved");
        Expect(a.TrySchedule(5, 30, 150, .3, out var resumed) && resumed == (0, 30.15), "no replay after long stop");
        Expect(!a.TrySchedule(6, double.NaN, 150, .3, out _), "bad clock");

        // An irregular stream with long stops, skips in frame number and sudden
        // delay changes. There is no frame pump; missed render frames cannot drop a step.
        foreach (int fps in new[] { 20, 30, 60, 90, 144, 240 })
        {
            var q = new StepDelay();
            var occupied = new Dictionary<int, double>();
            var rng = new Random(fps);
            int frame = 0;
            for (int i = 0; i < 3000; ++i)
            {
                frame += i % 53 == 0 ? fps * 5 : rng.Next(1, fps / 2 + 1);
                double now = (double)frame / fps;
                int ms = new[] { 0, 50, StepDelay.DefaultMs, 150, 275, 500 }[i % 6];
                double length = rng.Next(100, 800) / 1000d;
                Expect(q.TrySchedule(frame, now, ms, length, out var step), "lost native event");
                Expect(Math.Abs(step.Start - now - ms / 1000d) < 1e-9, "DSP drift");
                Expect(occupied.GetValueOrDefault(step.Channel) <= now, "overwrote a playing or pending clip");
                occupied[step.Channel] = step.Start + length;
                Expect(!q.TrySchedule(frame, now, ms, length, out _), "duplicate");
            }
        }
        Console.WriteLine($"Step delay: {checks} checks passed");
    }
}
