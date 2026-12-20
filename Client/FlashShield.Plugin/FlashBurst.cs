using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace FlashShield.Plugin;

// The shipped Lenses mesh has one independent quad per lamp, in shield space.
internal sealed class FlashBurst : IDisposable
{
    internal static readonly Vector3 Emitter=new(0,-.001398f,.098f);
    private const float Duration=.21f;
    private readonly GameObject root;
    private readonly Light light;
    private readonly Material? material;
    private readonly Mesh? mesh;
    private Transform? shield;
    private float started;
    internal bool Active => root && root.activeSelf;

    internal FlashBurst(Transform parent, Mesh lenses)
    {
        root=new GameObject("G52.Flash");
        root.SetActive(false);
        root.transform.SetParent(parent,false);
        light=root.AddComponent<Light>();
        light.type=LightType.Spot;
        light.range=FlashClock.Range;
        light.spotAngle=FlashClock.Cone;
        light.color=new Color(.92f,.97f,1);
        light.shadows=LightShadows.Hard;
        var shader=Shader.Find("Hidden/Internal-Colored");
        if (!shader) return;
        material=new Material(shader) { name="G52.Burst", hideFlags=HideFlags.HideAndDontSave, renderQueue=3000 };
        material.SetInt("_SrcBlend",(int)BlendMode.SrcAlpha);
        material.SetInt("_DstBlend",(int)BlendMode.One);
        material.SetInt("_Cull",(int)CullMode.Off);
        material.SetInt("_ZWrite",0);
        material.SetInt("_ZTest",(int)CompareFunction.LessEqual);
        mesh=BuildBloom(lenses);
        root.AddComponent<MeshFilter>().sharedMesh=mesh;
        var renderer=root.AddComponent<MeshRenderer>();
        renderer.sharedMaterial=material;
        renderer.shadowCastingMode=ShadowCastingMode.Off;
        renderer.receiveShadows=false;
        renderer.lightProbeUsage=LightProbeUsage.Off;
        renderer.reflectionProbeUsage=ReflectionProbeUsage.Off;
    }

    // Vertex alpha gives each lobe a hot core, a blue-white halo and tapered radial rays.
    private static Mesh BuildBloom(Mesh lenses)
    {
        var points=new List<Vector3>();
        var colors=new List<Color>();
        var indices=new List<int>();
        void Add(Vector3 point,Color tint)
        {
            indices.Add(points.Count);
            points.Add(point);
            colors.Add(tint);
        }
        var clear=new Color(.68f,.84f,1,0);
        var vertices=lenses.vertices;
        const int count=32;
        for (int lamp=0;lamp<vertices.Length;lamp+=4)
        {
            var center=(vertices[lamp]+vertices[lamp+1]+vertices[lamp+2]+vertices[lamp+3])*.25f;
            center+=Vector3.forward*.004f-Emitter;
            for (int i=0;i<count;i++)
            {
                float angle=2*Mathf.PI*i/count+lamp*.17f;
                float next=angle+2*Mathf.PI/count;
                var axis=new Vector3(Mathf.Cos(angle),Mathf.Sin(angle),0);
                var end=new Vector3(Mathf.Cos(next),Mathf.Sin(next),0);
                Add(center,Color.white);
                Add(center+axis*.024f,clear);
                Add(center+end*.024f,clear);
                Add(center,new Color(.74f,.9f,1,.105f));
                Add(center+axis*.32f,clear);
                Add(center+end*.32f,clear);
                if (i%4!=0) continue;
                float length=i%16==0 ? .49f : .24f;
                var side=new Vector3(-axis.y,axis.x,0)*.009f;
                Add(center+side,new Color(.86f,.95f,1,.35f));
                Add(center-side,new Color(.86f,.95f,1,.35f));
                Add(center+axis*length,clear);
            }
        }
        var result=new Mesh { name="G52.Bloom", hideFlags=HideFlags.HideAndDontSave };
        result.SetVertices(points);
        result.SetColors(colors);
        result.SetTriangles(indices,0);
        result.UploadMeshData(!Application.isEditor);
        return result;
    }

    internal void Play(Vector3 origin,Quaternion rotation,float now,Transform? anchor)
    {
        root.transform.SetPositionAndRotation(origin,rotation);
        shield=anchor;
        if (shield) Camera.onPreCull+=Follow;
        started=now;
        root.SetActive(true);
        Tick(now);
    }
    // Re-sample after the pre-skin IK and camera pass. Keep the pool outside the disposable rig.
    private void Follow(Camera camera) => Align();
    private void Align()
    {
        if (shield && shield!.gameObject.activeInHierarchy)
            root.transform.SetPositionAndRotation(shield.TransformPoint(Emitter),shield.rotation);
    }
    internal void Tick(float now)
    {
        if (!Active) return;
        float elapsed=now-started;
        if (elapsed>=Duration) { Stop(); return; }
        Align();
        float decay=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(.032f,Duration,elapsed));
        light.intensity=52*decay*decay;
        if (!material) return;
        material!.SetColor("_Color",new Color(1,1,1,decay));
    }
    internal void Stop()
    {
        Camera.onPreCull-=Follow;
        shield=null;
        if (Active) root.SetActive(false);
    }
    public void Dispose()
    {
        Stop();
        if (root) Object.Destroy(root);
        if (material) Object.Destroy(material);
        if (mesh) Object.Destroy(mesh);
    }
}
