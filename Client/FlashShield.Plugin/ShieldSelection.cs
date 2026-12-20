using System;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FlashShield.Plugin;

// Track the native draw transition until the new controller takes over.
internal static class ShieldSelection
{
    private static Selection? drawingDedicated;

    private sealed class Selection
    {
        internal readonly Player Owner;
        internal readonly Item Shield;
        internal readonly int Scene = SceneManager.GetActiveScene().handle;
        internal readonly double Deadline = Time.unscaledTimeAsDouble + 10;

        internal Selection(Player owner, Item shield)
        {
            Owner = owner;
            Shield = shield;
        }

        internal bool Equipped() => Local(Owner) && Owner.isActiveAndEnabled &&
            Owner.HealthController?.IsAlive == true && Scene == SceneManager.GetActiveScene().handle &&
            ReferenceEquals(Plugin.Equipped(Owner), Shield);

    }

    internal static void Install(Harmony harmony, ManualLogSource log)
    {
        Reset();
        var target = AccessTools.DeclaredMethod(typeof(Player), nameof(Player.TryProceed),
            new[] { typeof(Item), typeof(Callback<IHandsController>), typeof(bool) });
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(ShieldSelection), nameof(Choose)));
        log.LogInfo("G52 dedicated selection attached: Player.TryProceed");
    }

    internal static void Reset() => drawingDedicated = null;

    private static bool Local(Player player) => player && !player.IsAI && (player.IsYourPlayer || player is HideoutPlayer);
    private static bool Prone(Player owner) => owner.MovementContext?.IsInPronePose == true;

    internal static bool BlockSelection(Player owner, Item item) => Plugin.IsG52(item) && Local(owner) && Prone(owner);

    internal static bool BlockProne(Player owner)
    {
        if (!Local(owner) || Prone(owner)) return false; // Never swallow the stand-up toggle.
        if (owner.HandsController is { Destroyed: false, Item: { } item } && Plugin.IsG52(item)) return true;
        var draw = drawingDedicated;
        return draw != null && ReferenceEquals(draw.Owner, owner) && Time.unscaledTimeAsDouble < draw.Deadline &&
            owner.ProcessStatus != Player.EProcessStatus.None && draw.Equipped();
    }

    internal static void Tick()
    {
        var draw = drawingDedicated;
        if (draw != null && (!draw.Owner || Time.unscaledTimeAsDouble >= draw.Deadline ||
            draw.Owner.ProcessStatus == Player.EProcessStatus.None)) drawingDedicated = null;
    }

    private static bool Reply(Callback<IHandsController>? callback, IHandsController? hands, string? error = null)
    {
        // EFT represents a failed selection with a null controller plus an error.
        callback?.Invoke(new Result<IHandsController>(hands!, error));
        return false;
    }

    // Positional parameters: item and completion. Leave the native scheduling argument untouched.
    private static bool Choose(Player __instance, ref Item __0, ref Callback<IHandsController> __1)
    {
        var owner = __instance;
        if (Plugin.Stunned(owner)) return Reply(__1,null,"G52: hands busy");
        if (!Local(owner)) return true;
        if (BlockSelection(owner, __0)) return Reply(__1, null, "G52: stand up before selecting a shield");
        if (Plugin.IsDedicated(__0))
        {
            // During the old controller's hide animation HandsController.Item is not the target yet.
            if (owner.LeftHandController?.InAction != true && ReferenceEquals(Plugin.Equipped(owner), __0))
            {
                var draw = drawingDedicated = new Selection(owner, __0);
                var callback = __1;
                __1 = result =>
                {
                    if (drawingDedicated == draw) drawingDedicated = null;
                    callback?.Invoke(result);
                };
            }
        }
        return true;
    }
}
