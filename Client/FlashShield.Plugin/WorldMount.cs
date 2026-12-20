using System.Collections.Generic;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace FlashShield.Plugin;

internal sealed partial class ShieldVisuals
{
    // Per visual rig. Never reparent the player's bones, the pooled slot model or the visible shield.
    private sealed class WorldMount
    {
        // Body +Z and +Y expressed in bone space, measured from the game's Root_Joint bind pose.
        // Spine3 is below shoulder IK. Use a fixed virtual chest pivot rather than sampling both shoulders.
        private static readonly Quaternion SpineBasis = Quaternion.LookRotation(
            new Vector3(-.158f,.987f,.011f), new Vector3(-.987f,-.157f,-.009f));
        private static readonly Quaternion RibBasis = Quaternion.LookRotation(
            new Vector3(-.430f,.642f,.635f), new Vector3(-.887f,-.431f,-.164f));
        private static readonly Vector3 ChestFromSpine = new(-.001f,.206f,.033f);
        private Transform? anchor;
        private int lastBack = -1;
        private Vector3 localPivot, startPivot;
        private Quaternion localFrame, startFrame;
        private float startDepth;
        private bool snapFrame;
        private Item? pack;
        private bool measured;
        private float depth, targetDepth;
        private readonly List<Renderer> parts = new();
        private GameObject? proxy;
        private Transform? source;
        private readonly List<Material> copies = new();
        private bool disposed;

        private static void Torso(Transform bone, bool spine, out Vector3 pivot, out Quaternion frame)
        {
            frame = bone.rotation * (spine ? SpineBasis : RibBasis);
            pivot = bone.position + (spine ? frame * ChestFromSpine : Vector3.zero);
        }

        internal void Back(Player player, Transform chest, Transform shield, Vector3 offset, Quaternion angles)
        {
            if (disposed || !player || !chest || !shield) return;
            if (proxy && proxy!.activeSelf) proxy.SetActive(false);
            var spine = player.PlayerBones?.Spine3?.Original;
            var bone = spine ? spine! : chest;
            Torso(bone, spine, out var pivot, out var frame);
            var actor = ((Component)player).transform;
            var inverse = Quaternion.Inverse(actor.rotation);
            int now = Time.frameCount;
            bool snap = lastBack < 0 || now - lastBack > 1 || bone != anchor;
            if (snap || now != lastBack)
            {
                startPivot = localPivot; startFrame = localFrame; startDepth = depth; snapFrame = snap;
                UpdatePack(player, frame * Vector3.forward);
                anchor = bone;
                lastBack = now;
            }
            // Re-evaluate the final spine after player LateUpdate without advancing smoothing twice.
            float dt = Mathf.Clamp(Time.deltaTime, 0, .08f);
            float k = snapFrame ? 1f : 1f - Mathf.Exp(-18f * dt);
            localPivot = Vector3.Lerp(startPivot, inverse * (pivot - actor.position), k);
            localFrame = snapFrame ? inverse * frame : Quaternion.Slerp(startFrame, inverse * frame, k);
            depth = snapFrame ? targetDepth : Mathf.Lerp(startDepth, targetDepth, 1f - Mathf.Exp(-9f * dt));
            var axes = actor.rotation * localFrame;
            offset.z -= depth;
            shield.SetPositionAndRotation(actor.position + actor.rotation * localPivot + axes * offset, axes * angles);
        }

        private void UpdatePack(Player player, Vector3 forward)
        {
            var body = player.PlayerBody;
            if (!body || body.Equipment == null) return;
            var current = body.Equipment.GetSlot(EquipmentSlot.Backpack)?.ContainedItem;
            if (!ReferenceEquals(current, pack))
            {
                pack = current;
                measured = false;
                targetDepth = current == null ? 0f : .10f;
            }
            if (current == null || measured) return;
            var slot = body.GetSlotViewByItem(current);
            if (slot == null || !ReferenceEquals(slot._item, current) || slot.LoadingJob?.IsCompleted == false || !slot.Model) return;
            // Project local boxes once, not the pose-dependent world AABB every frame. Reject broad
            // skinned bounds (often the entire body) and keep the provisional depth if no mesh fits.
            float thickness = 0;
            slot.Model.GetComponentsInChildren(true, parts);
            foreach (var r in parts)
            {
                if (!r || r is not (MeshRenderer or SkinnedMeshRenderer)) continue;
                var e = r.localBounds.extents;
                var d = r.localToWorldMatrix.transpose.MultiplyVector(forward);
                float span = 2 * (Mathf.Abs(d.x)*e.x + Mathf.Abs(d.y)*e.y + Mathf.Abs(d.z)*e.z);
                if (span >= .07f && span <= .62f) thickness = Mathf.Max(thickness, span);
            }
            parts.Clear();
            if (thickness > 0) targetDepth = Mathf.Clamp(thickness - .125f, .04f, .26f);
            measured = true;
        }

        internal void Shadow(Player player, Transform shield, bool show, int layer)
        {
            if (disposed) return;
            var spine = player && show ? player.PlayerBones?.Spine3?.Original : null;
            var bone = spine ? spine : player && show ? player.PlayerBones?.Ribcage?.Original : null;
            if (!show || !shield || !bone || !shield.gameObject.activeInHierarchy || layer < 0 || layer > 31)
            {
                if (proxy && proxy!.activeSelf) proxy.SetActive(false);
                return;
            }
            if (!proxy || source != shield) CreateProxy(shield);
            var root = proxy!;
            if (root.layer != layer)
            {
                root.layer = layer;
                for (int i=0; i<root.transform.childCount; i++) root.transform.GetChild(i).gameObject.layer = layer;
            }
            Torso(bone!, spine, out var pivot, out var axes);
            // Retain the actual roll, stance and wall tuck, but bound the cast to the torso even if
            // the first-person camera is displaced. No extra light, collider or visible renderer.
            var delta = Quaternion.Inverse(axes) * (shield.position - pivot);
            delta.x = Mathf.Clamp(delta.x, -.36f, .32f);
            delta.y = Mathf.Clamp(delta.y, -.54f, .08f);
            delta.z = Mathf.Clamp(delta.z, .16f, .62f);
            root.transform.SetPositionAndRotation(pivot + axes * delta, shield.rotation);
            if (!root.activeSelf) root.SetActive(true);
        }

        private void CreateProxy(Transform shield)
        {
            ReleaseProxy();
            source = shield;
            proxy = new GameObject("G52.WorldShadow");
            proxy.SetActive(false);
            // A sibling under our own rig: not included when scanning shield children or in character masks.
            proxy.transform.SetParent(shield.parent, false);
            proxy.transform.localScale = shield.localScale;
            foreach (var r in shield.GetComponentsInChildren<MeshRenderer>(true))
            {
                var mesh = r.GetComponent<MeshFilter>()?.sharedMesh;
                var mat = r.sharedMaterial;
                // G52 has one material per part. Fail closed on mixed/unknown meshes; never cast the glass.
                if (!r.enabled || !mesh || mesh!.subMeshCount != 1 || !mat || !mat.shader ||
                    mat.GetTag("RenderType",false) == "Transparent" || (mat.HasProperty("_ZWrite") && mat.GetFloat("_ZWrite") < .5f) ||
                    (mat.HasProperty("_Mode") && mat.GetFloat("_Mode") >= 2)) continue;
                if (mat.renderQueue > 2500)
                {
                    // The local decal-isolation copy is still opaque, but moved into queue 2501.
                    if (mat.renderQueue != 2501 || !mat.name.EndsWith(".G52Forward", System.StringComparison.Ordinal)) continue;
                    mat = new Material(mat) { renderQueue = 2000 };
                    copies.Add(mat);
                }
                var node = new GameObject(r.name + ".Cast");
                node.transform.SetParent(proxy.transform, false);
                node.transform.localPosition = shield.InverseTransformPoint(r.transform.position);
                node.transform.localRotation = Quaternion.Inverse(shield.rotation) * r.transform.rotation;
                node.transform.localScale = (shield.worldToLocalMatrix * r.localToWorldMatrix).lossyScale;
                node.AddComponent<MeshFilter>().sharedMesh = mesh;
                var cast = node.AddComponent<MeshRenderer>();
                cast.sharedMaterial = mat;
                cast.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
                cast.receiveShadows = false;
                cast.allowOcclusionWhenDynamic = false;
            }
        }

        private void ReleaseProxy()
        {
            if (proxy) { proxy!.SetActive(false); Object.Destroy(proxy); }
            proxy = null;
            source = null;
            foreach (var mat in copies) if (mat) Object.Destroy(mat);
            copies.Clear();
        }

        internal void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ReleaseProxy();
            parts.Clear();
            pack = null;
            anchor = null;
        }
    }
}
