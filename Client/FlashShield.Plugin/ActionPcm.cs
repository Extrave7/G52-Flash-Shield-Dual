using System;
using System.IO;

namespace FlashShield.Plugin;

internal static class ActionPcm
{
    internal const string Melee="CSM_F_G_FlashShield_Melee_";
    internal const string Trigger="CSM_F_G_FlashShield_Trigger_Flash_";
    internal const string Burst="CSM_S_G_E_FlashShield_Hit_";
    internal const string Charge="CSM_S_G_FlashShield_CoolDown";
    internal const string Ready="CSM_S_G_FlashShield_New_Load";

    // FL Studio exports include JUNK and LIST chunks. Keep both channels and the complete mix.
    internal static ImpactPcm Shot(string path) => new(Wav.Decode(path,2,44100),2,44100);

    internal static float[] Decode(string path)
    {
        var name=Path.GetFileNameWithoutExtension(path);
        int channels=name is Charge or Ready ? 2 : 1;
        var samples=Wav.Decode(path,channels);
        if (channels>1)
        {
            for (int i=0;i<samples.Length/channels;i++)
            {
                int offset=i*channels;
                float sum=samples[offset]+samples[offset+1];
                samples[i]=sum/channels;
            }
            Array.Resize(ref samples,samples.Length/channels);
        }
        float peak=0;
        foreach (float s in samples) peak=Math.Max(peak,Math.Abs(s));
        if (peak<=0 || samples.Length<480) throw new InvalidDataException(path);
        float gain=.7f/peak;
        int onset=Array.FindIndex(samples,s=>Math.Abs(s)>.12f*peak);
        int skip=Math.Max(0,onset-288);
        for (int i=0;i<samples.Length-skip;i++)
            samples[i]=samples[skip+i]*gain*(skip>0 ? Math.Min(1,i/64f) : 1);
        if (skip>0) Array.Resize(ref samples,samples.Length-skip);
        return samples;
    }
}
