// Path: projects/XIV-Mini-Util/Services/GilShopItemNotes.cs
// Description: GilShopItemの価格/条件ノートを生成する
// Reason: ShopDataCacheから責務を分離するため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/ShopDataCache.cs
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace XivMiniUtil.Services.Shop;

internal sealed class GilShopItemNotes
{
    public int GetPrice(GilShopItem shopItem)
    {
        // GilShopItemにはPrice系プロパティがないため、Item側のPriceを使用
        var itemRef = shopItem.Item;
        if (itemRef.RowId == 0)
        {
            return 0;
        }

        var item = itemRef.ValueNullable;
        if (item == null)
        {
            return 0;
        }

        // Item.PriceMid がNPCショップでの販売価格
        return (int)item.Value.PriceMid;
    }

    public string GetCondition(GilShopItem shopItem)
    {
        var notes = new List<string>();
        foreach (var quest in shopItem.QuestRequired)
            AddQuest(notes, quest);
        AddAchievement(notes, shopItem.AchievementRequired);
        if (shopItem.StateRequired != 0)
            notes.Add($"条件ID: {shopItem.StateRequired}");
        AddPatch(notes, shopItem.Patch);
        return Format(notes);
    }

    internal static void AddQuest(List<string> notes, RowRef<Quest> quest)
    {
        if (quest.RowId != 0)
            notes.Add($"クエスト: {quest.ValueNullable?.Name.ToString() ?? $"#{quest.RowId}"}");
    }

    internal static void AddAchievement(List<string> notes, RowRef<Achievement> achievement)
    {
        if (achievement.RowId != 0)
            notes.Add($"アチーブメント: {achievement.ValueNullable?.Name.ToString() ?? $"#{achievement.RowId}"}");
    }

    internal static void AddPatch(List<string> notes, ushort patch)
    {
        if (patch != 0)
            notes.Add($"パッチ {patch / 100m:0.00}以降");
    }

    internal static string Format(List<string> notes) =>
        notes.Count == 0 ? "条件なし" : string.Join(" / ", notes);
}
