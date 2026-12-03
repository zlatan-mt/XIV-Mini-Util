// Path: projects/XIV-Mini-Util/Services/SpecialShopEntryExtractor.cs
// Description: SpecialShop項目からアイテム情報を抽出する
// Reason: ShopDataCacheの責務を分離して保守性を高めるため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/ShopDataCache.cs
using Lumina.Excel.Sheets;
using System.Collections.Generic;

namespace XivMiniUtil.Services.Shop;

internal sealed class SpecialShopEntryExtractor(SpecialShopCostNoteBuilder costNoteBuilder)
{
    public IEnumerable<SpecialShopItemEntry> Extract(SpecialShop shop, SpecialShop.ItemStruct entry)
    {
        if (!entry.ReceiveItems.Any(receive => receive.Item.RowId != 0 && receive.ReceiveCount > 0))
            yield break;

        var costNote = costNoteBuilder.BuildCostNote(shop, entry);
        var transaction = $"{entry.Quest.RowId}:{entry.AchievementUnlock.RowId}:{entry.PatchNumber}|"
            + string.Join(",", entry.ItemCosts.Select(cost =>
                $"{cost.ItemCost.RowId}:{cost.CurrencyCost}:{cost.CollectabilityCost}:{cost.CostType}"))
            + "|" + string.Join(",", entry.ReceiveItems.Select(receive =>
                $"{receive.Item.RowId}:{receive.ReceiveCount}:{receive.ReceiveHq}"));

        foreach (var receive in entry.ReceiveItems)
        {
            if (receive.Item.RowId != 0 && receive.ReceiveCount > 0)
                yield return new SpecialShopItemEntry(receive.Item.RowId, costNote, receive.ReceiveCount, receive.ReceiveHq, transaction);
        }
    }
}

internal readonly record struct SpecialShopItemEntry(uint ItemId, string CostNote, uint ReceiveCount, bool ReceiveHq, string Transaction);
