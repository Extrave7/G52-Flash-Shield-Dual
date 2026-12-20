using System.IO;
using UnityEngine;

namespace FlashShield.Plugin;

internal static class MotionC
{
    internal static readonly Vector3 ThirdEye=new(0,.21f,.03f);

    internal static Vector3 ThirdOrigin(Vector3 chest,Quaternion shieldFrame) => chest+shieldFrame*ThirdEye;

    // Vertical calibration is measured from the chest. Pitch it for height only,
    // so a low mounting position cannot turn into extra forward/back travel.
    internal static Vector3 ThirdDepthCorrection(Quaternion axes,Vector3 mount,float aim)
    {
        if (aim>=1) return Vector3.zero;
        var forward=Vector3.ProjectOnPlane(axes*Vector3.forward,Vector3.up).normalized;
        return forward*((mount.z-Vector3.Dot(axes*mount,forward))*(1-aim));
    }

    internal static Quaternion ShieldFrame(Quaternion rotation,float aim)
    {
        if (aim>=1) return rotation;
        var forward=rotation*Vector3.forward;
        float pitch=-Mathf.Asin(Mathf.Clamp(forward.y,-1,1))*Mathf.Rad2Deg;
        float correction=GuardMotion.ShieldPitch(pitch,aim)-pitch;
        if (Mathf.Abs(correction)<.001f) return rotation;
        var hinge=Vector3.Cross(Vector3.up,forward);
        return Quaternion.AngleAxis(correction,hinge.sqrMagnitude>.000001f ? hinge.normalized : rotation*Vector3.right)*rotation;
    }

    internal static Vector3 ThirdLowering(bool firstPerson,float run,float reload,float bashWeight)
    {
        if (firstPerson) return Vector3.zero;
        float amount=Mathf.Clamp01(Mathf.Max(run,reload))*(1-Mathf.Clamp01(bashWeight));
        return Vector3.down*(.23f*amount);
    }

    internal struct Pose
    {
        internal Vector3 Shield, Prop, Hand, Trim, LeftPole, RightPole;
        internal Quaternion ShieldRot, PropRot, HandRot, TrimRot;
    }

    private static readonly Pose[] frames = Read();
    private static Pose[] Read()
    {
#if UNITY_EDITOR
        using var stream = File.OpenRead("../Client/FlashShield.Plugin/MotionC.bin");
#else
        using var stream = typeof(MotionC).Assembly.GetManifestResourceStream("G52.MotionC");
#endif
        using var reader = new BinaryReader(stream!);
        if (reader.ReadUInt32() != 0x43323547 || stream!.Length != 4 + 480 * 136)
            throw new InvalidDataException("Invalid G52 C1 motion");
        Vector3 Point() => new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());
        Quaternion Turn() => new Quaternion(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()).normalized;
        var data = new Pose[481];
        for (int i=1; i<data.Length; i++)
            data[i] = new Pose {
                Shield=Point(), ShieldRot=Turn(), Prop=Point(), PropRot=Turn(),
                Hand=Point(), HandRot=Turn(), Trim=Point(), TrimRot=Turn(), LeftPole=Point(), RightPole=Point()
            };
        return data;
    }

    internal static Pose Sample(float frame)
    {
        frame = Mathf.Clamp(frame,1,479);
        int index = (int)frame;
        float t = frame-index;
        if (t<=0) return frames[index];
        int end=index+1;
        if (index==419)
        {
            if (t<.5f) end=480;
            else index=480;
            t=t<.5f ? t*2 : t*2-1;
        }
        var a=frames[index];
        var b=frames[end];
        return new Pose {
            Shield=Vector3.Lerp(a.Shield,b.Shield,t), ShieldRot=Quaternion.Slerp(a.ShieldRot,b.ShieldRot,t),
            Prop=Vector3.Lerp(a.Prop,b.Prop,t), PropRot=Quaternion.Slerp(a.PropRot,b.PropRot,t),
            Hand=Vector3.Lerp(a.Hand,b.Hand,t), HandRot=Quaternion.Slerp(a.HandRot,b.HandRot,t),
            Trim=Vector3.Lerp(a.Trim,b.Trim,t), TrimRot=Quaternion.Slerp(a.TrimRot,b.TrimRot,t),
            LeftPole=Vector3.Lerp(a.LeftPole,b.LeftPole,t), RightPole=Vector3.Lerp(a.RightPole,b.RightPole,t)
        };
    }

    // Original C1 timing for the third-person transfer.
    internal static float TransferFrame(float t)
    {
        if (t<=.30f) return Mathf.Lerp(193,262,t/.30f);
        if (t<=.463f) return Mathf.Lerp(262,289,Mathf.InverseLerp(.30f,.463f,t));
        if (t<=.526f) return Mathf.Lerp(289,290,Mathf.InverseLerp(.463f,.526f,t));
        if (t<=.704f) return Mathf.Lerp(291,321,Mathf.InverseLerp(.526f,.704f,t));
        if (t<=.726f) return Mathf.Lerp(321,333,Mathf.InverseLerp(.704f,.726f,t));
        return Mathf.Lerp(333,405,Mathf.InverseLerp(.726f,1,t));
    }

    internal sealed class Run
    {
        internal float Frame { get; private set; } = 1;
        internal float Weight => Frame<28 ? DrawPath.Ramp(Frame,1,7) : 1-DrawPath.Ramp(Frame,180,192);
        internal void Step(bool running, float dt)
        {
            float step = Mathf.Clamp(dt,0,.065f)*60;
            if (step<=0) return;
            if (Frame<28) Frame=Mathf.Max(1,Frame+(running ? step : -step));
            else if (Frame>=156) Frame+=running ? -step : step;
            else if (!running) Frame=156+step;
            else
            {
                Frame+=step;
                if (Frame>=156) Frame-=128;
            }
            if (Frame>=192) Frame=1;
        }
    }
}
