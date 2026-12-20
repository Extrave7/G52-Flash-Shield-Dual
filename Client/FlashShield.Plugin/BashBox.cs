using UnityEngine;

namespace FlashShield.Plugin;

internal readonly struct BashBox
{
    internal readonly Vector3 Center, HalfSize, Forward;
    internal readonly Quaternion Rotation;
    internal const float Reach = .5f;

    // Host reconstruction uses the verified Frame dimensions, independent of remote render visibility.
    internal BashBox(Vector3 center,Quaternion rotation)
    {
        Center=center;
        Rotation=rotation.normalized;
        Forward=Rotation*Vector3.forward;
        HalfSize=new Vector3(.345f,.5445f,.0835f);
    }

    internal BashBox(Transform shield, MeshFilter panel)
    {
        var bounds=panel.sharedMesh.bounds;
        var mesh=panel.transform;
        Rotation=shield.rotation;
        Forward=shield.forward;
        Center=mesh.TransformPoint(bounds.center)+Forward*Reach;
        // Transform the three actual mesh half-axes into the animated shield frame.
        var local=shield.worldToLocalMatrix*mesh.localToWorldMatrix;
        var size=bounds.extents;
        HalfSize=Abs(local.MultiplyVector(Vector3.right*size.x))+
            Abs(local.MultiplyVector(Vector3.up*size.y))+Abs(local.MultiplyVector(Vector3.forward*size.z));
    }

    private static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x),Mathf.Abs(v.y),Mathf.Abs(v.z));

    internal Collider[] Contacts(int mask)
    {
        // Include the swept space up to the offset box so a touching actor cannot fall in a gap.
        var halfTravel=Vector3.forward*(Reach*.5f);
        return Physics.OverlapBox(Center-Rotation*halfTravel, HalfSize+halfTravel, Rotation, mask, QueryTriggerInteraction.Collide);
    }
}
