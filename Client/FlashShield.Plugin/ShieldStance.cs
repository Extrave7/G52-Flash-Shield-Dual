using System;
using BepInEx.Logging;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;

namespace FlashShield.Plugin;

internal static class ShieldStance
{
    internal static void Install(Harmony harmony, ManualLogSource log)
    {
        // LocalPlayer and FikaPlayer inherit both methods. Do not intercept the pose
        // setter: forced transitions such as Fika's downed state must still work.
        var toggle = AccessTools.DeclaredMethod(typeof(Player), nameof(Player.ToggleProne), Type.EmptyTypes);
        harmony.Patch(toggle, prefix: new HarmonyMethod(typeof(ShieldStance), nameof(Toggle)));

        // Let EFT's automatic fallback search continue to the next usable slot.
        var eligible = AccessTools.DeclaredMethod(typeof(Player), nameof(Player.IsItemCanBeEquipped), new[] { typeof(Item) });
        harmony.Patch(eligible, postfix: new HarmonyMethod(typeof(ShieldStance), nameof(Eligible)));
        log.LogInfo("G52 stance attached: Player.ToggleProne / IsItemCanBeEquipped");
    }

    private static bool Toggle(Player __instance) => !ShieldSelection.BlockProne(__instance);

    private static void Eligible(Player __instance, Item __0, ref bool __result)
    {
        if (__result && ShieldSelection.BlockSelection(__instance, __0)) __result = false;
    }
}
