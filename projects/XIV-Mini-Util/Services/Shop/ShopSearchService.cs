// Path: projects/XIV-Mini-Util/Services/ShopSearchService.cs
// Description: 販売場所検索の実行と出力を統括する
// Reason: 検索・ソート・出力の責務をまとめて扱いやすくするため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/ShopDataCache.cs, projects/XIV-Mini-Util/Services/MapService.cs, projects/XIV-Mini-Util/Services/ChatService.cs
using Dalamud.Plugin.Services;
using XivMiniUtil;
using XivMiniUtil.Services.Common;

namespace XivMiniUtil.Services.Shop;

public sealed class ShopSearchService
{
    private readonly ShopDataCache _shopDataCache;
    private readonly Action<ShopLocationInfo> _setMapMarker;
    private readonly Action<ShopLocationInfo> _teleport;
    private readonly Action<string, IReadOnlyList<ShopLocationInfo>> _postResults;
    private readonly Action<string> _postError;
    private readonly Configuration _configuration;
    private readonly IPluginLog _pluginLog;

    public ShopSearchService(
        ShopDataCache shopDataCache,
        MapService mapService,
        ChatService chatService,
        TeleportService teleportService,
        Configuration configuration,
        IPluginLog pluginLog)
        : this(shopDataCache, mapService.SetMapMarker,
            location => teleportService.TeleportToNearestAetheryte(location),
            (name, locations) => chatService.PostSearchResult(name, locations, 3), chatService.PostError,
            configuration, pluginLog)
    {
    }

    internal ShopSearchService(
        ShopDataCache shopDataCache,
        Action<ShopLocationInfo> setMapMarker,
        Action<ShopLocationInfo> teleport,
        Action<string, IReadOnlyList<ShopLocationInfo>> postResults,
        Action<string> postError,
        Configuration configuration,
        IPluginLog pluginLog)
    {
        _shopDataCache = shopDataCache;
        _setMapMarker = setMapMarker;
        _teleport = teleport;
        _postResults = postResults;
        _postError = postError;
        _configuration = configuration;
        _pluginLog = pluginLog;
    }

    public event Action<SearchResult>? OnSearchCompleted;

    public SearchResult Search(uint itemId)
    {
        if (itemId == 0)
        {
            return NotifyResult(new SearchResult(0, string.Empty, Array.Empty<ShopLocationInfo>(), false, "アイテムIDが取得できませんでした。"));
        }

        if (!_shopDataCache.IsInitialized)
        {
            return NotifyResult(new SearchResult(itemId, _shopDataCache.GetItemName(itemId), Array.Empty<ShopLocationInfo>(), false, "ショップデータを準備中です。"));
        }

        var locations = _shopDataCache.GetShopLocations(itemId, out var itemName);
        if (locations.Count == 0)
        {
            var error = _shopDataCache.HasNpcSale(itemId)
                ? "NPCショップで販売されていますが、NPCの位置を特定できませんでした。"
                : "このアイテムはNPCショップでは販売されていません。";
            return NotifyResult(new SearchResult(itemId, _shopDataCache.GetItemName(itemId), locations, false, error));
        }

        var sorted = SortByPriority(locations);
        RunEffect(_pluginLog, "マップマーカーの設定", () => _setMapMarker(sorted[0]));
        if (_configuration.ShopSearchAutoTeleportEnabled)
            RunEffect(_pluginLog, "自動テレポ", () => _teleport(sorted[0]));
        if (_configuration.ShopSearchEchoEnabled)
            RunEffect(_pluginLog, "検索結果のチャット出力", () => _postResults(itemName, sorted));

        return NotifyResult(new SearchResult(itemId, itemName, sorted, true, null));
    }

    private SearchResult NotifyResult(SearchResult result)
    {
        if (!result.Success && result.ErrorMessage is { Length: > 0 } message)
            RunEffect(_pluginLog, "検索エラーのチャット出力", () => _postError(message));

        if (OnSearchCompleted is { } completed)
        {
            foreach (Action<SearchResult> handler in completed.GetInvocationList())
                RunEffect(_pluginLog, "検索完了通知", () => handler(result));
        }

        return result;
    }

    internal static void RunEffect(IPluginLog log, string operation, Action effect)
    {
        try
        {
            effect();
        }
        catch (Exception ex)
        {
            log.Error(ex, $"{operation}に失敗しました。");
        }
    }

    private IReadOnlyList<ShopLocationInfo> SortByPriority(IReadOnlyList<ShopLocationInfo> locations)
    {
        var priority = _configuration.ShopSearchAreaPriority;
        var priorityIndex = new Dictionary<uint, int>(priority.Count);
        var priorityNameIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < priority.Count; i++)
        {
            priorityIndex[priority[i]] = i;

            var territoryName = _shopDataCache.GetTerritoryName(priority[i]);
            if (!string.IsNullOrWhiteSpace(territoryName) && !priorityNameIndex.ContainsKey(territoryName))
            {
                // 先に登録された優先度を維持する
                priorityNameIndex[territoryName] = i;
            }
        }

        // 優先度指定の有無でグループ化し、指定済みは順序、それ以外は名称順にする
        // 同じエリア内では手動登録NPCを最後に表示
        return locations
            .OrderBy(location => IsPriorityLocation(location, priorityIndex, priorityNameIndex) ? 0 : 1)
            .ThenBy(location => GetPriorityIndex(location, priorityIndex, priorityNameIndex))
            .ThenBy(location => location.AreaName, StringComparer.Ordinal)
            .ThenBy(location => location.IsManuallyAdded ? 1 : 0) // 手動登録は同エリア内で最後
            .ThenBy(location => location.NpcName, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsPriorityLocation(
        ShopLocationInfo location,
        IReadOnlyDictionary<uint, int> priorityIndex,
        IReadOnlyDictionary<string, int> priorityNameIndex)
    {
        if (priorityIndex.ContainsKey(location.TerritoryTypeId))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(location.AreaName) && priorityNameIndex.ContainsKey(location.AreaName);
    }

    private static int GetPriorityIndex(
        ShopLocationInfo location,
        IReadOnlyDictionary<uint, int> priorityIndex,
        IReadOnlyDictionary<string, int> priorityNameIndex)
    {
        if (priorityIndex.TryGetValue(location.TerritoryTypeId, out var idIndex))
        {
            return idIndex;
        }

        if (!string.IsNullOrWhiteSpace(location.AreaName)
            && priorityNameIndex.TryGetValue(location.AreaName, out var nameIndex))
        {
            return nameIndex;
        }

        return int.MaxValue;
    }
}
