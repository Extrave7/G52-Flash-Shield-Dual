using FlashShield.Plugin;

internal static class FlashTests
{
    internal static void Run()
    {
        TestAI();
        var clock=new FlashClock();
        if (FlashClock.CanFlash(true,0) || FlashClock.CanFlash(true,1) || FlashClock.CanFlash(false,.01f) ||
            !FlashClock.CanFlash(false,0)) throw new Exception("Flash during aim transition");
        if (!clock.Trigger(0) || clock.Trigger(0) || clock.Emit(.08f)) throw new Exception("Flash lead");
        clock.Interrupt();
        if (clock.Emit(.1f) || !clock.Trigger(.11f)) throw new Exception("Flash cancellation");
        clock.Reset();
        for (int i=0;i<128;i++)
        {
            float now=i*9;
            if (!clock.Trigger(now) || !clock.Emit(now+.1f) || clock.Emit(now+.1f)) throw new Exception("Flash event");
            now+=.1f;
            if (clock.Recoil(now+.07f)<.95f || clock.Recoil(now+.5f)<=0 || clock.Recoil(now+1)>1e-6)
                throw new Exception("Flash recoil");
            clock.Interrupt();
            const float length=1.079125f;
            if (clock.StartCharge(now,length) || clock.StartCharge(now+5.91f,length) ||
                !clock.StartCharge(now+5.93f,length) || clock.StartCharge(now+6.5f,length)) throw new Exception("Late charge");
            if (clock.Recoil(now+.2f)!=0 || clock.Trigger(now+6.99f) || clock.Complete(now+6.99f) ||
                !clock.Complete(now+7) || clock.Complete(now+7)) throw new Exception("Flash cooldown");
        }
        if (FlashClock.Strength(1,1,1)!=1 || FlashClock.Strength(2,.5f,1)!=1 ||
            FlashClock.Strength(5,.8f,.5f)!=.25f || FlashClock.Strength(0,1,1)!=0 ||
            FlashClock.Strength(2,.499f,1)!=0 || FlashClock.Strength(2,-1,1)!=0 ||
            FlashClock.Strength(8,1,1)!=0 || FlashClock.Strength(4,1,-.1f)!=0) throw new Exception("Flash exposure");
        Console.WriteLine("Flash OK: 128 cycles, interruption, 1s recoil, 7s cooldown and late charge, distance, cone, gaze");
    }

    private static void TestAI()
    {
        foreach (string role in new[] { "assault","assaultGroup","cursedAssault","marksman","CustomScav" })
            if (FlashResponse.Group(role,false,false)!=FlashGroup.Scav) throw new Exception(role);
        foreach (string role in new[] { "pmcBEAR","pmcUSEC","otherPMC" })
            if (FlashResponse.Group(role,false,false)!=FlashGroup.Pmc) throw new Exception(role);
        foreach (string role in new[] { "bossTagilla","followerGluharAssault","blackDivLead","blackDivAssault",
            "blackDivBreacher","blackDivSupport","bossWedge","blackDivIb","848424","pmcBot","unknown" })
            if (FlashResponse.Group(role,false,false)!=FlashGroup.Special) throw new Exception(role);
        if (FlashResponse.Group(null,true,false)!=FlashGroup.Pmc || FlashResponse.Group("bossWedge",true,false)!=FlashGroup.Special ||
            FlashResponse.Group(null,true,true)!=FlashGroup.Special) throw new Exception("Custom roles");
        if (FlashResponse.Choose(FlashGroup.Pmc,.999,100,1,1,1,1)!=FlashReaction.Freeze ||
            FlashResponse.Choose(FlashGroup.Pmc,0,0,1,1,1,1)!=FlashReaction.Sweep)
            throw new Exception("PMC probability limits");
        foreach (var group in Enum.GetValues<FlashGroup>())
        {
            float seconds=group==FlashGroup.Scav ? 5 : 3;
            if (FlashResponse.Duration(group,false,5,3,2)!=seconds || FlashResponse.Duration(group,true,5,3,2)!=2*seconds ||
                FlashResponse.Duration(group,true,4,4,2.5f)!=10) throw new Exception("NVG duration");
            int[] counts=new int[6];
            for (int i=0;i<10000;i++)
            {
                double roll=i/10000d;
                counts[(int)FlashResponse.Choose(group,roll,10,25,25,25,25)]++;
                if (group!=FlashGroup.Scav) continue;
                if (FlashResponse.Choose(group,roll,0,0,0,0,100)!=FlashReaction.Flee ||
                    FlashResponse.Choose(group,roll,0,0,0,0,0)!=FlashReaction.Coast) throw new Exception("Weight overrides");
            }
            int[] expected=group switch {
                FlashGroup.Pmc => new[] {9000,1000,0,0,0,0},
                FlashGroup.Scav => new[] {0,0,2500,2500,2500,2500},
                _ => new[] {10000,0,0,0,0,0}
            };
            if (!counts.SequenceEqual(expected)) throw new Exception("Blind reaction probabilities");
        }
        Console.WriteLine("AI flash OK: role hints, unknown roles, NVG, 30000 deterministic draws, weight overrides");
    }
}
