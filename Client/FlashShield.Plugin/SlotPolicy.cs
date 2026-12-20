using EFT.InventoryLogic;

namespace FlashShield.Plugin;

internal static class SlotPolicy
{
    internal static bool Allows(Slot slot, Item incoming)
    {
        const string first = nameof(EquipmentSlot.FirstPrimaryWeapon);
        const string second = nameof(EquipmentSlot.SecondPrimaryWeapon);
        const string holster = nameof(EquipmentSlot.Holster);
        var id = slot.ID;
        if (id != first && id != second && id != holster) return true;
        if (slot.ParentItem is not InventoryEquipment equipment) return true;
        var isG52 = Plugin.IsG52(incoming);
        if (id != holster && !isG52) return true;
        if (id == holster && isG52) return false;
        // Do not rely on a partially initialized InventoryEquipment's private slot cache.
        var slots = equipment.Slots;
        if (slots == null) return true;
        foreach (var sibling in slots)
        {
            if (sibling == null || sibling.ID == id || sibling.ContainedItem is not Item current) continue;
            if (current == incoming || current.Id == incoming.Id) continue; // own primary-to-primary move
            if (sibling.ID == holster && Plugin.IsDedicated(incoming)) return false;
            if (sibling.ID != first && sibling.ID != second) continue;
            if (id == holster ? Plugin.IsDedicated(current) : Plugin.IsG52(current)) return false;
        }
        return true;
    }
}
