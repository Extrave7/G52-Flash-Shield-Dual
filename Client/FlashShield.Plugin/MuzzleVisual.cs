using System;
using EFT;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace FlashShield.Plugin;

// A second view of one masked renderer, not a second emission. No EFT transforms,
// materials, particle systems or light parameters are ever written.
internal sealed class MuzzleVisual
{
    // Centre of the last ring of G52Rig/P12/Shell in the supplied visual bundle.
    private static readonly Vector3 Tip = new(0, .07944f, .186011f);
    private GameObject[]? jets;
    private MeshRenderer? original, copy, borrowed;
    private MeshFilter? originalMesh, copyMesh;
    private int retry, lastFrame = -1;
    private bool warned, reported;

    internal void Sync(Player.FirearmController fc, Transform prop)
    {
        // Multiple pose passes may correct the prop in one frame. Parenting carries
        // all later corrections, including wrist reach, without another FX update.
        if (lastFrame == Time.frameCount) return;
        lastFrame = Time.frameCount;
        try
        {
            var p = fc._player;
            if (!p || !(p.IsYourPlayer || p is HideoutPlayer) || p.PointOfView != EPointOfView.FirstPerson ||
                !ReferenceEquals(p.HandsController, fc) || !Plugin.IsDedicated(fc.Item))
            {
                Hide();
                return;
            }
            var effects = fc.Firearms?.FirearmsEffects;
            var current = effects ? effects!.Jets : null;
            if (!ReferenceEquals(current, jets))
            {
                Hide();
                jets = current;
                original = null;
                retry = 0;
            }
            if (current == null || current.Length == 0) return;
            if (!copy || !original || !originalMesh || !copyMesh)
            {
                Hide();
                if (Time.frameCount < retry) return;
                retry = Time.frameCount + 30;
                if (!Bind(effects!, current, prop))
                {
                    if (!warned) Debug.Log("G52 FX: waiting for a single native jet; no duplicate flash emitted.");
                    warned = true;
                    return;
                }
            }
            var src = original!;
            var mesh = originalMesh!.sharedMesh;
            var material = src.sharedMaterial;
            if (!src.enabled || !src.gameObject.activeInHierarchy ||
                !effects!.enabled || !mesh || mesh.vertexCount == 0 || !material)
            {
                Hide();
                return;
            }
            if (copyMesh!.sharedMesh != mesh) copyMesh.sharedMesh = mesh;
            if (copy!.sharedMaterial != material) copy.sharedMaterial = material;
            copy.gameObject.layer = prop.gameObject.layer;
            // Normally ShieldVisuals.Mask(Weapon_root) already owns this flag.
            // If EFT created the combined mesh later, borrow only that renderer.
            if (!src.forceRenderingOff)
            {
                borrowed = src;
                src.forceRenderingOff = true;
            }
            copy.enabled = src.forceRenderingOff;
            if (!reported && copy.enabled)
            {
                reported = true;
                Debug.Log($"G52 FX: first-person P12 jet, mask={(borrowed ? "local" : "existing")}, vertices={mesh.vertexCount}.");
            }
        }
        catch (Exception ex)
        {
            Hide();
            original = null;
            retry = Time.frameCount + 60;
            if (!warned) Debug.LogWarning("G52 FX: " + ex.Message);
            warned = true;
        }
    }

    private bool Bind(FirearmsEffects effects, GameObject[] current, Transform prop)
    {
        // 40743 rebuilds Jets when changing visual attachments. Only support the
        // stock single-jet layout; never mirror a separate front particle system.
        Transform? emitter = null;
        foreach (var node in current)
        {
            if (!node) continue;
            if (node.TryGetComponent<MuzzleParticlePivot>(out var particle) && particle._pivot == EMuzzleParticlePivot.Front) return false;
            if (!node.TryGetComponent<MuzzleJet>(out _)) continue;
            if (emitter) return false;
            emitter = node.transform;
        }
        if (!emitter) return false;
        var manager = effects.GetComponentInChildren<MuzzleManager>();
        if (!manager || !ReferenceEquals(manager.MuzzleJets, current) || !manager.Hierarchy) return false;
        // Match MuzzleManager.UpdateJetsAndFumes and MuzzleJet.FillJet: vertices
        // are baked in the mesh parent's space, with the jet along local -Y.
        var space = TransformTools.FindTransform(manager.Hierarchy, manager.MeshParentName) ?? manager.Hierarchy;
        var jet = space.Find(MuzzleJet.MeshName);
        if (!jet || !emitter!.IsChildOf(space) || !jet.TryGetComponent<MeshRenderer>(out var renderer) ||
            !jet.TryGetComponent<MeshFilter>(out var filter)) return false;
        Vector3 offset = TransformTools.GetPositionRelativeToParent(space, emitter);
        Quaternion basis = TransformTools.GetRotationRelativeToParent(space, emitter);
        Quaternion rotation = Quaternion.Euler(-90, 0, 0) * Quaternion.Inverse(basis);
        if (!copy)
        {
            var go = new GameObject("G52.Visual.Jet", typeof(MeshFilter), typeof(MeshRenderer));
            copy = go.GetComponent<MeshRenderer>();
            copy.enabled = false;
            copy.shadowCastingMode = ShadowCastingMode.Off;
            copy.receiveShadows = false;
            copy.allowOcclusionWhenDynamic = false;
            copyMesh = go.GetComponent<MeshFilter>();
        }
        var t = copy!.transform;
        t.SetParent(prop, false);
        t.localRotation = rotation;
        t.localPosition = Tip - rotation * offset;
        original = renderer;
        originalMesh = filter;
        return true;
    }

    private void Hide()
    {
        if (copy && copy!.enabled) copy.enabled = false;
        if (borrowed) borrowed!.forceRenderingOff = false;
        borrowed = null;
    }

    internal void Unbind()
    {
        Hide();
        if (copy) Object.Destroy(copy!.gameObject); // mesh and material belong to EFT
        original = copy = null;
        originalMesh = copyMesh = null;
        jets = null;
        lastFrame = -1;
        retry = 0;
    }
}
