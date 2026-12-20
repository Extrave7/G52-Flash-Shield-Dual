using HarmonyLib;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Inventory;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Routers;
using SPTarkov.Server.Core.Utils;
using Destination = SPTarkov.Server.Core.Models.Eft.Inventory.To;

namespace FlashShield.Server;

public static class EquipmentRule
{
    public const string First = "FirstPrimaryWeapon", Second = "SecondPrimaryWeapon", Holster = "Holster";
    private static readonly MongoId Shield = G52.TemplateId;

    // Evaluate the final state of both sides of a swap, without modifying the profile.
    public static bool Reject(BotBaseInventory? inventory, MongoId? id, Destination? to,
        MongoId? id2 = null, Destination? to2 = null)
    {
        if (inventory?.Equipment is not { } equipment || inventory.Items == null) return false;
        string owner = equipment.ToString();
        if (to?.Id != owner && to2?.Id != owner) return false;
        int shields = 0;
        bool dedicated = false, holstered = false, relevant = false;
        foreach (var item in inventory.Items)
        {
            var target = item.Id == id ? to : item.Id == id2 ? to2 : null;
            if ((target == null ? item.ParentId : target.Id) != owner) continue;
            string? slot = target == null ? item.SlotId : target.Container;
            bool shield = item.Template == Shield;
            if (item.Template == Shield) dedicated = true;
            if (shield && slot is not (First or Second)) return true;
            if (slot is not (First or Second or Holster)) continue;
            if (target != null) relevant = true;
            if (shield) shields++;
            if (slot == Holster) holstered = true;
        }
        return relevant && (shields > 1 || (dedicated && holstered));
    }
}

internal static class InventoryGuard
{
    private const string Error = "G52: one shield in either primary slot. Requires an empty holster. / 主槽总计限一面 G52，须清空手枪槽。";
    private static HttpResponseUtil responses = null!;
    private static EventOutputHolder outputs = null!;

    public static void Install(HttpResponseUtil responseUtil, EventOutputHolder holder)
    {
        responses = responseUtil;
        outputs = holder;
        var harmony = new Harmony("com.extrave.flashshield.server");
        harmony.Patch(AccessTools.Method(typeof(InventoryController), nameof(InventoryController.MoveItem)),
            prefix: new HarmonyMethod(typeof(InventoryGuard), nameof(Move)));
        harmony.Patch(AccessTools.Method(typeof(InventoryController), nameof(InventoryController.SwapItem)),
            prefix: new HarmonyMethod(typeof(InventoryGuard), nameof(Swap)));
    }

    private static bool Move(PmcData pmcData, InventoryMoveRequestData moveRequest, ItemEventRouterResponse output)
    {
        if (!EquipmentRule.Reject(pmcData.Inventory, moveRequest.Item, moveRequest.To)) return true;
        responses.AppendErrorToOutput(output, Error);
        return false;
    }

    private static bool Swap(PmcData pmcData, InventorySwapRequestData request, MongoId sessionId,
        ref ItemEventRouterResponse __result)
    {
        if (!EquipmentRule.Reject(pmcData.Inventory, request.Item, request.To, request.Item2, request.To2)) return true;
        __result = responses.AppendErrorToOutput(outputs.GetOutput(sessionId), Error);
        return false;
    }
}
