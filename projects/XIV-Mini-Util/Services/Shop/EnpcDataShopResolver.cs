// Path: projects/XIV-Mini-Util/Services/EnpcDataShopResolver.cs
// Description: ENpcDataからショップ参照を抽出する
// Reason: ShopDataCacheからENpcData解析責務を分離するため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/ShopDataCache.cs
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System.Collections.Generic;

namespace XivMiniUtil.Services.Shop;

internal sealed class EnpcDataShopResolver
{
    public IReadOnlyList<NpcShopReference> ResolveShopReferences(
        ENpcBase npcBase,
        ExcelSheet<TopicSelect> topicSelectSheet,
        HashSet<uint> gilShopIds,
        HashSet<uint> specialShopIds,
        IReadOnlyDictionary<uint, string> gilShopNames)
    {
        var results = new List<NpcShopReference>();
        var seen = new HashSet<uint>();

        bool AddShop(uint id)
        {
            if (gilShopIds.Contains(id))
            {
                if (seen.Add(id))
                    results.Add(new NpcShopReference(id, ShopNameFormatter.GetGilShopName(id, gilShopNames), true));
                return true;
            }

            if (specialShopIds.Contains(id))
            {
                if (seen.Add(id))
                    results.Add(new NpcShopReference(id, ShopNameFormatter.GetSpecialShopName(id), false));
                return true;
            }

            return false;
        }

        foreach (var entry in npcBase.ENpcData)
        {
            if (entry.RowId == 0 || AddShop(entry.RowId))
                continue;

            if (topicSelectSheet.GetRowOrDefault(entry.RowId) is { } topic)
            {
                foreach (var shop in topic.Shop)
                    AddShop(shop.RowId);
            }
            else
            {
                var lowerId = entry.RowId & 0xFFFF;
                if (gilShopIds.Contains(lowerId))
                    AddShop(lowerId);
            }
        }

        return results;
    }
}

internal sealed record NpcShopReference(uint ShopId, string ShopName, bool IsGilShop);
