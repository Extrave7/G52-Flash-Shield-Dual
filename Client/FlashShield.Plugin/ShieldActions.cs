using System;
using BepInEx.Logging;
using EFT;
using EFT.InputSystem;
using EFT.Interactive;
using EFT.UI;
using HarmonyLib;

namespace FlashShield.Plugin;

// Restrict only the local, currently held selection. No cached player/slot state,
// no mutation of the available actions list shared by the UI and the game.
internal static class ShieldActions
{
    internal static void Install(Harmony harmony, ManualLogSource log)
    {
        void Hook(Type type, string name, string handler, params Type[] args)
        {
            var method = AccessTools.DeclaredMethod(type, name, args) ?? throw new MissingMethodException(type.FullName, name);
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(ShieldActions), handler));
        }
        Hook(typeof(ActionPanel), "TranslateCommand", nameof(SceneInput), typeof(ECommand));
        Hook(typeof(FirearmHandsInputTranslator), nameof(FirearmHandsInputTranslator.TranslateCommand), nameof(HandInput), typeof(ECommand));
        Hook(typeof(Player.FirearmController), "Spawn", nameof(PrepareDedicated), typeof(float), typeof(Action));
        foreach (var operation in new[]{"CheckAmmo","CheckChamber","ExamineWeapon"})
            Hook(typeof(Player.FirearmController),operation,nameof(CanInspect));
        log.LogInfo("G52 actions attached: ActionPanel / CanStartReload / FirearmHandsInputTranslator");
    }

    private static bool Current(Player p) => p && !p.IsAI && (p.IsYourPlayer || p is HideoutPlayer) &&
        p.HandsController is { Destroyed: false };


    // Only the in-world action panel invokes SelectedAction on BeginInteracting.
    // Leave EndInteracting (movement cancellation), scrolling and unrelated input alone.
    private static bool SceneInput(GamePlayerOwner ____owner, ECommand __0, ref InputNode.ETranslateResult __result)
    {
        if (__0 != ECommand.BeginInteracting || ____owner is null || !((UnityEngine.Object)(object)____owner)) return true;
        var player = ____owner.Player;
        if (!Current(player)) return true;
        var selected = ____owner.AvailableInteractionState?.Value?.SelectedAction;
        if (selected == null) return true;
        if (Plugin.IsDedicated(player.HandsController.Item))
        {
            if (OrdinaryOpen(____owner, selected)) return true;
        }
        else return true;
        __result = InputNode.ETranslateResult.Block;
        return false;
    }

    // SPT 4.1.6: only this native closure's method_0 dispatches Door.Interact(Open).
    // Check both the captured and current targets; a stale selection or another
    // object's "OpenDoor" label (e.g. a trunk) must never be enough on its own.
    private static bool OrdinaryOpen(GamePlayerOwner owner, InteractionAction selected)
    {
        if (selected.Disabled || selected.Name != "OpenDoor" ||
            selected.Action?.Target is not InteractionContextHelper.CG_GetAvailableActions15 open ||
            !ReferenceEquals(open.owner, owner) || selected.Action != (Action)open.method_0) return false;
        var door = open.door;
        return door && door.GetType() == typeof(Door) && ReferenceEquals(owner.Player.InteractableObject, door) &&
            door.Operatable && door.DoorState == EDoorState.Shut;
    }

    private static void PrepareDedicated(Player.FirearmController __instance)
    {
        var weapon=__instance.Item;
        if (!Plugin.IsDedicated(weapon)) return;
        var template=weapon.Template;
        template.DurabilityBurnRatio=0;
        template.AllowOverheat=false;
        template.AllowJam=template.AllowFeed=template.AllowMisfire=template.AllowSlide=false;
        // Older items can still carry a fault into SpawnOperation.
        if (weapon.MalfState.State!=EFT.InventoryLogic.Weapon.EMalfunctionState.None)
            weapon.MalfState.Repair();
        __instance.Malfunction=false;
    }

    private static bool CanInspect(Player.FirearmController __instance,ref bool __result)
    {
        if (!Plugin.IsDedicated(__instance.Item)) return true;
        __result=false;
        return false;
    }

    private static bool HandInput(Player ____player, IFirearmHandsController ____controller, ECommand __0,
        ref InputNode.ETranslateResult __result)
    {
        bool inspect=__0 is ECommand.CheckAmmo or ECommand.CheckChamber or ECommand.ExamineWeapon;
        if (!inspect) return true;
        if (!Current(____player) || !ReferenceEquals(____player.HandsController, ____controller)) return true;
        if (!Plugin.IsDedicated(____player.HandsController.Item)) return true;
        __result = InputNode.ETranslateResult.Block;
        return false;
    }
}
