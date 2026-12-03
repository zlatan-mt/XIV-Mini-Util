// Path: projects/XIV-Mini-Util/Services/ShopDataCache.cs
// Description: ショップ販売データを起動時に読み込みキャッシュする
// Reason: 検索を高速化しゲーム中の再読み込みを避けるため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/Shop/ShopSearchService.cs, projects/XIV-Mini-Util/Services/Shop/ContextMenuService.cs, projects/XIV-Mini-Util/Models/Shop/ShopLocationInfo.cs
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System.Threading;

namespace XivMiniUtil.Services.Shop;

public sealed class ShopDataCache : IDisposable
{
    private readonly IDataManager _dataManager;
    private readonly IPluginLog _pluginLog;
    private readonly Configuration _configuration;
    private readonly ShopNameIndex _nameIndex;
    private readonly NpcLocationResolver _npcLocationResolver;
    private readonly EnpcDataShopResolver _enpcDataShopResolver;
    private readonly NpcNameResolver _npcNameResolver;
    private readonly GilShopItemNotes _gilShopItemNotes;
    private readonly SpecialShopEntryExtractor _specialShopEntryExtractor;
    private readonly NpcShopInfoRegistry _npcShopInfoRegistry;
    private readonly ItemNameResolver _itemNameResolver;
    private readonly NpcShopMappingBuilder _npcShopMappingBuilder;
    private readonly ShopCacheBuildCoordinator _buildCoordinator = new();
    private readonly Dictionary<byte, uint> _stainToItemId = new();
    private readonly Dictionary<uint, string> _itemSheetNames = new();
    private HashSet<uint>? _stainItemIds;
    private ExcelSheet<Item>? _itemSheet;
    private ExcelSheet<TerritoryType>? _territorySheet;
    private ExcelSheet<Stain>? _stainSheet;

    private volatile ShopCacheSnapshot? _snapshot;
    private volatile ShopCacheBuildStatus _buildStatus = ShopCacheBuildStatus.Idle;
    private const int ProgressUpdateInterval = 500;

    public ShopDataCache(
        IDataManager dataManager,
        IPluginLog pluginLog,
        Configuration configuration)
    {
        _dataManager = dataManager;
        _pluginLog = pluginLog;
        _configuration = configuration;
        _nameIndex = new ShopNameIndex(dataManager);
        _npcLocationResolver = new NpcLocationResolver(dataManager, pluginLog);
        _enpcDataShopResolver = new EnpcDataShopResolver();
        _npcNameResolver = new NpcNameResolver();
        _gilShopItemNotes = new GilShopItemNotes();
        _specialShopEntryExtractor = new SpecialShopEntryExtractor(new SpecialShopCostNoteBuilder());
        _npcShopInfoRegistry = new NpcShopInfoRegistry();
        _itemNameResolver = new ItemNameResolver();
        _npcShopMappingBuilder = new NpcShopMappingBuilder(
            pluginLog,
            _npcLocationResolver,
            _enpcDataShopResolver,
            _npcNameResolver,
            _npcShopInfoRegistry,
            configuration);
    }

    public bool IsInitialized => _snapshot != null;
    private bool IsVerboseLogging => _configuration.ShopDataVerboseLogging;
    internal ShopCacheBuildStatus BuildStatus => _buildStatus;
    internal int BuildVersion => _snapshot?.Version ?? 0;

    public Task InitializeAsync()
    {
        return StartBuildAsync(false, "初期化");
    }

    public Task RebuildAsync(string reason)
    {
        return StartBuildAsync(true, reason);
    }

    public void CancelBuild()
    {
        _buildCoordinator.Cancel();
    }

    public void Dispose()
    {
        _buildCoordinator.Dispose();
    }

    public bool HasShopData(uint itemId)
    {
        return itemId != 0 && _snapshot?.Locations.ContainsKey(itemId) == true;
    }

    public IReadOnlyList<ShopLocationInfo> GetShopLocations(uint itemId, out string itemName)
    {
        var snapshot = _snapshot;
        itemName = snapshot?.Names.GetValueOrDefault(itemId) ?? string.Empty;
        return snapshot?.Locations.GetValueOrDefault(itemId) ?? (IReadOnlyList<ShopLocationInfo>)Array.Empty<ShopLocationInfo>();
    }

    public IReadOnlyList<ShopLocationInfo> GetShopLocations(uint itemId) => GetShopLocations(itemId, out _);

    public string GetItemName(uint itemId) =>
        _snapshot?.Names.GetValueOrDefault(itemId) ?? _itemSheetNames.GetValueOrDefault(itemId) ?? string.Empty;

    /// <summary>
    /// 染色ID（Stain）から対応するアイテムIDを取得する
    /// </summary>
    public uint GetItemIdFromStain(byte stainId)
    {
        if (stainId == 0)
        {
            return 0;
        }

        if (_stainToItemId.TryGetValue(stainId, out var cached))
        {
            return cached;
        }

        uint itemId = 0;
        var stainSheet = _stainSheet ??= _dataManager.GetExcelSheet<Stain>();
        if (stainSheet != null)
        {
            if (stainSheet.GetRowOrDefault(stainId) is { } stainRow)
            {
                // StainシートのItem参照はバージョン差があるため反射で取得する
                itemId = TryGetItemIdFromStainRow(stainRow);
                if (itemId == 0)
                {
                    itemId = TryGetItemIdFromStainName(stainRow);
                }
            }
        }

        _stainToItemId[stainId] = itemId;
        return itemId;
    }

    /// <summary>
    /// アイテム名からIDを取得する（カララント名などの逆引き用）
    /// </summary>
    public uint GetItemIdFromName(string itemName)
    {
        return _nameIndex.GetItemIdFromName(itemName);
    }

    /// <summary>
    /// アイテムIDが染料（Stain）に紐づくか判定する
    /// </summary>
    public bool IsStainItemId(uint itemId)
    {
        if (itemId == 0)
        {
            return false;
        }

        EnsureStainItemIds();
        return _stainItemIds != null && _stainItemIds.Contains(itemId);
    }

    /// <summary>
    /// カララント系のアイテムかどうかを簡易判定する（EX含む）
    /// </summary>
    public bool IsLikelyColorantItemId(uint itemId)
    {
        if (itemId == 0)
        {
            return false;
        }

        if (IsStainItemId(itemId))
        {
            return true;
        }

        var name = GetItemNameFromSheet(itemId);
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return ShopNameIndex.IsLikelyDyeItemName(name);
    }


    public string GetTerritoryName(uint territoryTypeId)
    {
        if (territoryTypeId == 0)
        {
            return string.Empty;
        }

        if (_snapshot?.TerritoryNames.TryGetValue(territoryTypeId, out var cached) == true)
        {
            return cached;
        }

        var territorySheet = _territorySheet ??= _dataManager.GetExcelSheet<TerritoryType>();
        if (territorySheet == null)
        {
            return string.Empty;
        }

        return territorySheet.GetRowOrDefault(territoryTypeId)?.PlaceName.ValueNullable?.Name.ToString() ?? string.Empty;
    }

    public IReadOnlyList<ShopTerritoryInfo> GetAllShopTerritories()
    {
        // 互換のため従来の戻り値を維持しつつ、内部は代表IDでまとめる
        return GetShopTerritoryGroups()
            .Select(group => new ShopTerritoryInfo(group.RepresentativeTerritoryTypeId, group.TerritoryName))
            .ToList();
    }

    public IReadOnlyList<ShopTerritoryGroup> GetShopTerritoryGroups() =>
        _snapshot?.TerritoryGroups ?? Array.Empty<ShopTerritoryGroup>();

    /// <summary>
    /// 名前でアイテムを検索する（販売場所が判明しているアイテムのみ）
    /// </summary>
    /// <param name="query">検索クエリ（部分一致）</param>
    /// <param name="limit">最大件数</param>
    /// <returns>アイテムIDと名前のリスト</returns>
    public IEnumerable<(uint Id, string Name)> SearchItemsByName(string query, int limit = 50)
    {
        var snapshot = _snapshot;
        if (snapshot == null || string.IsNullOrWhiteSpace(query))
        {
            return Enumerable.Empty<(uint Id, string Name)>();
        }

        var trimmedQuery = query.Trim();
        return snapshot.Names
            .Where(kvp => kvp.Value.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase))
            .Take(limit)
            .Select(kvp => (kvp.Key, kvp.Value));
    }

    private static uint TryGetItemIdFromStainRow(Stain stainRow)
    {
        var rowType = stainRow.GetType();
        var candidates = new[] { "Item", "ItemId", "ItemID" };

        foreach (var name in candidates)
        {
            var prop = rowType.GetProperty(name);
            if (prop == null)
            {
                continue;
            }

            var value = prop.GetValue(stainRow);
            var rowId = TryGetRowId(value);
            if (rowId is { } id && id != 0)
            {
                return id;
            }
        }

        return 0;
    }

    private uint TryGetItemIdFromStainName(Stain stainRow)
    {
        var stainName = stainRow.Name.ToString();
        if (string.IsNullOrWhiteSpace(stainName))
        {
            return 0;
        }

        return _nameIndex.GetItemIdFromStainName(stainName);
    }

    private string GetItemNameFromSheet(uint itemId)
    {
        if (itemId == 0)
        {
            return string.Empty;
        }

        var itemSheet = _itemSheet ??= _dataManager.GetExcelSheet<Item>();
        if (itemSheet == null)
        {
            return string.Empty;
        }

        return _itemNameResolver.GetName(itemSheet, itemId, _itemSheetNames);
    }

    private void EnsureStainItemIds()
    {
        if (_stainItemIds != null)
        {
            return;
        }

        _stainItemIds = new HashSet<uint>();
        var stainSheet = _stainSheet ??= _dataManager.GetExcelSheet<Stain>();
        if (stainSheet == null)
        {
            return;
        }

        foreach (var row in stainSheet)
        {
            if (row.RowId == 0)
            {
                continue;
            }

            var itemId = TryGetItemIdFromStainRow(row);
            if (itemId == 0)
            {
                itemId = TryGetItemIdFromStainName(row);
            }

            if (itemId != 0)
            {
                _stainItemIds.Add(itemId);
            }
        }
    }

    private static uint? TryGetRowId(object? value)
    {
        if (value == null)
        {
            return null;
        }

        if (value is uint directUint)
        {
            return directUint;
        }

        if (value is int directInt && directInt >= 0)
        {
            return (uint)directInt;
        }

        var type = value.GetType();
        var rowIdProp = type.GetProperty("RowId") ?? type.GetProperty("Id") ?? type.GetProperty("ItemId") ?? type.GetProperty("ItemID");
        if (rowIdProp != null)
        {
            var rowIdValue = rowIdProp.GetValue(value);
            if (rowIdValue is uint rowIdUint)
            {
                return rowIdUint;
            }

            if (rowIdValue is int rowIdInt && rowIdInt >= 0)
            {
                return (uint)rowIdInt;
            }
        }

        // LazyRow/RowRefのValue/ValueNullableを辿る
        var valueNullableProp = type.GetProperty("ValueNullable");
        if (valueNullableProp != null)
        {
            var nestedValue = valueNullableProp.GetValue(value);
            var nestedRowId = TryGetRowId(nestedValue);
            if (nestedRowId is { } nested && nested != 0)
            {
                return nested;
            }
        }

        var valueProp = type.GetProperty("Value");
        if (valueProp != null)
        {
            var nestedValue = valueProp.GetValue(value);
            var nestedRowId = TryGetRowId(nestedValue);
            if (nestedRowId is { } nested && nested != 0)
            {
                return nested;
            }
        }

        return null;
    }

    private Task StartBuildAsync(bool rebuild, string reason)
    {
        return _buildCoordinator.Start(
            rebuild,
            (generation, token) => BuildCacheSafeAsync(generation, token, reason));
    }

    private Task BuildCacheSafeAsync(int generation, CancellationToken cancellationToken, string reason)
    {
        void Report(ShopCacheBuildState state, string phase, string message, int processed = 0)
        {
            _buildCoordinator.IfCurrent(generation, () =>
                _buildStatus = new ShopCacheBuildStatus(state, phase, message, processed, 0));
        }

        try
        {
            Report(ShopCacheBuildState.Running, "Start", $"ショップデータ構築開始({reason})...");
            var snapshot = BuildCache(generation, cancellationToken,
                (phase, message, processed) => Report(ShopCacheBuildState.Running, phase, message, processed));
            var published = false;
            _buildCoordinator.IfCurrent(generation, () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                _snapshot = snapshot;
                published = true;
                _buildStatus = new ShopCacheBuildStatus(ShopCacheBuildState.Completed, "Complete", "ショップデータ構築完了", 0, 0);
            });
            if (!published) cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
        catch (OperationCanceledException)
        {
            Report(ShopCacheBuildState.Canceled, "Canceled", "ショップデータ構築をキャンセルしました。");
            throw;
        }
        catch (Exception ex)
        {
            _pluginLog.Error(ex, "ショップデータの初期化に失敗しました。");
            Report(ShopCacheBuildState.Failed, "Failed", "ショップデータの初期化に失敗しました。");
            throw;
        }
    }

    private ShopCacheSnapshot BuildCache(
        int generation,
        CancellationToken cancellationToken,
        Action<string, string, int> report)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ShopDataSheets.TryLoad(_dataManager, _pluginLog, out var sheets))
        {
            throw new InvalidOperationException("Required shop data sheets are unavailable.");
        }

        var gilShopItemSheet = _dataManager.GetSubrowExcelSheet<GilShopItem>()
            ?? throw new InvalidOperationException("GilShopItem sheet is unavailable.");
        var questSheet = _dataManager.GetExcelSheet<Quest>();

        report("NpcMapping", "NPC-Shop マッピング構築開始...", 0);
        var mappings = BuildNpcMappings(sheets, cancellationToken);
        var territoryNames = CacheTerritoryNames(sheets.TerritorySheet);
        var items = new ShopItemIndex();

        var stats = ProcessGilShopItems(items, sheets.ItemSheet, gilShopItemSheet,
            mappings.GilShopInfos, questSheet, cancellationToken, report);
        stats.AddProcessed(ProcessSpecialShops(items, sheets.ItemSheet, sheets.SpecialShopSheet,
            mappings.SpecialShopInfos, cancellationToken, report));

        var emptyItems = items.Locations.Where(entry => entry.Value.Count == 0).Select(entry => entry.Key).ToList();
        foreach (var itemId in emptyItems)
        {
            items.Locations.Remove(itemId);
            items.Names.Remove(itemId);
        }

        var territoryGroups = BuildTerritoryGroups(mappings.GilShopInfos, mappings.SpecialShopInfos, territoryNames);
        _pluginLog.Information($"[ShopCache:Complete] アイテム {items.Locations.Count}件 / 販売場所 {stats.ProcessedItems}件 / スキップ {stats.SkippedItems}件 / 位置不明除外 {emptyItems.Count}件");
        return new ShopCacheSnapshot(generation, items.Locations, items.Names, territoryNames, territoryGroups);
    }

    private (Dictionary<uint, List<NpcShopInfo>> GilShopInfos, Dictionary<uint, List<NpcShopInfo>> SpecialShopInfos) BuildNpcMappings(
        ShopDataSheets sheets,
        CancellationToken cancellationToken)
    {
        // Step 1: ENpcBaseを走査してNPC → Shop（GilShop + SpecialShop）のマッピングを構築
        return _npcShopMappingBuilder.Build(
            sheets.NpcBaseSheet,
            sheets.NpcResidentSheet,
            sheets.GilShopSheet,
            sheets.SpecialShopSheet,
            sheets.LevelSheet,
            sheets.TerritorySheet,
            sheets.MapSheet,
            cancellationToken);
    }

    private GilShopProcessStats ProcessGilShopItems(
        ShopItemIndex items,
        ExcelSheet<Item> itemSheet,
        SubrowExcelSheet<GilShopItem> gilShopItemSheet,
        Dictionary<uint, List<NpcShopInfo>> npcShopInfos,
        ExcelSheet<Quest>? questSheet,
        CancellationToken cancellationToken,
        Action<string, string, int> report)
    {
        var stats = new GilShopProcessStats();

        // SubrowExcelSheetを親行ごとに走査
        var loggedFirstItem = false;
        foreach (var subrowCollection in gilShopItemSheet)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var shopId = subrowCollection.RowId;

            // 最初のショップの情報をログ出力
            if (IsVerboseLogging && !loggedFirstItem)
            {
                LogVerbose($"SubrowCollection型: {subrowCollection.GetType().FullName}");
                LogVerbose($"最初のショップID: {shopId}");
            }

            foreach (var shopItem in subrowCollection)
            {
                cancellationToken.ThrowIfCancellationRequested();
                stats.IncrementTotal();
                if (stats.TotalShopItems % ProgressUpdateInterval == 0)
                {
                    report("GilShop", $"GilShopItem走査中... {stats.TotalShopItems}件", stats.TotalShopItems);
                }

                // 最初のアイテムの型情報をログ出力
                if (IsVerboseLogging)
                {
                    ShopDataLogHelper.LogFirstTypeMetadata(_pluginLog, "GilShopItem", shopItem, ref loggedFirstItem);
                }

                // Itemプロパティから直接アイテムIDを取得
                var itemId = ShopDataExtractors.GetItemIdFromGilShopItem(shopItem);

                if (itemId == 0)
                {
                    stats.SkipNoItemId();
                    continue;
                }

                if (shopId == 0)
                {
                    stats.SkipNoShopId();
                    continue;
                }

                // このショップを持つNPCを検索
                if (!npcShopInfos.TryGetValue(shopId, out var npcInfoList) || npcInfoList.Count == 0)
                {
                    stats.SkipNoNpcMatch();

                    continue;
                }

                if (!_itemNameResolver.TryCacheName(itemSheet, itemId, items.Names, out _))
                {
                    stats.SkipOther();
                    continue;
                }

                var price = _gilShopItemNotes.GetPrice(shopItem);
                var conditionNote = _gilShopItemNotes.GetCondition(shopItem, questSheet);

                var addedCount = AddItemLocations(
                    items,
                    itemId,
                    npcInfoList,
                    npcInfo => npcInfo.ShopId,
                    npcInfo => npcInfo.ShopName,
                    price,
                    conditionNote);

                stats.AddProcessed(addedCount);
            }
        }

        _pluginLog.Information($"[ShopCache:GilShop] {stats.GetSummary()}");
        return stats;
    }

    private int ProcessSpecialShops(
        ShopItemIndex items,
        ExcelSheet<Item> itemSheet,
        ExcelSheet<SpecialShop> specialShopSheet,
        Dictionary<uint, List<NpcShopInfo>> npcSpecialShopInfos,
        CancellationToken cancellationToken,
        Action<string, string, int> report)
    {
        var specialShopItems = 0;
        var specialShopSkipped = 0;
        var processedItems = 0;
        var loggedFirst = false;

        foreach (var shop in specialShopSheet)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProcessSpecialShop(
                items,
                shop,
                itemSheet,
                npcSpecialShopInfos,
                ref processedItems,
                ref specialShopItems,
                ref specialShopSkipped,
                ref loggedFirst);

            if (processedItems > 0 && processedItems % ProgressUpdateInterval == 0)
            {
                report("SpecialShop", $"SpecialShop走査中... {processedItems}件", processedItems);
            }
        }

        _pluginLog.Information($"[ShopCache:SpecialShop] 追加={specialShopItems}件, スキップ={specialShopSkipped}件");
        return processedItems;
    }

    private void ProcessSpecialShop(
        ShopItemIndex items,
        SpecialShop shop,
        ExcelSheet<Item> itemSheet,
        Dictionary<uint, List<NpcShopInfo>> npcSpecialShopInfos,
        ref int processedItems,
        ref int specialShopItems,
        ref int specialShopSkipped,
        ref bool loggedFirst)
    {
        if (shop.RowId == 0)
        {
            return;
        }

        if (!npcSpecialShopInfos.TryGetValue(shop.RowId, out var npcInfoList) || npcInfoList.Count == 0)
        {
            return;
        }

        var shopName = ShopNameFormatter.GetSpecialShopName(shop.RowId, shop.Name.ToString());

        for (var entryIndex = 0; entryIndex < shop.Item.Count; entryIndex++)
        {
            var entry = shop.Item[entryIndex];
            if (IsVerboseLogging)
            {
                ShopDataLogHelper.LogFirstTypeMetadata(_pluginLog, "SpecialShopEntry", entry, ref loggedFirst);
            }
            ProcessSpecialShopEntry(
                items,
                entry,
                itemSheet,
                npcInfoList,
                shop.RowId,
                shopName,
                ref processedItems,
                ref specialShopItems,
                ref specialShopSkipped);
        }
    }

    private void ProcessSpecialShopEntry(
        ShopItemIndex items,
        SpecialShop.ItemStruct entry,
        ExcelSheet<Item> itemSheet,
        IReadOnlyList<NpcShopInfo> npcInfoList,
        uint shopId,
        string shopName,
        ref int processedItems,
        ref int specialShopItems,
        ref int specialShopSkipped)
    {
        foreach (var extracted in _specialShopEntryExtractor.Extract(entry))
        {
            var itemId = extracted.ItemId;
            if (itemId == 0)
            {
                continue;
            }

            if (!_itemNameResolver.TryCacheName(itemSheet, itemId, items.Names, out _))
            {
                specialShopSkipped++;
                continue;
            }

            var addedCount = AddItemLocations(
                items,
                itemId,
                npcInfoList,
                _ => shopId,
                _ => shopName,
                0,
                extracted.CostNote);

            processedItems += addedCount;
            specialShopItems += addedCount;
        }
    }

    private static int AddItemLocations(
        ShopItemIndex items,
        uint itemId,
        IReadOnlyList<NpcShopInfo> npcInfoList,
        Func<NpcShopInfo, uint> shopIdSelector,
        Func<NpcShopInfo, string> shopNameSelector,
        int price,
        string conditionNote)
    {
        if (!items.Locations.TryGetValue(itemId, out var locations))
        {
            locations = new List<ShopLocationInfo>();
            items.Locations[itemId] = locations;
        }

        var addedCount = 0;

        // 各NPCの販売場所を追加（位置情報があるもののみ）
        foreach (var npcInfo in npcInfoList)
        {
            if (!ShopLocationValidator.IsValid(npcInfo))
            {
                continue;
            }

            var shopId = shopIdSelector(npcInfo);
            var shopName = shopNameSelector(npcInfo);

            // 重複チェック（同じショップ・同じNPCは追加しない）
            if (locations.Any(existing =>
                existing.ShopId == shopId &&
                existing.NpcName == npcInfo.NpcName &&
                existing.TerritoryTypeId == npcInfo.TerritoryTypeId))
            {
                continue;
            }

            locations.Add(new ShopLocationInfo(
                shopId,
                shopName,
                npcInfo.NpcName,
                npcInfo.TerritoryTypeId,
                npcInfo.AreaName,
                npcInfo.SubAreaName,
                npcInfo.MapId,
                npcInfo.MapX,
                npcInfo.MapY,
                price,
                conditionNote,
                npcInfo.IsManuallyAdded));

            addedCount++;
        }

        return addedCount;
    }


    private static Dictionary<uint, string> CacheTerritoryNames(ExcelSheet<TerritoryType> territorySheet)
    {
        var names = new Dictionary<uint, string>();
        foreach (var territory in territorySheet)
        {
            if (territory.RowId == 0)
            {
                continue;
            }

            var name = territory.PlaceName.ValueNullable?.Name.ToString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            names[territory.RowId] = name;
        }
        return names;
    }

    private static void CollectTerritoryIds(
        Dictionary<uint, List<NpcShopInfo>> source,
        HashSet<uint> ids)
    {
        // キャッシュ済みNPC情報からユニークなエリアIDだけを抽出する
        foreach (var list in source.Values)
        {
            foreach (var info in list)
            {
                if (info.TerritoryTypeId == 0)
                {
                    continue;
                }

                ids.Add(info.TerritoryTypeId);
            }
        }
    }

    private void LogVerbose(string message)
    {
        if (!IsVerboseLogging)
        {
            return;
        }

        _pluginLog.Information(message);
    }

    private static IReadOnlyList<ShopTerritoryGroup> BuildTerritoryGroups(
        Dictionary<uint, List<NpcShopInfo>> gilShopNpcInfos,
        Dictionary<uint, List<NpcShopInfo>> specialShopNpcInfos,
        Dictionary<uint, string> territoryNames)
    {
        var ids = new HashSet<uint>();
        CollectTerritoryIds(gilShopNpcInfos, ids);
        CollectTerritoryIds(specialShopNpcInfos, ids);

        // 同名エリアは代表IDにまとめる（最小IDで固定）
        return ids
            .Select(id =>
            {
                var name = territoryNames.GetValueOrDefault(id, string.Empty);
                return new { Id = id, Name = name };
            })
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Name))
            .GroupBy(entry => entry.Name, StringComparer.Ordinal)
            .Select(group =>
            {
                var territoryIds = group
                    .Select(entry => entry.Id)
                    .OrderBy(id => id)
                    .ToList();
                return new ShopTerritoryGroup(
                    group.Key,
                    territoryIds[0],
                    territoryIds);
            })
            .OrderBy(group => group.TerritoryName, StringComparer.Ordinal)
            .ToList();
    }

    private sealed class ShopItemIndex
    {
        public Dictionary<uint, List<ShopLocationInfo>> Locations { get; } = new();
        public Dictionary<uint, string> Names { get; } = new();
    }

    private sealed record ShopCacheSnapshot(
        int Version,
        Dictionary<uint, List<ShopLocationInfo>> Locations,
        Dictionary<uint, string> Names,
        Dictionary<uint, string> TerritoryNames,
        IReadOnlyList<ShopTerritoryGroup> TerritoryGroups);
}
