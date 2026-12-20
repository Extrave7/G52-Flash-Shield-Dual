using FlashShield.Plugin;

static class GuardMotionTests
{
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string id) { if (!ok) throw new Exception("Guard motion: " + id); ++checks; }
        bool Near(float a, float b) => Math.Abs(a - b) < 1e-5f;
        Check(GuardMotion.Ease(.5f) is > .79f and < .85f && GuardMotion.Ease(.1f) < .14f, "damped reach");
        Check(GuardMotion.Ease(-1) == 0 && GuardMotion.Ease(2) == 1, "clamped");
        for (int pitch=-89;pitch<=89;pitch++)
        {
            Check(GuardMotion.ShieldPitch(pitch,0)==Math.Clamp(pitch,-10,10),"hip shield only");
            Check(GuardMotion.ShieldPitch(pitch,1)==pitch,"ADS free pitch");
            Check(GuardMotion.ShieldPitch(pitch+360,.5f)==(pitch+Math.Clamp(pitch,-10,10))*.5f,"pitch blend");
        }
        Check(Near(GuardMotion.EdgeShift(-.045f, .12f), .192f), "rest edge clearance");
        Check(GuardMotion.EdgeShift(-.045f, .4f) == 0 && GuardMotion.EdgeShift(0, -.2f) == .22f, "offset bounds");
        Check(GuardMotion.Ease(.25f,1)<GuardMotion.Ease(.25f,3) && GuardMotion.Ease(.25f,3)<GuardMotion.Ease(.25f,5), "slope tuning");
        Check(GuardMotion.BehindShield(0) == (0f,0f,0f,0f,0f) &&
            GuardMotion.BehindShield(1) == (1f,0f,0f,0f,0f), "ADS anchors");
        float lastCross = 0;
        for (int i=0;i<=1000;i++)
        {
            float a=i/1000f;
            var p = GuardMotion.BehindShield(a);
            Check(p.cross >= lastCross && p.cross <= 1, "single inward crossing");
            lastCross = p.cross;
            Check(p.side is >= 0 and <= .02601f && p.drop is >= 0 and <= .07101f, "no overhead arc");
            Check(p.push is >= 0 and <= .09201f && p.tuck is >= 0 and <= 1, "depth bounds");
            if (a <= .255f) Check(p.cross == 0, "retract first");
            if (a >= .33f && a <= .655f) Check(p.tuck == 1 && p.push > .09f, "pass behind shield");
            if (a >= .86f) Check(p.cross == 1 && p.drop == 0, "extend on center line");
            if (i == 500) Check(p.drop > .07f && p.cross is > .4f and < .5f, "low crossing");
        }
        foreach (int hz in new[] { 20, 30, 59, 60, 120, 144, 240 })
        {
            float dt = 1f / hz;
            var m = new GuardMotion();
            void Update(bool ads = false, float speed = 0, bool reload = false, float yaw = 0, float pitch = 0, bool run = false) =>
                m.Update(dt, ads, run, reload, .5f, speed, yaw, pitch, .42f);
            float camera = 0;
            for (int i = 1; i <= (hz + 1) / 2; ++i)
            {
                Update(true);
                Check(m.StepFraction >= 0 && m.StepFraction <= 1, "valid incremental camera factor");
                camera += (1 - camera) * m.StepFraction;
                Check(Near(m.Aim, camera) && Near(m.Aim, GuardMotion.Ease(2f * i / hz)), "camera synchrony");
                if (i * 2 < hz) Check(m.Aim < 1, "not finished early");
            }
            Check(m.Aim == 1 && camera == 1, "half second");
            Update(true);
            Check(m.StepFraction == -1, "native camera restored");
            for (int i=1;i<=(hz*35+99)/100;i++) {
                Update();
                Check(Near(m.Aim,1-GuardMotion.Ease(i/(hz*.35f))),"separate exit duration");
                Check(m.StepFraction>=0 && m.StepFraction<=1,"exit factor");
                camera *= 1-m.StepFraction;
                Check(Near(camera,m.Aim),"camera exit synchrony");
            }
            Check(m.Aim==0 && camera==0,"exit endpoint");
            for(int i=0;i<hz;i++) Update(true);
            for (int i = 0; i < hz; ++i) Update(true, 5, run: true);
            Check(m.Aim == 0 && m.Sprint == 1 && m.StepFraction == -1, "sprint interrupts ADS");
            float phase = m.Phase;
            Update(speed: 6, run: true);
            Check(phase != m.Phase, "stride progression");
            m = new GuardMotion();
            Update(yaw: 359); Update(yaw: 1, pitch: 2);
            Check(m.LagX < 0 && m.LagY > 0, "turn across zero");
            Update(yaw: 128);
            Check(m.LagX == 0 && m.LagY == 0, "warp reset");
            for (int i = 0; i < hz; ++i) Update();
            Check(m.Draw == 1 && Math.Abs(m.LagX) < .0001f, "settle");
            Update(true, 100);
            float before = m.Aim;
            Update(true, 0);
            Check(m.Aim >= before && Near(m.Seconds, .5f), "fixed duration");
            before = m.Aim;
            Update(false);
            Check(m.Aim < before && m.Aim > 0, "reverse");
            for (int i = 0; i < hz; ++i) Update(true);
            Check(m.Aim == 1, "settled aim");
            for (int i = 0; i < hz; ++i) Update(true, reload: true);
            Check(m.Reload == 1 && m.Aim == 0, "reload displaces ADS");
            for (int i = 0; i < hz; ++i) Update();
            Check(m.Reload == 0, "release");
            m.Stow(dt, .29f);
            before = m.Draw;
            Update();
            Check(m.Draw > before && m.Draw < 1, "re-equip while stowing");
            for (int i = 0; i < hz; ++i) m.Stow(dt, .29f);
            Check(m.Draw == 0, "stowed");
            Update(); m.Stow(dt, .29f);
            Check(m.Draw == 0, "cancel draw");
        }
        Console.WriteLine($"Passed: {checks} guard motion checks.");
    }
}
