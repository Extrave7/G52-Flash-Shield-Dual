using System;
using System.IO;
using System.Numerics;

namespace FlashShield;

public enum Surface { Miss, Body, Glass }

// The same indexed triangles as the supplied static art, in rig space. No physics layer changes.
public static class ShieldMesh
{
    private static readonly Triangle[] Frame = Read("G52.Frame"), Glass = Read("G52.Glass");
    private readonly struct Triangle
    {
        public readonly Vector3 A, AB, AC;
        public Triangle(Vector3 a, Vector3 b, Vector3 c) { A = a; AB = b-a; AC = c-a; }
    }

    private static Triangle[] Read(string name)
    {
        using var stream = typeof(ShieldMesh).Assembly.GetManifestResourceStream(name) ?? throw new InvalidDataException(name);
        using var reader = new BinaryReader(stream);
        int n = reader.ReadInt32(), indices = reader.ReadInt32();
        if (n <= 0 || n > 65535 || indices <= 0 || indices % 3 != 0 || stream.Length != 8L + n*32L + indices*2L)
            throw new InvalidDataException(name);
        var points = new Vector3[n];
        for (int i = 0; i < n; ++i)
        {
            points[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            stream.Position += 20;
        }
        var result = new Triangle[indices/3];
        Vector3 Next() => points[reader.ReadUInt16()];
        for (int i=0; i<result.Length; ++i) result[i] = new Triangle(Next(), Next(), Next());
        return result;
    }

    // From the reported body contact back toward the source. Keep the outermost contact.
    public static Surface Trace(Vector3 contact, Vector3 reverse, float limit, out Vector3 point)
    {
        point = default;
        if (!(reverse.Z > 0 && reverse.LengthSquared() > .99f && reverse.LengthSquared() < 1.01f &&
              limit > 0 && limit < float.PositiveInfinity && contact.LengthSquared() < 9)) return Surface.Miss;
        float best = .001f;
        Surface surface = Surface.Miss;
        void Scan(Triangle[] triangles, Surface part)
        {
            foreach (ref readonly var t in triangles.AsSpan())
            {
                var p = Vector3.Cross(reverse, t.AC);
                float det = Vector3.Dot(t.AB, p);
                if (Math.Abs(det) < 1e-10f) continue;
                var d = contact - t.A;
                float u = Vector3.Dot(d,p) / det;
                if (u < -1e-5f || u > 1.00001f) continue;
                var q = Vector3.Cross(d, t.AB);
                float v = Vector3.Dot(reverse,q) / det;
                if (v < -1e-5f || u+v > 1.00001f) continue;
                float distance = Vector3.Dot(t.AC,q) / det;
                if (distance > best && distance < limit) { best = distance; surface = part; }
            }
        }
        Scan(Frame, Surface.Body);
        Scan(Glass, Surface.Glass);
        if (surface != Surface.Miss) point = contact + best*reverse;
        return surface;
    }
}
