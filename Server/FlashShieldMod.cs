using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Routers;
using SPTarkov.Server.Core.Services.Modding.Custom;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Cloners;

namespace FlashShield.Server;

public sealed record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.extrave.flashshield";
    public string Name { get; init; } = "FlashShield G52";
    public string Author { get; init; } = "Extrave";
    public List<string>? Contributors { get; init; }
    public SemanticVersioning.Version Version { get; init; } = new("0.7.0");
    public SemanticVersioning.Range SptVersion { get; init; } = new("4.1.6");
    public bool HasPrepatcher { get; init; }
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; }
    public string License { get; init; } = "All rights reserved";
}

// Register before handbook, profile, trader and preset caches are constructed.
[Injectable(typePriority: OnLoadOrder.HandbookCallbacks - 100)]
public sealed class FlashShieldMod(TemplateTable templates, TradersTable traders, GlobalTable globals,
    CustomItemService customItems, ICloner cloner, ISptLogger<FlashShieldMod> log,
    HttpResponseUtil responses, EventOutputHolder outputs) : IOnLoad
{
    private static readonly MongoId Source = "6193a720f8ee7e52e42109ed";
    private static readonly MongoId PrimaryClass = "5447b5e04bdc2d62278b4567";
    private static readonly MongoId Equipment = "55d7217a4bdc2d86028b456d";
    private static readonly MongoId Shield = G52.TemplateId;
    private static readonly MongoId PresetId = "67520000a052000000000002";
    private const int Price = 1;

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var stock = traders[Traders.MECHANIC].Assort!;
        var original = globals.ItemPresets.Values.Single(p => p.Encyclopedia == Source);
        var slots = templates.Items[Equipment].Properties!.Slots!.ToDictionary(s => s.Name!);
        var handbook = templates.Handbook.Items!.Single(i => i.Id == Source);
        foreach (var name in new[] { EquipmentRule.First, EquipmentRule.Second, EquipmentRule.Holster })
        {
            bool primary = name != EquipmentRule.Holster;
            if (slots[name].Properties!.Filters!.Any(f => f.Filter!.Contains(PrimaryClass)) != primary)
                throw new InvalidOperationException($"[G52] Unexpected inventory filter: {name}");
        }
        if (templates.Items.ContainsKey(Shield) || globals.ItemPresets.ContainsKey(PresetId))
            throw new InvalidOperationException("[G52] Template/preset ID conflict");

        var preset = cloner.Clone(original)!;
        preset.Id = PresetId;
        preset.Name = "G52";
        preset.Encyclopedia = Shield;
        preset.Parent = Remap(preset.Items!, original.Parent, 0x100);
        var offer = cloner.Clone(original.Items)!;
        var rootId = Remap(offer, original.Parent, 0x200);
        if (stock.Items!.Any(i => offer.Any(o => o.Id == i.Id)) || offer.Select(i => i.Id).Distinct().Count() != offer.Count)
            throw new InvalidOperationException("[G52] Mechanic offer ID conflict");
        var roots = new[] { rootId };
        foreach (var id in roots)
        {
            if (stock.BarterScheme!.ContainsKey(id) || stock.LoyalLevelItems!.ContainsKey(id))
                throw new InvalidOperationException("[G52] Mechanic price ID conflict");
            var root = offer.Single(i => i.Id == id);
            root.ParentId = root.SlotId = "hideout";
            root.Upd ??= new Upd();
            root.Upd.UnlimitedCount = true;
            root.Upd.StackObjectsCount = 99999;
        }

        var result = customItems.CreateItemFromClone(new NewItemFromCloneDetails
        {
            NewId = Shield, NewItemName = "flashshield_g52", ItemTplToClone = Source,
            ParentId = PrimaryClass, HandbookParentId = handbook.ParentId,
            HandbookPriceRoubles = Price, FleaPriceRoubles = Price, AddToWeaponShelf = false,
            OverrideProperties = new TemplateItemProperties
            {
                ExaminedByDefault = true, CanSellOnRagfair = false, BackgroundColor = "blue",
                Width = 3, Height = 3
            },
            Locales = new()
            {
                ["ch"] = new LocaleDetails { Name = G52.ChineseName + "（专属副手）", ShortName = "G52", Description =
                    "专属副手版：带 P12 外观，与手枪槽互斥，盾面不扣耐久。持盾时再按当前主槽键释放正面闪光，充能 7 秒。" },
                ["en"] = new LocaleDetails { Name = "G52 Flash Shield", ShortName = "G52", Description =
                    "Dedicated sidearm: P12 appearance. Requires an empty holster. Shield durability does not decrease. Press the equipped primary slot again to flash forward. Recharge: 7 seconds." }
            }
        }, typeof(FlashShieldMod).Assembly);
        if (!result.Success) throw new InvalidOperationException("[G52] " + string.Join("; ", result.Errors!));
        globals.ItemPresets.Add(PresetId, preset);
        stock.Items.AddRange(offer);
        foreach (var id in roots)
        {
            stock.BarterScheme!.Add(id, [[new BarterScheme { Template = "5449016a4bdc2d6f028b456f", Count = Price }]]);
            stock.LoyalLevelItems!.Add(id, 1);
        }
        InventoryGuard.Install(responses, outputs);
        log.Info($"[G52] Ready: dedicated {Shield}, Mechanic LL1 / {Price} RUB each, {offer.Count} items, both primaries, Move + Swap guards");
        return Task.CompletedTask;
    }

    // Separate ID spaces for the encyclopedia and the trader; preserve nested children.
    private static MongoId Remap(List<Item> items, MongoId oldRoot, int start)
    {
        var ids = items.ToDictionary(i => i.Id.ToString(), i => new MongoId($"67520000a05200000000{start++:x4}"));
        foreach (var item in items)
        {
            if (item.Id == oldRoot) item.Template = Shield;
            else item.ParentId = ids[item.ParentId!];
            item.Id = ids[item.Id.ToString()];
        }
        return ids[oldRoot.ToString()];
    }
}
