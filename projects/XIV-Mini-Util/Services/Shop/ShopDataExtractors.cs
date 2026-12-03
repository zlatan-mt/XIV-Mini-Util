// Path: projects/XIV-Mini-Util/Services/ShopDataExtractors.cs
// Description: ショップデータ解析の共通抽出ロジック
// Reason: ShopDataCacheと診断で共通処理を再利用するため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/ShopDataCache.cs
using Lumina.Excel.Sheets;
using System.Collections.Generic;

namespace XivMiniUtil.Services.Shop;

internal static class ShopDataExtractors
{
    public static uint[] GetStainItemIds(Stain stain) =>
        stain.Item.Where(item => item.RowId != 0).Select(item => item.RowId).Distinct().ToArray();

    public static uint GetItemIdFromGilShopItem(GilShopItem shopItem) => shopItem.Item.RowId;
}
