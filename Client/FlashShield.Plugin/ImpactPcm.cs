using System;
using System.IO;

namespace FlashShield.Plugin;

// Six mono transients plus a stereo rumble. Preserve stereo channel order and frame count.
internal sealed class ImpactPcm
{
    internal const string Prefix = "CSM_S_Bullet_Impact_BallisticShield_";
    internal readonly float[] Samples;
    internal readonly int Channels, Peak, Frequency=48000;
    internal int Frames => Samples.Length / Channels;

    internal ImpactPcm(float[] samples,int channels=1,int frequency=48000)
    {
        Samples=samples;
        Channels=channels;
        Frequency=frequency;
        if (Frames<128) throw new InvalidDataException("Short action clip");
        for (int i=1;i<samples.Length;i++)
            if (Math.Abs(samples[i])>Math.Abs(samples[Peak])) Peak=i;
        if (samples[Peak]==0) throw new InvalidDataException("Silent action clip");
    }

    internal ImpactPcm(string path, bool bass)
    {
        Channels = bass ? 2 : 1;
        if (!bass) Samples = Wav.Decode(path);
        else
        {
            using var file = File.OpenRead(path);
            using var r = new BinaryReader(file);
            if (file.Length <= 44 || file.Length > 2_000_000 || file.Length % 4 != 0 ||
                r.ReadUInt32() != 0x46464952 || r.ReadUInt32() != file.Length - 8 ||
                r.ReadUInt32() != 0x45564157 || r.ReadUInt32() != 0x20746D66 ||
                r.ReadUInt32() != 16 || r.ReadUInt16() != 1 || r.ReadUInt16() != 2 ||
                r.ReadUInt32() != 48000 || r.ReadUInt32() != 192000 ||
                r.ReadUInt16() != 4 || r.ReadUInt16() != 16 ||
                r.ReadUInt32() != 0x61746164 || r.ReadUInt32() != file.Length - 44)
                throw new InvalidDataException("Expected stereo 48 kHz PCM16 rumble");
            Samples = new float[(file.Length - 44) / 2];
            for (int i = 0; i < Samples.Length; i++) Samples[i] = r.ReadInt16() / 32768f;
        }
        if (Frames < 128) throw new InvalidDataException("Short impact clip");
        for (int i = 1; i < Samples.Length; ++i)
            if (Math.Abs(Samples[i]) > Math.Abs(Samples[Peak])) Peak = i;
        float peak = Math.Abs(Samples[Peak]);
        if (!(peak > 0)) throw new InvalidDataException("Silent impact clip");
        // First-person mix. The positional voice has its own lower gain.
        float gain = (bass ? .42f : .48f) / peak;
        for (int i = 0; i < Samples.Length; ++i) Samples[i] *= gain;
    }
}
