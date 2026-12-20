using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

namespace FlashShield.Plugin;

// A raid-local mark list survives cosmetic rig rebuilds and switches between shields.
// Only the currently displayed item needs a texture. All marks share one draw call.
internal sealed class GlassMarks : IDisposable
{
    private const int Width=768, Height=336;
    private readonly Dictionary<string,List<Vector2>> hits=new(StringComparer.Ordinal);
    private readonly Mesh pane;
    private readonly Bounds bounds;
    private readonly Texture2D map;
    private readonly Material surface;
    private readonly Color32[] pixels=new Color32[Width*Height];
    private GameObject? overlay;
    private string? current;
    private int drawn;
    private static readonly Vector2[][] patterns=ReadPatterns();

    // Default G52 OBJ groups 3..9, projected onto the window and centered per fracture.
    private static Vector2[][] ReadPatterns()
    {
#if UNITY_EDITOR
        using var stream=File.OpenRead("../Client/FlashShield.Plugin/GlassPatterns.bin");
#else
        using var stream=typeof(GlassMarks).Assembly.GetManifestResourceStream("G52.GlassPatterns");
#endif
        using var reader=new BinaryReader(stream!);
        var result=new Vector2[7][];
        for (int i=0;i<result.Length;i++)
        {
            var points=new Vector2[reader.ReadInt32()];
            for (int j=0;j<points.Length;j++) points[j]=new Vector2(reader.ReadSingle(),reader.ReadSingle());
            result[i]=points;
        }
        return result;
    }

    internal GlassMarks(Transform shield)
    {
        var glass=shield.Find("Glass");
        var source=glass.GetComponent<MeshFilter>().sharedMesh;
        bounds=source.bounds;
        var vertices=source.vertices;
        var uv=new Vector2[vertices.Length];
        for (int i=0;i<uv.Length;i++) uv[i]=UV(vertices[i]);
        pane=Object.Instantiate(source);
        pane.name="G52.WindowMarks";
        pane.uv=uv;
        map=new Texture2D(Width,Height,TextureFormat.RGBA32,true) { wrapMode=TextureWrapMode.Clamp };
        surface=new Material(glass.GetComponent<MeshRenderer>().sharedMaterial) {
            name="G52.Fracture", mainTexture=map, color=Color.white, renderQueue=3001
        };
        surface.EnableKeyword("_EMISSION");
        surface.SetTexture("_EmissionMap",map);
        surface.SetColor("_EmissionColor",new Color(.37f,.39f,.4f));
        surface.SetFloat("_Glossiness",0);
        surface.SetFloat("_SpecularHighlights",0);
        surface.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
        surface.EnableKeyword("_GLOSSYREFLECTIONS_OFF");
    }

    private Vector2 UV(Vector2 position) => new(
        Mathf.InverseLerp(bounds.min.x,bounds.max.x,position.x),
        Mathf.InverseLerp(bounds.min.y,bounds.max.y,position.y));

    internal void Hit(string id,Vector2 point)
    {
        if (!hits.TryGetValue(id,out var list)) hits.Add(id,list=new List<Vector2>());
        list.Add(point);
    }

    internal void Hide()
    {
        if (overlay) overlay!.SetActive(false);
    }

    internal void Show(Transform shield,string id,int layer,bool hide)
    {
        if (hide || !hits.TryGetValue(id,out var list)) { Hide(); return; }
        if (!overlay)
        {
            overlay=new GameObject("G52.WindowMarks");
            overlay.AddComponent<MeshFilter>().sharedMesh=pane;
            var renderer=overlay.AddComponent<MeshRenderer>();
            renderer.sharedMaterial=surface;
            renderer.shadowCastingMode=ShadowCastingMode.Off;
            renderer.receiveShadows=false;
        }
        if (overlay!.transform.parent!=shield) overlay.transform.SetParent(shield,false);
        overlay.layer=layer;
        if (current!=id)
        {
            current=id;
            drawn=0;
            Array.Clear(pixels,0,pixels.Length);
        }
        if (drawn<list.Count)
        {
            for (int i=drawn;i<list.Count;i++) Stamp(list[i],i);
            map.SetPixels32(pixels);
            map.Apply(true,false);
            drawn=list.Count;
        }
        if (!overlay.activeSelf) overlay.SetActive(true);
    }

    private void Stamp(Vector2 hit,int index)
    {
        var uv=UV(hit);
        var center=new Vector2(uv.x*(Width-1),uv.y*(Height-1));
        var pattern=patterns[index%patterns.Length];
        float angle=index*2.39996f;
        float scale=.46f*Mathf.Sqrt(3f)*Width/bounds.size.x;
        var axis=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle))*scale;
        Vector2 Pixel(Vector2 v) => center+axis*v.x+new Vector2(-axis.y,axis.x)*v.y;
        for (int i=0;i<pattern.Length;i+=3)
        {
            var a=Pixel(pattern[i]);
            var b=Pixel(pattern[i+1]);
            var c=Pixel(pattern[i+2]);
            var min=Vector2.Min(a,Vector2.Min(b,c));
            var max=Vector2.Max(a,Vector2.Max(b,c));
            var tint=i%2==0 ? new Color32(215,232,239,155) : new Color32(174,210,228,144);
            for (int y=Mathf.Max(0,Mathf.FloorToInt(min.y));y<=max.y && y<Height;y++)
            for (int x=Mathf.Max(0,Mathf.FloorToInt(min.x));x<=max.x && x<Width;x++)
            {
                var p=new Vector2(x,y);
                bool side=Cross(a,b,p)>=0;
                if ((Cross(b,c,p)>=0)==side && (Cross(c,a,p)>=0)==side && pixels[y*Width+x].a<tint.a)
                    pixels[y*Width+x]=tint;
            }
        }
        var rng=new System.Random(527+index);
        for (int ray=0;ray<10;ray++)
        {
            float theta=angle+ray*.62832f+(float)rng.NextDouble()*.3f;
            var direction=new Vector2(Mathf.Cos(theta),Mathf.Sin(theta));
            var normal=new Vector2(-direction.y,direction.x);
            var start=center+direction*19;
            int segments=rng.Next(3,7);
            for (int step=0;step<segments;step++)
            {
                var end=start+direction*rng.Next(10,18)+normal*rng.Next(-6,7);
                Stroke(start,end,step<2 ? 1.9f : 1.3f);
                if (step==1 || step==4)
                    Stroke(end,end+direction*rng.Next(8,20)+normal*(rng.Next(2)==0 ? -12 : 12),1.1f);
                start=end;
            }
        }
        int cx=Mathf.RoundToInt(center.x),cy=Mathf.RoundToInt(center.y);
        for (int y=Mathf.Max(0,cy-22);y<=cy+22 && y<Height;y++)
        for (int x=Mathf.Max(0,cx-22);x<=cx+22 && x<Width;x++)
        {
            int sq=(x-cx)*(x-cx)+(y-cy)*(y-cy);
            if (sq<=243) pixels[y*Width+x]=new Color32(212,237,249,77);
            else if (sq<=468 && pixels[y*Width+x].a<215) pixels[y*Width+x]=new Color32(230,240,244,215);
        }
    }

    private void Stroke(Vector2 a,Vector2 b,float radius)
    {
        var delta=b-a;
        var min=Vector2.Min(a,b)-Vector2.one*radius;
        var max=Vector2.Max(a,b)+Vector2.one*radius;
        for (int y=Mathf.Max(0,Mathf.FloorToInt(min.y));y<=max.y && y<Height;y++)
        for (int x=Mathf.Max(0,Mathf.FloorToInt(min.x));x<=max.x && x<Width;x++)
        {
            var offset=new Vector2(x,y)-a;
            float t=Mathf.Clamp01(Vector2.Dot(offset,delta)/delta.sqrMagnitude);
            float distance=(offset-t*delta).magnitude;
            byte alpha=(byte)(232*Mathf.Clamp01(radius-distance));
            if (alpha>pixels[y*Width+x].a) pixels[y*Width+x]=new Color32(237,249,255,alpha);
        }
    }

    private static float Cross(Vector2 a,Vector2 b,Vector2 p) => (b.x-a.x)*(p.y-a.y)-(b.y-a.y)*(p.x-a.x);

    public void Dispose()
    {
        hits.Clear();
        Hide();
        if (overlay) Object.Destroy(overlay);
        Object.Destroy(surface);
        Object.Destroy(map);
        Object.Destroy(pane);
    }
}
