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
    private volatile ShopNameIndex? _nameIndex;
    private readonly NpcLocationResolver _npcLocationResolver;
    private readonly EnpcDataShopResolver _enpcDataShopResolver;
    private readonly NpcNameResolver _npcNameResolver;
    private readonly GilShopItemNotes _gilShopItemNotes;
    private readonly NpcShopInfoRegistry _npcShopInfoRegistry;
    private readonly ItemNameResolver _itemNameResolver;
    private readonly NpcShopMappingBuilder _npcShopMappingBuilder;
    private readonly ShopCacheBuildCoordinator _buildCoordinator = new();
    private ExcelSheet<TerritoryType>? _territorySheet;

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
        _npcLocationResolver = new NpcLocationResolver(dataManager, pluginLog);
        _enpcDataShopResolver = new EnpcDataShopResolver();
        _npcNameResolver = new NpcNameResolver();
        _gilShopItemNotes = new GilShopItemNotes();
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
    private bool IsVerboseLogging => _configuration.DevModeEnabled;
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
        _buildCoordinator.Cancel(() =>
        {
            if (_buildStatus.State == ShopCacheBuildState.Running)
            {
                _buildStatus = new ShopCacheBuildStatus(
                    ShopCacheBuildState.Canceled, "Canceled", "ショップデータ構築をキャンセルしました。", 0, 0);
            }
        });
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

    internal bool HasNpcSale(uint itemId) => _snapshot?.Names.ContainsKey(itemId) == true;

    public string GetItemName(uint itemId) =>
        _snapshot?.Names.GetValueOrDefault(itemId) ?? _nameIndex?.GetItemName(itemId) ?? string.Empty;

    public uint GetItemIdFromStain(byte stainId)
    {
        var candidates = GetStainItemCandidates(stainId);
        return candidates.Count == 0 ? 0 : candidates[0];
    }

    internal IReadOnlyList<uint> GetStainItemCandidates(uint stainId) =>
        _nameIndex?.GetStainItemCandidates(stainId) ?? Array.Empty<uint>();

    public uint GetItemIdFromName(string itemName) => _nameIndex?.GetItemIdFromName(itemName) ?? 0;

    public bool IsStainItemId(uint itemId) => _nameIndex?.IsStainItem(itemId) == true;

    public bool IsLikelyColorantItemId(uint itemId) => _nameIndex?.IsColorant(itemId) == true;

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

    public IEnumerable<(uint Id, string Name)> SearchItemsByName(
        string query, int limit = 50, CancellationToken cancellationToken = default)
    {
        var snapshot = _snapshot;
        if (snapshot == null || limit <= 0 || string.IsNullOrWhiteSpace(query))
            yield break;

        var trimmedQuery = query.Trim();
        foreach (var (id, name) in snapshot.Names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!name.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase))
                continue;

            yield return (id, name);
            if (--limit == 0)
                yield break;
        }
    }

    private Task StartBuildAsync(bool rebuild, string reason)
    {
        return _buildCoordinator.Start(
            rebuild,
            (generation, token) => BuildCacheSafeAsync(generation, token),
            () => _buildStatus = new ShopCacheBuildStatus(
                ShopCacheBuildState.Running, "Start", $"ショップデータ構築開始({reason})...", 0, 0));
    }

    private Task BuildCacheSafeAsync(int generation, CancellationToken cancellationToken)
    {
        void Report(ShopCacheBuildState state, string phase, string message, int processed = 0)
        {
            _buildCoordinator.IfCurrent(generation, () =>
                _buildStatus = new ShopCacheBuildStatus(state, phase, message, processed, 0));
        }

        try
        {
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
        if (!ShopDataSheets.TryLoad(_dataManager, _pluginLog, out var sheets, cancellationToken))
        {
            throw new InvalidOperationException("Required shop data sheets are unavailable.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var gilShopItemSheet = _dataManager.GetSubrowExcelSheet<GilShopItem>()
            ?? throw new InvalidOperationException("GilShopItem sheet is unavailable.");
        cancellationToken.ThrowIfCancellationRequested();
        var stains = _dataManager.GetExcelSheet<Stain>();
        cancellationToken.ThrowIfCancellationRequested();
        var tomestones = _dataManager.GetExcelSheet<TomestonesItem>();
        var nameIndex = new ShopNameIndex(sheets.ItemSheet, stains, cancellationToken);
        _buildCoordinator.IfCurrent(generation, () => _nameIndex = nameIndex);
        var specialShopEntries = new SpecialShopEntryExtractor(new SpecialShopCostNoteBuilder(sheets.ItemSheet, tomestones));

        report("NpcMapping", "NPC-Shop マッピング構築開始...", 0);
        var mappings = BuildNpcMappings(sheets, cancellationToken);
        var territoryNames = CacheTerritoryNames(sheets.TerritorySheet);
        var items = new ShopItemIndex();

        var stats = ProcessGilShopItems(items, sheets.ItemSheet, gilShopItemSheet,
            mappings.GilShopInfos, cancellationToken, report);
        stats.AddProcessed(ProcessSpecialShops(items, sheets.ItemSheet, sheets.SpecialShopSheet,
            mappings.SpecialShopInfos, specialShopEntries, cancellationToken, report));

        var territoryGroups = BuildTerritoryGroups(mappings.GilShopInfos, mappings.SpecialShopInfos, territoryNames);
        _pluginLog.Information($"[ShopCache:Complete] アイテム {items.Locations.Count}件 / 販売場所 {stats.ProcessedItems}件 / スキップ {stats.SkippedItems}件 / 位置不明 {items.Names.Count - items.Locations.Count}件");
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
            sheets.TopicSelectSheet,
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
                var conditionNote = _gilShopItemNotes.GetCondition(shopItem);

                var addedCount = AddItemLocations(
                    items,
                    itemId,
                    npcInfoList,
                    shopId, npcInfoList[0].ShopName, price, conditionNote, 1, shopItem.IsHQ,
                    $"{string.Join(",", shopItem.QuestRequired.Select(quest => quest.RowId))}|"
                    + $"{shopItem.AchievementRequired.RowId}:{shopItem.StateRequired}:{shopItem.Patch}");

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
        SpecialShopEntryExtractor specialShopEntries,
        CancellationToken cancellationToken,
        Action<string, string, int> report)
    {
        var specialShopItems = 0;
        var specialShopSkipped = 0;
        var processedItems = 0;
        var loggedFirst = false;
        var lastProgressBucket = 0;

        foreach (var shop in specialShopSheet)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProcessSpecialShop(
                items,
                shop,
                itemSheet,
                npcSpecialShopInfos,
                specialShopEntries,
                cancellationToken,
                ref processedItems,
                ref specialShopItems,
                ref specialShopSkipped,
                ref loggedFirst);

            if (TryAdvanceProgress(processedItems, ref lastProgressBucket))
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
        SpecialShopEntryExtractor specialShopEntries,
        CancellationToken cancellationToken,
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
            cancellationToken.ThrowIfCancellationRequested();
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
                shop,
                shopName,
                specialShopEntries,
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
        SpecialShop shop,
        string shopName,
        SpecialShopEntryExtractor specialShopEntries,
        ref int processedItems,
        ref int specialShopItems,
        ref int specialShopSkipped)
    {
        foreach (var extracted in specialShopEntries.Extract(shop, entry))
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
                shop.RowId, shopName, 0, extracted.CostNote,
                extracted.ReceiveCount, extracted.ReceiveHq, extracted.Transaction);

            processedItems += addedCount;
            specialShopItems += addedCount;
        }
    }

    internal static bool TryAdvanceProgress(int processed, ref int lastBucket)
    {
        var bucket = processed / ProgressUpdateInterval;
        if (bucket <= lastBucket)
            return false;

        lastBucket = bucket;
        return true;
    }

    internal static int AddItemLocations(
        ShopItemIndex items, uint itemId, IReadOnlyList<NpcShopInfo> npcInfoList,
        uint shopId, string shopName, int price, string conditionNote,
        uint receiveCount, bool receiveHq, string transaction)
    {
        var addedCount = 0;
        foreach (var npcInfo in npcInfoList)
        {
            if (!ShopLocationValidator.IsValid(npcInfo) || !items.Seen.Add(new ShopLocationKey(
                    itemId, shopId, npcInfo.NpcId, npcInfo.TerritoryTypeId, npcInfo.MapId,
                    npcInfo.MapX, npcInfo.MapY, price, receiveCount, receiveHq, transaction)))
                continue;

            if (!items.Locations.TryGetValue(itemId, out var locations))
            {
                locations = new List<ShopLocationInfo>();
                items.Locations.Add(itemId, locations);
            }

            locations.Add(new ShopLocationInfo(
                shopId, shopName, npcInfo.NpcName, npcInfo.TerritoryTypeId, npcInfo.AreaName, npcInfo.SubAreaName,
                npcInfo.MapId, npcInfo.MapX, npcInfo.MapY, price, conditionNote, npcInfo.IsManuallyAdded,
                npcInfo.NpcId, receiveCount, receiveHq));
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

    internal readonly record struct ShopLocationKey(
        uint ItemId, uint ShopId, uint NpcId, uint TerritoryId, uint MapId, float X, float Y,
        int Price, uint Count, bool Hq, string Transaction);

    internal sealed class ShopItemIndex
    {
        public HashSet<ShopLocationKey> Seen { get; } = new();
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
