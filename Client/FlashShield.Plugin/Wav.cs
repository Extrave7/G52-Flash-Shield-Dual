using System;
using System.IO;

namespace FlashShield.Plugin;

// PCM16 WAV reader for the supplied movement, action and impact clips.
internal static class Wav
{
    // Match the source banks before the gait and user gains. In particular, the supplied
    // Walk bank averages -52.8 dBFS RMS versus -30.7 for Run. Preserve individual dynamics.
    internal static float[] DecodeMovement(string path)
    {
        var pcm = Decode(path);
        double energy = 0;
        float peak = 0;
        foreach (float sample in pcm)
        {
            peak = Math.Max(peak, Math.Abs(sample));
            energy += sample * sample;
        }
        if (!(peak > 0)) throw new InvalidDataException("Silent movement clip");
        // Aim for -29 dBFS RMS, limit boost to 24 dB and peak to 0.33 before gain.
        float factor = Math.Min(16f, Math.Min(.33f / peak, .0355f / (float)Math.Sqrt(energy / pcm.Length)));
        for (int i = 0; i < pcm.Length; i++) pcm[i] *= factor;
        var name=Path.GetFileName(path);
        if (name.StartsWith("CSM_F_Nav_Run_",StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("CSM_F_Nav_Sprint_",StringComparison.OrdinalIgnoreCase)) BoostRun(pcm);
        peak=0;
        foreach (float sample in pcm) peak=Math.Max(peak,Math.Abs(sample));
        // Some Walk clips have >200 ms of quiet lead-in. Align the first strong
        // transient to within 8 ms, without changing source files or pitch.
        int onset = Array.FindIndex(pcm, x => Math.Abs(x) >= .2f * peak);
        int skip = Math.Max(0, onset - 384);
        if (skip != 0)
        {
            Array.Copy(pcm, skip, pcm, 0, pcm.Length - skip);
            Array.Resize(ref pcm, pcm.Length - skip);
            for (int i = 0; i < 96; i++) pcm[i] *= i / 96f; // 2 ms de-click
        }
        return pcm;
    }

    // A low shelf below 180 Hz (+5.8 dB) and a mild full-band lift. Limit only transient peaks.
    internal static void BoostRun(float[] pcm)
    {
        const float alpha=.0232865f; // 1 - exp(-2*pi*180/48000)
        float bass=0;
        for (int i=0;i<pcm.Length;i++)
        {
            bass+=alpha*(pcm[i]-bass);
            float sample=1.15f*pcm[i]+1.1f*bass;
            float excess=Math.Abs(sample)-.26f;
            if (excess>0) sample=Math.Sign(sample)*(.26f+.07f*excess/(.07f+excess));
            pcm[i]=sample;
        }
    }

    internal static float[] Decode(string path,int channels=1,int frequency=48000)
    {
        using var file=File.OpenRead(path);
        using var reader=new BinaryReader(file);
        if (file.Length<44 || file.Length>2_000_000 || channels<1 || reader.ReadUInt32()!=0x46464952 ||
            reader.ReadUInt32()!=file.Length-8 || reader.ReadUInt32()!=0x45564157)
            throw new InvalidDataException("Invalid RIFF/WAVE: "+path);
        bool validFormat=false;
        while (file.Position+8<=file.Length)
        {
            uint chunk=reader.ReadUInt32();
            uint size=reader.ReadUInt32();
            long next=file.Position+size+(size&1);
            if (next>file.Length) break;
            if (chunk==0x20746D66) // fmt
            {
                validFormat=size>=16 && reader.ReadUInt16()==1 && reader.ReadUInt16()==channels &&
                    reader.ReadUInt32()==frequency && reader.ReadUInt32()==frequency*2*channels &&
                    reader.ReadUInt16()==2*channels && reader.ReadUInt16()==16;
            }
            else if (chunk==0x61746164) // data
            {
                if (!validFormat || size==0 || size%(2*channels)!=0) break;
                var data=reader.ReadBytes((int)size);
                if (data.Length!=size) break;
                var pcm=new float[data.Length/2];
                for (int i=0;i<pcm.Length;i++)
                    pcm[i]=unchecked((short)(data[2*i] | (data[2*i+1]<<8)))/32768f;
                return pcm;
            }
            file.Position=next;
        }
        throw new InvalidDataException($"Expected {channels}-channel {frequency} Hz PCM16 WAV: {path}");
    }
}
