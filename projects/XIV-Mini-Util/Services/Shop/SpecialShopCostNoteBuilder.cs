// Path: projects/XIV-Mini-Util/Services/SpecialShopCostNoteBuilder.cs
// Description: SpecialShopのコストノート生成を担当する
// Reason: ShopDataCacheからコスト生成責務を分離するため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/ShopDataCache.cs
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace XivMiniUtil.Services.Shop;

internal sealed class SpecialShopCostNoteBuilder(ExcelSheet<Item> itemSheet, ExcelSheet<TomestonesItem> tomestones)
{
    private readonly Dictionary<uint, uint> _tomestoneItems = tomestones
        .Where(entry => entry.Tomestones.RowId != 0)
        .ToDictionary(entry => entry.Tomestones.RowId, entry => entry.Item.RowId);

    public string BuildCostNote(SpecialShop shop, SpecialShop.ItemStruct entry)
    {
        var notes = new List<string>();
        foreach (var cost in entry.ItemCosts)
        {
            if (cost.CurrencyCost == 0)
                continue;

            var itemId = ResolveCostItemId(cost.CostType, cost.ItemCost.RowId);
            var name = itemId != 0
                ? itemSheet.GetRowOrDefault(itemId)?.Name.ToString() ?? $"アイテム#{itemId}"
                : $"通貨#{cost.ItemCost.RowId}";
            var quality = cost.CostType == 1 ? " HQ" : string.Empty;
            var collectability = cost.CollectabilityCost > 0 ? $"（収集価値 {cost.CollectabilityCost}）" : string.Empty;
            notes.Add($"{name}{quality} x{cost.CurrencyCost}{collectability}");
        }

        GilShopItemNotes.AddQuest(notes, shop.Quest);
        if (entry.Quest.RowId != shop.Quest.RowId)
            GilShopItemNotes.AddQuest(notes, entry.Quest);
        GilShopItemNotes.AddAchievement(notes, entry.AchievementUnlock);
        GilShopItemNotes.AddPatch(notes, entry.PatchNumber);
        if (shop.RequiredContentFinderCondition.RowId != 0)
        {
            var content = shop.RequiredContentFinderCondition;
            notes.Add($"コンテンツ{(shop.RequiredContentFinderConditionComplete ? "クリア" : "条件")}: {content.ValueNullable?.Name.ToString() ?? $"#{content.RowId}"}");
        }
        if (shop.RequiredFestival.RowId != 0)
            notes.Add($"シーズナルイベント #{shop.RequiredFestival.RowId}（段階 {shop.RequiredFestivalPhase}）");

        return GilShopItemNotes.Format(notes);
    }

    private uint ResolveCostItemId(byte costType, uint id) => costType switch
    {
        0 or 1 => id,
        2 => _tomestoneItems.GetValueOrDefault(id),
        // SpecialShopEventHandler uses CurrencyManager special IDs for cost type 3.
        3 => id switch
        {
            1 => 25199,
            2 => 33913,
            3 => 25200,
            4 => 33914,
            5 => 10307,
            6 => 41784,
            7 => 41785,
            _ => 0,
        },
        _ => 0,
    };
}
