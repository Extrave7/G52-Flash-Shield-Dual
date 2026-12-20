using FlashShield.Plugin;

internal static class BashTests
{
    internal static void Run()
    {
        var timed=new BashClock();
        timed.Begin();
        timed.Advance(.225f);
        if (!timed.Pushing || timed.Frame!=419.5f) throw new Exception("Wind-up");
        timed.Advance(.05f);
        if (Math.Abs(timed.Frame-424)>.001f) throw new Exception("1.5x push");
        if (!timed.Advance(.056f) || timed.Frame!=429) throw new Exception("Accelerated hit");
        timed.Advance(.1f);
        if (Math.Abs(timed.Frame-435)>.05f) throw new Exception("Original recovery rate");
        var prone=new KnockdownClock();
        prone.Begin(0,1.5f,true);
        if (prone.Falling || prone.Advance(.2f)!=(0,0) || !prone.Locked(1.499f) || prone.Locked(1.5f))
            throw new Exception("Prone targets cannot be displaced");
        foreach (int hz in new[] { 1, 15, 30, 60, 144, 240 })
        {
            var clock=new BashClock();
            clock.Begin();
            int hits=0;
            for (int frame=0;frame<hz*3 && clock.Active;frame++)
            {
                if (clock.Advance(0)) throw new Exception("Paused bash");
                clock.Begin();
                if (!clock.Advance(1f/hz)) continue;
                ++hits;
                if (clock.Frame!=429) throw new Exception("Skipped contact pose");
            }
            if (hits!=1 || clock.Active) throw new Exception("Bash count at "+hz);
            clock.Begin();
            clock.Advance(.2f);
            clock.Cancel();
            if (clock.Advance(1)) throw new Exception("Cancelled bash");
            var effect=new KnockdownClock();
            effect.Begin(10,1.5f);
            float back=0,height=0;
            for (int i=0;i<=hz;i++)
            {
                var step=effect.Advance(10+(float)i/hz);
                back+=step.back;
                height+=step.up;
                if (height<-.0001f || height>.1001f || step.back<0) throw new Exception("Bash arc");
            }
            if (Math.Abs(back-2.82f)>.0001f || Math.Abs(height)>.0001f || effect.Falling || !effect.CanLower)
                throw new Exception("Bash displacement");
            if (!effect.Locked(11.49f) || effect.Locked(11.5f)) throw new Exception("Lock expiry");
            effect.Begin(11,1.5f);
            if (!effect.Locked(12) || effect.Locked(12.5f)) throw new Exception("Refresh without stacking");
            effect.Begin(13,0);
            if (effect.Locked(13)) throw new Exception("Disabled lock");
        }
        foreach (var health in new[] { new float[]{60,60,65,65,70,85,35}, new float[]{0,0,-1,55,0,50,1}, new float[7] })
        {
            var amounts=(float[])health.Clone();
            BashClock.Distribute(amounts);
            if (Math.Abs(amounts.Sum()-(health.Any(v=>v>0) ? 300 : 0))>.001f) throw new Exception("Bash total");
            for (int i=0;i<amounts.Length;i++)
                if (health[i]<=0 && amounts[i]!=0 || health.Sum()>300 && amounts[i]>=health[i]) throw new Exception("Bash distribution");
        }
        Console.WriteLine("Bash OK: 1-240 fps, single contact at 429, cancel, pause, 300 damage budget, displacement, control expiry and refresh");
    }
}
