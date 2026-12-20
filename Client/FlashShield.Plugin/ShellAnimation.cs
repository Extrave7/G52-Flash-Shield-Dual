using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FlashShield.Plugin;

// Private render geometry only. Keep the original material, UVs and vertex normals on every island.
internal sealed class ShellAnimation : IDisposable
{
    private readonly Mesh[] parts = new Mesh[4];
    private readonly Transform[] nodes = new Transform[4];
    internal bool Ready { get; private set; }
    internal void Create(Transform prop)
    {
        var shell = prop.Find("Shell");
        if (!shell) return;
        var filter = shell.GetComponent<MeshFilter>();
        var src = filter.sharedMesh;
        if (!src || !src.isReadable || src.subMeshCount != 1 || src.vertexCount != 5076) return;
        var index = src.triangles;
        uint hash=0;
        foreach (int i in index) hash=unchecked(hash*31+(uint)i);
        if (index.Length != 3344*3 || hash != ShellMap.Hash) return;
        var table = Convert.FromBase64String(ShellMap.Data);
        var groups = new List<int>[4];
        for (int i=0;i<4;i++) groups[i]=new List<int>();
        for (int t=0;t<index.Length/3;t++)
        {
            var group = groups[(table[t/4] >> (2*(t%4))) & 3];
            for(int j=0;j<3;j++) group.Add(index[3*t+j]);
        }
        var mat = shell.GetComponent<MeshRenderer>().sharedMaterial;
        for(int i=0;i<4;i++)
        {
            var part = parts[i] = Object.Instantiate(src);
            part.name = "G52.Visual."+i;
            part.SetTriangles(groups[i],0,false);
            if(i==0) continue;
            var go = new GameObject(part.name);
            nodes[i]=go.transform;
            nodes[i].SetParent(shell,false);
            go.AddComponent<MeshFilter>().sharedMesh = part;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
        }
        filter.sharedMesh = parts[0];
        Ready=true;
    }
    private void Pivot(int i, Vector3 center, float angle)
    {
        var q = Quaternion.AngleAxis(angle,Vector3.right);
        nodes[i].localRotation=q;
        nodes[i].localPosition=center-q*center;
    }
    internal void Pose(float cycle, float curl, float accent)
    {
        if (!Ready || !nodes[1] || !nodes[2] || !nodes[3]) return;
        nodes[1].localPosition = new Vector3(0,0,-.031f*cycle);
        Pivot(2,new Vector3(0,.049f,.073f),15*curl);
        Pivot(3,new Vector3(0,.051f,-.015f),-26*accent);
    }
    public void Dispose()
    {
        Ready=false;
        foreach(var mesh in parts) if (mesh) Object.Destroy(mesh);
    }
}
