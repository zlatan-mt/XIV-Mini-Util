// Path: projects/XIV-Mini-Util/Services/ShopDataSheets.cs
// Description: ShopDataCacheが使用するシート群の取得を共通化する
// Reason: シート取得ロジックの重複を避けるため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/ShopDataCache.cs
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace XivMiniUtil.Services.Shop;

internal sealed class ShopDataSheets
{
    public ShopDataSheets(
        ExcelSheet<Item> itemSheet,
        ExcelSheet<GilShop> gilShopSheet,
        ExcelSheet<SpecialShop> specialShopSheet,
        ExcelSheet<TopicSelect> topicSelectSheet,
        ExcelSheet<ENpcBase> npcBaseSheet,
        ExcelSheet<ENpcResident> npcResidentSheet,
        ExcelSheet<Level> levelSheet,
        ExcelSheet<TerritoryType> territorySheet,
        ExcelSheet<Map> mapSheet)
    {
        ItemSheet = itemSheet;
        GilShopSheet = gilShopSheet;
        SpecialShopSheet = specialShopSheet;
        TopicSelectSheet = topicSelectSheet;
        NpcBaseSheet = npcBaseSheet;
        NpcResidentSheet = npcResidentSheet;
        LevelSheet = levelSheet;
        TerritorySheet = territorySheet;
        MapSheet = mapSheet;
    }

    public ExcelSheet<Item> ItemSheet { get; }
    public ExcelSheet<GilShop> GilShopSheet { get; }
    public ExcelSheet<SpecialShop> SpecialShopSheet { get; }
    public ExcelSheet<TopicSelect> TopicSelectSheet { get; }
    public ExcelSheet<ENpcBase> NpcBaseSheet { get; }
    public ExcelSheet<ENpcResident> NpcResidentSheet { get; }
    public ExcelSheet<Level> LevelSheet { get; }
    public ExcelSheet<TerritoryType> TerritorySheet { get; }
    public ExcelSheet<Map> MapSheet { get; }

    public static bool TryLoad(IDataManager dataManager, IPluginLog pluginLog, out ShopDataSheets sheets, CancellationToken cancellationToken)
    {
        sheets = null!;

        cancellationToken.ThrowIfCancellationRequested();
        var itemSheet = dataManager.GetExcelSheet<Item>();
        cancellationToken.ThrowIfCancellationRequested();
        var gilShopSheet = dataManager.GetExcelSheet<GilShop>();
        cancellationToken.ThrowIfCancellationRequested();
        var specialShopSheet = dataManager.GetExcelSheet<SpecialShop>();
        cancellationToken.ThrowIfCancellationRequested();
        var topicSelectSheet = dataManager.GetExcelSheet<TopicSelect>();
        cancellationToken.ThrowIfCancellationRequested();
        var npcBaseSheet = dataManager.GetExcelSheet<ENpcBase>();
        cancellationToken.ThrowIfCancellationRequested();
        var npcResidentSheet = dataManager.GetExcelSheet<ENpcResident>();
        cancellationToken.ThrowIfCancellationRequested();
        var levelSheet = dataManager.GetExcelSheet<Level>();
        cancellationToken.ThrowIfCancellationRequested();
        var territorySheet = dataManager.GetExcelSheet<TerritoryType>();
        cancellationToken.ThrowIfCancellationRequested();
        var mapSheet = dataManager.GetExcelSheet<Map>();

        pluginLog.Debug($"シート取得: Item={itemSheet != null}, GilShop={gilShopSheet != null}, SpecialShop={specialShopSheet != null}, ENpcBase={npcBaseSheet != null}");

        if (itemSheet == null || gilShopSheet == null || specialShopSheet == null || topicSelectSheet == null
            || npcBaseSheet == null || npcResidentSheet == null
            || levelSheet == null || territorySheet == null || mapSheet == null)
        {
            pluginLog.Error("ショップデータ用のシート取得に失敗しました。");
            return false;
        }

        sheets = new ShopDataSheets(
            itemSheet,
            gilShopSheet,
            specialShopSheet,
            topicSelectSheet,
            npcBaseSheet,
            npcResidentSheet,
            levelSheet,
            territorySheet,
            mapSheet);
        return true;
    }
}
