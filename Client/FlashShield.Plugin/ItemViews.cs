using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BepInEx.Logging;
using EFT.InventoryLogic;
using EFT.UI.WeaponModding;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;
using Draw = IconCreatorBase<EFT.InventoryLogic.Item, ItemIcon>.SpriteFactory;

namespace FlashShield.Plugin;

// Only UI consumers are patched. Neither character/equipment factories nor pooled renderers are edited.
internal static class ItemViews
{
    private static ManualLogSource? logger;
    private static Func<GameObject?>? source;
    private static readonly Dictionary<WeaponPreview, Inspection> inspections = new();
    private static readonly HashSet<GameObject> icons = new();
    private static readonly HashSet<string> messages = new();
    private static bool iconsReady;

    internal static void Install(Harmony harmony, ManualLogSource log, Func<GameObject?> prefab)
    {
        logger = log;
        source = prefab;
        void Hook(Type type, string name, Type[] args, string handler, bool after = false)
        {
            var target = AccessTools.DeclaredMethod(type, name, args) ?? throw new MissingMethodException(type.FullName, name);
            var patch = new HarmonyMethod(typeof(ItemViews), handler);
            if (after) harmony.Patch(target, postfix: patch);
            else harmony.Patch(target, prefix: patch);
        }
        try
        {
            // Cleanup must be attached first: the game owns the original, and only the original.
            Hook(typeof(WeaponPreview), "DestroyOriginalObject", Type.EmptyTypes, nameof(Unmount));
            Hook(typeof(WeaponPreview), "PositionGameObject", new[] { typeof(GameObject), typeof(Vector3?) }, nameof(Mount));
            log.LogInfo("G52 inspection attached");
        }
        catch (Exception ex) { Warn("inspection hook", ex); }
        try
        {
            Hook(typeof(ItemIconCreator), "PoseModelByPivot", new[] { typeof(GameObject), typeof(Camera), typeof(float), typeof(PreviewPivot.IconSettings) }, nameof(Activate));
            Hook(typeof(ItemIconCreator), "RenderModel", new[] { typeof(Item), typeof(Draw) }, nameof(Wrap));
            Hook(typeof(IconsHash), "GetItemHash", new[] { typeof(Item) }, nameof(CacheKey), true);
            iconsReady = true;
            log.LogInfo("G52 thumbnail attached");
        }
        catch (Exception ex) { Warn("thumbnail hook", ex); }
    }

    private static void Warn(string stage, Exception ex)
    {
        if (messages.Add(stage)) logger?.LogWarning($"G52 UI {stage}: {ex}");
    }

    private static GameObject? Copy(int layer, bool icon)
    {
        var prefab = source?.Invoke();
        if (!prefab) return null;
        var copy = Object.Instantiate(prefab!);
        try
        {
            copy.SetActive(false);
            copy.name = "G52.UI.Dedicated";
            var pistol = copy.transform.Find("P12");
            {
                pistol.gameObject.SetActive(true);
                pistol.localPosition = new Vector3(.465f, -.21f, .025f);
                pistol.localEulerAngles = new Vector3(0, 77, -18);
            }
            foreach (var node in copy.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = layer;
            var pivot = copy.AddComponent<PreviewPivot>();
            pivot.pivotPosition = new Vector3(.15f, 0, 0);
            pivot.scale = Vector3.one * (icon ? 1f : .72f);
            pivot.Icon.rotation = Quaternion.Euler(6, 163, icon ? -7 : 0);
            pivot.Icon.boundsScale = .90f;
            return copy;
        }
        catch { DestroyCopy(copy); throw; }
    }

    private static void DestroyCopy(GameObject copy)
    {
        if (!copy) return;
        copy.SetActive(false);
        copy.transform.SetParent(null, false);
        Object.Destroy(copy);
    }

    // Salt only G52 keys: old USP captures are left untouched, and ordinary inventory caches remain valid.
    private static void CacheKey(Item __0, ref int __result)
    {
        if (!iconsReady || !Plugin.IsG52(__0)) return;
        __result ^= 0x47524401;
    }

    private static void Wrap(Item __0, ref Draw __1)
    {
        if (!iconsReady || !Plugin.IsG52(__0) || __1 == null) return;
        var draw = __1;
        __1 = (model, pivot) => Thumbnail(draw, model, pivot);
    }

    private static async Task<Sprite> Thumbnail(Draw draw, GameObject model, PreviewPivot pivot)
    {
        GameObject? copy = null;
        try { if (iconsReady && model) copy = Copy(model.layer, true); }
        catch (Exception ex) { Warn("thumbnail setup", ex); }
        if (!copy) return await draw(model, pivot);
        icons.Add(copy!);
        try
        {
            // The native delegate queues camera access. Other queued clones remain hidden until their own capture.
            var sprite = await draw(copy!, copy!.GetComponent<PreviewPivot>());
            if (sprite && messages.Add(copy.name + " icon")) logger?.LogInfo(copy.name + " thumbnail rendered");
            return sprite;
        }
        finally
        {
            icons.Remove(copy!);
            DestroyCopy(copy!);
            // RenderModel still owns its original model and returns it to the pool itself.
        }
    }

    private static void Activate(GameObject __0)
    {
        if (icons.Count != 0 && icons.Contains(__0)) __0.SetActive(true);
    }

    private sealed class Inspection
    {
        internal readonly GameObject Original, Copy;
        internal Inspection(GameObject original, GameObject copy) { Original = original; Copy = copy; }
    }

    private static void Mount(WeaponPreview __instance, Item ____currentItem, ref GameObject ____originalObject,
        ref GameObject __0, ref Vector3? __1)
    {
        if (source == null || !Plugin.IsG52(____currentItem) || !__0 || __0 != ____originalObject || inspections.ContainsKey(__instance)) return;
        var original = __0;
        GameObject? copy = null;
        try
        {
            copy = Copy(original.layer, false);
            if (!copy) return;
            copy!.SetActive(true);
            inspections.Add(__instance, new Inspection(original, copy));
            original.SetActive(false);
            ____originalObject = __0 = copy;
            __1 = null; // Ignore the borrowed item's orientation and use our own PreviewPivot.
            if (messages.Add(copy.name + " inspect")) logger?.LogInfo(copy.name + " inspection mounted");
        }
        catch (Exception ex)
        {
            inspections.Remove(__instance);
            ____originalObject = __0 = original;
            if (copy) DestroyCopy(copy!);
            if (original) original.SetActive(true);
            Warn("inspection setup", ex);
        }
    }

    private static void Unmount(WeaponPreview __instance, ref GameObject ____originalObject)
    {
        if (!inspections.TryGetValue(__instance, out var view)) return;
        inspections.Remove(__instance);
        // Restore before EFT's own DestroyOriginalObject. Never return a preview clone to an EFT pool.
        if (ReferenceEquals(____originalObject, view.Copy)) ____originalObject = view.Original;
        DestroyCopy(view.Copy);
    }

    internal static void Dispose()
    {
        source = null;
        iconsReady = false;
        // Already queued thumbnails finish in their own finally. Never destroy a pending camera argument.
        foreach (var pair in inspections)
        {
            var view = pair.Value;
            if (pair.Key)
            {
                var field = AccessTools.Field(typeof(WeaponPreview), "_originalObject");
                if (ReferenceEquals(field.GetValue(pair.Key), view.Copy))
                {
                    field.SetValue(pair.Key, view.Original);
                    if (view.Original && view.Copy)
                    {
                        view.Original.transform.SetParent(view.Copy.transform.parent, false);
                        view.Original.SetActive(true);
                    }
                }
            }
            DestroyCopy(view.Copy);
        }
        inspections.Clear();
        messages.Clear();
        logger = null;
    }
}
