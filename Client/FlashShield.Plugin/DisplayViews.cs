using System;
using System.Collections.Generic;
using BepInEx.Logging;
using EFT;
using EFT.AssetsManager;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FlashShield.Plugin;

// Neither of these consumers is an EFT.Player. Keep the art outside the native
// hierarchy: pool traversal, loot bounds and the menu's animator must not see it.
internal static class DisplayViews
{
    private static ManualLogSource? logger;
    private static Func<GameObject?>? source;
    private static readonly List<View> views = new();
    private static readonly HashSet<string> notices = new();

    internal static void Install(Harmony harmony, ManualLogSource log, Func<GameObject?> prefab)
    {
        logger = log;
        source = prefab;
        void Hook(Type owner, string name, string handler, bool after, params Type[] parameters)
        {
            var method = AccessTools.DeclaredMethod(owner, name, parameters) ?? throw new MissingMethodException(owner.FullName, name);
            var patch = new HarmonyMethod(typeof(DisplayViews), handler);
            if (after) harmony.Patch(method, postfix: patch);
            else harmony.Patch(method, prefix: patch);
        }
        // Attach all release paths before enabling each producer independently.
        try
        {
            Hook(typeof(PlayerModelLoader), nameof(PlayerModelLoader.Clear), nameof(ClearMenu), false);
            Hook(typeof(PlayerBody.SlotView), "DestroyCurrentModel", nameof(ClearSlot), false);
            Hook(typeof(MenuPlayerPoser), nameof(MenuPlayerPoser.LateUpdate), nameof(AfterPose), true);
            Hook(typeof(PlayerModelLoader), nameof(PlayerModelLoader.CreateWeapon), nameof(Menu), true,
                typeof(float), typeof(bool), typeof(Item), typeof(int));
            log.LogInfo("G52 menu display attached");
        }
        catch (Exception e) { Warn("menu hook", e); }
        try
        {
            Hook(typeof(LootItem), nameof(LootItem.OnReturnToPool), nameof(ClearLoot), false, typeof(AssetPoolObject));
            Hook(typeof(LootItem), nameof(LootItem.Kill), nameof(ClearLoot), false);
            Hook(typeof(LootItem), nameof(LootItem.Init), nameof(Loot), true, typeof(Item), typeof(string),
                typeof(GameWorld), typeof(bool), typeof(MongoID[]), typeof(string), typeof(bool));
            log.LogInfo("G52 ground display attached");
        }
        catch (Exception e) { Warn("loot hook", e); }
    }

    private static void Warn(string key, Exception e)
    {
        if (notices.Add(key)) logger?.LogWarning($"G52 display {key}: {e}");
    }

    private static void Menu(PlayerModelLoader __instance, Item __2)
    {
        ClearMenu(__instance);
        try
        {
            if (source == null || !__instance.ModelPlayerPoser || !__instance.PlayerBody) return;
            bool held = Plugin.IsG52(__2);
            var equipment = __instance.PlayerBody.Equipment;
            var item = held ? __2 : equipment?.GetSlot(EquipmentSlot.FirstPrimaryWeapon)?.ContainedItem;
            if (!Plugin.IsG52(item)) item = equipment?.GetSlot(EquipmentSlot.SecondPrimaryWeapon)?.ContainedItem;
            if (!Plugin.IsG52(item)) return;
            var prefab = source();
            if (!prefab) return;
            var view = new View(prefab!, item!, held ? Display.Hand : Display.Back)
            {
                Loader = __instance, Poser = __instance.ModelPlayerPoser,
                Prop = held ? __instance._weaponPrefab : null
            };
            views.Add(view);
            Refresh(views.Count - 1);
        }
        catch (Exception e) { Warn("menu", e); }
    }

    // The menu solves its wrists in LateUpdate, possibly after Plugin.LateUpdate.
    private static void AfterPose(MenuPlayerPoser __instance)
    {
        for (int i = views.Count - 1; i >= 0; --i)
            if (ReferenceEquals(views[i].Poser, __instance)) { Refresh(i); break; }
    }

    private static void Loot(LootItem __instance, Item __0)
    {
        ClearLoot(__instance);
        try
        {
            if (source == null || !Plugin.IsG52(__0) || !ReferenceEquals(__instance.Item, __0)) return;
            var prefab = source();
            if (!prefab) return;
            // Init precedes SetShift, the rigidbody and MakeVisible. Defer to Tick.
            views.Add(new View(prefab!, __0, Display.Ground) { Drop = __instance });
        }
        catch (Exception e) { Warn("loot", e); }
    }

    private static void ClearMenu(PlayerModelLoader __instance) => Release(__instance);
    private static void ClearLoot(LootItem __instance) => Release(__instance);
    private static void ClearSlot(PlayerBody.SlotView __instance)
    {
        // CreateItemAsync also calls DestroyCurrentModel immediately BEFORE first
        // assignment. Release the renderer lease, not the menu's pending view.
        for (int i = views.Count - 1; i >= 0; --i)
        {
            if (!ReferenceEquals(views[i].Slot, __instance)) continue;
            try { views[i].ReleaseModel(); }
            catch (Exception e) { Warn("slot cleanup", e); Remove(i); }
        }
    }

    private static void Release(object owner)
    {
        for (int i = views.Count - 1; i >= 0; --i)
        {
            var v = views[i];
            if (ReferenceEquals(owner, v.Loader) || ReferenceEquals(owner, v.Drop)) Remove(i);
        }
    }

    internal static void Tick()
    {
        for (int i = views.Count - 1; i >= 0; --i) Refresh(i);
    }

    private static void Refresh(int i)
    {
        try { if (views[i].Update()) return; }
        catch (Exception e) { Warn("update", e); }
        Remove(i);
    }

    private static void Remove(int i)
    {
        var v = views[i];
        views.RemoveAt(i);
        try { v.Dispose(); }
        catch (Exception e) { Warn("cleanup", e); }
    }

    internal static void Dispose()
    {
        source = null;
        while (views.Count > 0) Remove(views.Count - 1);
        notices.Clear();
        logger = null;
    }

    private enum Display { Hand, Back, Ground }

    private sealed class View
    {
        internal PlayerModelLoader? Loader;
        internal MenuPlayerPoser? Poser;
        internal WeaponPrefab? Prop;
        internal PlayerBody.SlotView? Slot;
        internal LootItem? Drop;
        private readonly Item item;
        private readonly Display display;
        private readonly GameObject root;
        private readonly Transform pistol;
        private readonly Transform[] nodes;
        private readonly List<Renderer> masked = new();
        private Transform? original;
        private Renderer[] renderers = Array.Empty<Renderer>();
        private int layer = -1, nextScan;
        private bool settled;
        private Vector3 lastPosition;
        private Quaternion lastRotation;

        internal View(GameObject prefab, Item item, Display display)
        {
            this.item = item;
            this.display = display;
            root = Object.Instantiate(prefab);
            try
            {
                root.SetActive(false);
                root.name = "G52.Display." + display;
                // The loading-screen poser can outlive the scene it was created in.
                // Menu ownership is tracked by Loader/Poser above, not the active scene.
                if (display != Display.Ground) Object.DontDestroyOnLoad(root);
                root.transform.localScale = Vector3.one;
                var shield = root.transform.Find("Shield");
                shield.localPosition = Vector3.zero;
                shield.localRotation = Quaternion.identity;
                shield.gameObject.SetActive(true);
                pistol = root.transform.Find("P12");
                pistol.gameObject.SetActive(display != Display.Back && Plugin.IsDedicated(item));
                if (display == Display.Ground)
                {
                    // Rest on the upper face inside the outline, not beside the pickup point.
                    pistol.localPosition = new Vector3(.135f, -.18f, .125f);
                    pistol.localRotation = Quaternion.Euler(0, 90, -16);
                }
                nodes = root.GetComponentsInChildren<Transform>(true);
            }
            catch { Object.Destroy(root); throw; }
        }

        internal bool Update()
        {
            if (!root) return false;
            if (display == Display.Ground)
            {
                if (!Drop || !ReferenceEquals(Drop!.Item, item)) return false;
                if (!Drop.gameObject.activeInHierarchy) return Hide();
                PlaceDrop(Drop);
                return Show(Drop.transform);
            }
            if (!Poser || Loader == null || Loader.ModelPlayerPoser != Poser || !Loader.PlayerBody) return false;
            if (!Poser!.gameObject.activeInHierarchy) return Hide();
            bool held = display == Display.Hand;
            Transform target;
            if (held)
            {
                if (!Prop || Loader._weaponPrefab != Prop || !Prop!.transform.IsChildOf(Poser.transform)) return false;
                target = Prop._objectInstance ? Prop._objectInstance.transform : Prop.transform;
                if (!target.IsChildOf(Prop.transform)) return false;
            }
            else
            {
                Slot ??= Loader.PlayerBody.GetSlotViewByItem(item);
                if (Slot == null || Slot.LoadingJob?.IsCompleted == false || !Slot.Model) return Hide();
                if (!ReferenceEquals(Slot._item, item) || !Slot.Model.transform.IsChildOf(Poser.transform)) return false;
                target = Slot.Model.transform;
            }
            if (!target.gameObject.activeInHierarchy || !PlaceMenu(Poser, held)) return Hide();
            return Show(target);
        }

        private bool PlaceMenu(MenuPlayerPoser poser, bool held)
        {
            var bones = poser.PBones;
            if (!bones) return false;
            var chest = bones.Ribcage?.Original;
            if (!chest) return false;
            var axes = poser.transform.rotation;
            var left = bones.LeftShoulder?.Original;
            var right = bones.RightShoulder?.Original;
            var pelvis = bones.Pelvis?.Original;
            if (left && right && pelvis)
            {
                var up = chest!.position - pelvis!.position;
                var front = Vector3.Cross(right!.position - left!.position, up);
                if (front.sqrMagnitude > .00001f) axes = Quaternion.LookRotation(front, up);
            }
            var scale = Mathf.Abs(poser.transform.lossyScale.y);
            if (scale < .0001f) return false;
            root.transform.localScale = Vector3.one * scale;
            if (!held)
            {
                root.transform.SetPositionAndRotation(chest!.position + axes * (new Vector3(0, -.095f, -.31f) * scale),
                    axes * Quaternion.Euler(0, 180, 0));
                return true;
            }
            // Own display pose: lean outward from the left wrist, leaving the face
            // and the other hand clear. No animator parameters or IK targets are changed.
            var offset = new Vector3(-.22f, -.23f, .415f);
            if (bones.LeftPalm)
            {
                var palm = Quaternion.Inverse(axes) * (bones.LeftPalm.position - chest!.position) / scale;
                offset.x = Mathf.Clamp(palm.x + .028f, -.34f, -.145f);
                offset.y = Mathf.Clamp(palm.y - .135f, -.35f, -.19f);
                offset.z = Mathf.Clamp(palm.z + .085f, .34f, .56f);
            }
            root.transform.SetPositionAndRotation(chest!.position + axes * (offset * scale), axes * Quaternion.Euler(-6, -16, 9));
            if (pistol.gameObject.activeSelf)
            {
                var links = Prop!.Hierarchy;
                var anchor = links && links.Transforms != null ? links.GetTransformOutOfRangeSafe(ECharacterWeaponBones.weapon) : null;
                if (anchor && anchor!.IsChildOf(Prop.transform))
                {
                    var rotation = Quaternion.LookRotation(-anchor.up, anchor.forward);
                    var pivot = anchor.TransformPoint(new Vector3(0, -.4395f, .0349f));
                    pistol.SetPositionAndRotation(pivot - rotation * (new Vector3(0, .09793f, -.017f) * scale), rotation);
                }
                else if (bones.RightPalm) pistol.SetPositionAndRotation(bones.RightPalm.position, axes);
                else return false;
            }
            return true;
        }

        private void PlaceDrop(LootItem drop)
        {
            var t = drop.transform;
            var position = t.position;
            var rotation = t.rotation;
            if (drop.IsPhysicsOn)
            {
                settled = false;
                root.transform.SetPositionAndRotation(position, rotation * Quaternion.Euler(-90, 0, 0));
                return;
            }
            if (settled && lastPosition == position && lastRotation == rotation) return;
            settled = true;
            lastPosition = position;
            lastRotation = rotation;
            // One short terrain query on settling (and if repositioned). The supplied
            // frame reaches z=-.07533; its +Z face and window point away from the floor.
            var normal = Vector3.up;
            var centre = position + Vector3.up * .053f;
            if (Physics.Raycast(position + Vector3.up * .16f, Vector3.down, out var hit, .38f,
                LayersMaskController.HighPolyWithTerrainMask, QueryTriggerInteraction.Ignore) && hit.normal.y > .4f)
            {
                normal = hit.normal;
                centre = hit.point + normal * .079f;
            }
            var heading = Vector3.ProjectOnPlane(t.forward, normal);
            if (heading.sqrMagnitude < .01f) heading = Vector3.ProjectOnPlane(t.right, normal);
            root.transform.SetPositionAndRotation(centre, Quaternion.LookRotation(normal, heading));
        }

        private bool Show(Transform target)
        {
            // Menu loading can replace the meshes without replacing the prop transform.
            // Refresh the lease after a hidden frame even if the cached array was empty.
            if (target != original || (display != Display.Ground && masked.Count == 0 && Time.frameCount >= nextScan))
            {
                Hide();
                original = target;
                renderers = target.GetComponentsInChildren<Renderer>(true);
                nextScan = Time.frameCount + 12;
            }
            int nextLayer = -1;
            foreach (var r in renderers)
            {
                if (!r || r is not (MeshRenderer or SkinnedMeshRenderer) || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (r.forceRenderingOff && !masked.Contains(r)) continue;
                if (!r.transform.IsChildOf(target)) continue;
                nextLayer = r.gameObject.layer;
                break;
            }
            if (nextLayer < 0) return Hide(); // Includes native MakeVisible(false) and culling.
            if (layer != nextLayer)
            {
                foreach (var node in nodes) node.gameObject.layer = nextLayer;
                layer = nextLayer;
            }
            if (!root.activeSelf) root.SetActive(true);
            if (masked.Count == 0)
            {
                foreach (var r in renderers)
                {
                    if (!r || r is not (MeshRenderer or SkinnedMeshRenderer) || r.forceRenderingOff || !r.transform.IsChildOf(target)) continue;
                    masked.Add(r);
                    r.forceRenderingOff = true;
                }
                if (notices.Add(root.name)) logger?.LogInfo(root.name + " mounted");
            }
            return true;
        }

        internal void ReleaseModel()
        {
            Hide();
            original = null;
            renderers = Array.Empty<Renderer>();
            Slot = null;
        }

        private bool Hide()
        {
            foreach (var r in masked) if (r) r.forceRenderingOff = false;
            masked.Clear();
            if (root && root.activeSelf) root.SetActive(false);
            return true;
        }

        internal void Dispose()
        {
            try { Hide(); }
            finally { if (root) Object.Destroy(root); }
        }
    }
}
