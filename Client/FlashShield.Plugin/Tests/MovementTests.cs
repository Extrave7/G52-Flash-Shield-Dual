using FlashShield;

internal static class MovementTests
{
    internal static void Run(MovementBank bank)
    {
        var cases = 0;
        void Check(bool ok, string description)
        {
            if (!ok) throw new Exception("Movement: " + description);
            ++cases;
        }
        foreach (var gait in new[] { Gait.Sneak, Gait.Walk, Gait.Run, Gait.Sprint })
        {
            foreach (var fps in new[] { 20, 60, 144 })
            {
                var stride = new LocalStride();
                var native = new LocalStride();
                var speed = gait switch { Gait.Sneak => .45, Gait.Walk => 1.6, Gait.Run => 3.4, _ => 6.0 };
                int simulated = 0, duplicates = 0;
                for (int i = 0; i <= 10 * fps; i++)
                {
                    var now = (double)i / fps;
                    if (stride.Sample(now, speed * now, 0, gait)) ++simulated;
                    if (i % (fps / 4) == 0) native.Native(now, gait);
                    if (native.Sample(now, 0, speed * now, gait)) ++duplicates;
                }
                Check(simulated is > 8 and < 56, $"fallback cadence {gait} {fps}: {simulated}");
                Check(duplicates == 0, $"fallback during native stream {gait} {fps}");
            }
        }
        var s = new LocalStride();
        bool Move(double time, double x) => s.Sample(time, x, 0, Gait.Walk);
        Check(!Move(0, 0) && !Move(.1, .32) && Move(.2, .65), "distance threshold");
        Check(!s.Native(.21, Gait.Walk), "late native duplicate suppressed");
        Check(!Move(.3, 1) && !Move(.4, 1.4) && !Move(.6, 1.9), "native retakes priority");
        Check(!Move(.8, 2.3) && Move(.9, 2.6), "native timeout resumes fallback");
        Check(!Move(1.0, 2.9) && !Move(1.1, 202.9) && !Move(1.2, 203.3), "teleport resets");
        Check(!Move(2, 204) && !Move(2.1, 204.4), "long pause resets");
        s.ResetPosition();
        Check(!Move(2.2, 205) && !Move(2.3, 205.5), "re-equip resets");
        Check(!Move(2.4, double.NaN) && !Move(2.5, 205.8), "invalid position resets");
        Check(!s.Sample(2.6, 206.8, 0, Gait.Still), "stationary");
        Check(!Enumerable.Range(0, 300).Any(i => Move(3 + i * .02, i % 2 * .003)), "stationary jitter");
        var rattle = new Rattle(bank, 42);
        Check(rattle.OnFootfall(Carry.None, Gait.Run, 1, 0) == null, "empty hands");
        Check(rattle.OnFootfall(Carry.Back, Gait.Run, 2, .5) == null, "stowed");
        Check(rattle.OnFootfall(Carry.Guard, Gait.Run, 3, 1) != null, "held");
        Check(rattle.OnFootfall(Carry.Aim, Gait.Sprint, 4, 1.01) == null, "same step across hooks");
        Check(rattle.OnFootfall(Carry.Aim, Gait.Walk, 5, 1.2) != null, "aiming");
        Console.WriteLine($"Passed: {cases} local movement checks.");
    }
}
