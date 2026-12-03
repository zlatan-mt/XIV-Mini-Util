// Path: projects/XIV-Mini-Util/Services/TeleportService.cs
// Description: マップ座標から最寄りのエーテライトを検索してテレポする
// Reason: 検索結果の場所へ素早く移動できるようにするため
// RELEVANT FILES: projects/XIV-Mini-Util/Windows/ShopSearchResultWindow.cs, projects/XIV-Mini-Util/Models/Shop/ShopLocationInfo.cs
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace XivMiniUtil.Services.Common;

public sealed class TeleportService
{
    private readonly IDataManager _dataManager;
    private readonly IAetheryteList _aetheryteList;
    private readonly IPluginLog _pluginLog;
    private readonly Dictionary<uint, List<AetheryteEntry>> _aetheryteByTerritory = new();
    private bool _aetheryteCacheReady;

    public TeleportService(IDataManager dataManager, IAetheryteList aetheryteList, IPluginLog pluginLog)
    {
        _dataManager = dataManager;
        _aetheryteList = aetheryteList;
        _pluginLog = pluginLog;
    }

    /// <summary>
    /// 指定した販売場所の最寄りエーテライトにテレポする
    /// </summary>
    public unsafe bool TeleportToNearestAetheryte(ShopLocationInfo location)
    {
        var aetheryte = FindNearestAetheryte(location.TerritoryTypeId, location.MapX, location.MapY);
        if (aetheryte == null)
        {
            _pluginLog.Warning($"最寄りエーテライトが見つかりません: {location.AreaName}");
            return false;
        }

        var aetheryteId = aetheryte.AetheryteId;
        var aetheryteName = aetheryte.Name;

        // テレポ実行
        var telepo = Telepo.Instance();
        if (telepo == null)
        {
            _pluginLog.Error("Telepoインスタンスの取得に失敗しました。");
            return false;
        }

        var destination = _aetheryteList.FirstOrDefault(entry => entry.AetheryteId == aetheryteId);
        if (destination == null)
        {
            _pluginLog.Warning($"エーテライト未解放: {aetheryteName} (ID:{aetheryteId})");
            return false;
        }

        var result = telepo->Teleport(aetheryteId, destination.SubIndex);
        if (result)
        {
            _pluginLog.Information($"テレポ開始: {aetheryteName} (ID:{aetheryteId})");
        }
        else
        {
            _pluginLog.Warning($"テレポに失敗しました: {aetheryteName} (ID:{aetheryteId})");
        }

        return result;
    }

    /// <summary>
    /// 指定した販売場所の最寄りエーテライト情報を取得
    /// </summary>
    public AetheryteInfo? GetNearestAetheryteInfo(ShopLocationInfo location) =>
        GetNearestAetheryteInfo(location, unlocked: null);

    internal AetheryteInfo? GetNearestAetheryteInfo(ShopLocationInfo location, IReadOnlySet<uint>? unlocked)
    {
        var aetheryte = FindNearestAetheryte(location.TerritoryTypeId, location.MapX, location.MapY, unlocked);
        if (aetheryte == null)
        {
            return null;
        }

        return new AetheryteInfo(aetheryte.AetheryteId, aetheryte.Name);
    }

    /// <summary>
    /// 指定したエーテライトがアンロック済みかチェック
    /// </summary>
    public bool IsAetheryteUnlocked(uint aetheryteId) =>
        _aetheryteList.Any(entry => entry.AetheryteId == aetheryteId);

    internal void ReadUnlockedAetherytes(HashSet<uint> destination)
    {
        destination.Clear();
        foreach (var entry in _aetheryteList)
            destination.Add(entry.AetheryteId);
    }

    private AetheryteEntry? FindNearestAetheryte(uint territoryTypeId, float mapX, float mapY, IReadOnlySet<uint>? unlocked = null)
    {
        EnsureAetheryteCache();
        if (!_aetheryteCacheReady)
        {
            return null;
        }

        if (unlocked == null)
        {
            var current = new HashSet<uint>();
            ReadUnlockedAetherytes(current);
            unlocked = current;
        }

        if (_aetheryteByTerritory.TryGetValue(territoryTypeId, out var entries)
            && SelectNearest(entries, unlocked, mapX, mapY) is { } nearest)
            return nearest;

        return FindRelatedAetheryte(territoryTypeId, unlocked);
    }

    internal static AetheryteEntry? SelectNearest(
        IEnumerable<AetheryteEntry> entries, IReadOnlySet<uint> unlocked, float mapX, float mapY)
    {
        AetheryteEntry? nearest = null;
        var minDistance = float.PositiveInfinity;
        foreach (var entry in entries)
        {
            if (!unlocked.Contains(entry.AetheryteId)) continue;

            var dx = entry.MapX - mapX;
            var dy = entry.MapY - mapY;
            var distance = dx * dx + dy * dy;
            if (distance < minDistance)
            {
                minDistance = distance;
                nearest = entry;
            }
        }

        return nearest;
    }

    private AetheryteEntry? FindRelatedAetheryte(uint territoryTypeId, IReadOnlySet<uint> unlocked)
    {
        // 三大都市の関連マッピング
        var relatedTerritories = new Dictionary<uint, uint>
        {
            { 128, 129 }, // リムサ上甲板層 → 下甲板層
            { 129, 129 }, // リムサ下甲板層
            { 130, 130 }, // ウルダハ・ナル回廊
            { 131, 130 }, // ウルダハ・ザル回廊 → ナル回廊
            { 132, 132 }, // グリダニア新市街
            { 133, 132 }, // グリダニア旧市街 → 新市街
        };

        if (!relatedTerritories.TryGetValue(territoryTypeId, out var mainTerritoryId))
        {
            return null;
        }

        if (!_aetheryteByTerritory.TryGetValue(mainTerritoryId, out var entries) || entries.Count == 0)
        {
            return null;
        }

        return entries.FirstOrDefault(entry => unlocked.Contains(entry.AetheryteId));
    }

    internal static bool MatchesAetheryteMarker(byte dataType, uint dataKey, uint aetheryteId) =>
        dataType == 3 && dataKey == aetheryteId;

    private void EnsureAetheryteCache()
    {
        if (_aetheryteCacheReady)
        {
            return;
        }

        var aetheryteSheet = _dataManager.GetExcelSheet<Aetheryte>();
        var markerSheet = _dataManager.GetSubrowExcelSheet<MapMarker>();
        if (aetheryteSheet == null || markerSheet == null)
        {
            return;
        }

        foreach (var aetheryte in aetheryteSheet)
        {
            if (aetheryte.RowId == 0)
            {
                continue;
            }

            if (!aetheryte.IsAetheryte)
            {
                continue;
            }

            var aetheryteMap = aetheryte.Map.ValueNullable;
            if (aetheryteMap == null)
            {
                continue;
            }

            var territoryId = aetheryte.Territory.RowId;
            if (territoryId == 0)
            {
                continue;
            }

            var map = aetheryteMap.Value;
            if (map.SizeFactor == 0 || !markerSheet.TryGetRow(map.MapMarkerRange, out var markers))
            {
                continue;
            }

            MapMarker? match = null;
            foreach (var marker in markers)
            {
                if (MatchesAetheryteMarker(marker.DataType, marker.DataKey.RowId, aetheryte.RowId))
                {
                    match = marker;
                    break;
                }
            }

            if (match is not { } aetheryteMarker) continue;
            var mapX = MapCoordinateConverter.ConvertFromMarker(aetheryteMarker.X, map.SizeFactor);
            var mapY = MapCoordinateConverter.ConvertFromMarker(aetheryteMarker.Y, map.SizeFactor);
            var name = aetheryte.PlaceName.ValueNullable?.Name.ToString() ?? "不明";

            if (!_aetheryteByTerritory.TryGetValue(territoryId, out var list))
            {
                list = new List<AetheryteEntry>();
                _aetheryteByTerritory[territoryId] = list;
            }

            list.Add(new AetheryteEntry(aetheryte.RowId, territoryId, name, mapX, mapY));
        }

        _aetheryteCacheReady = true;
    }

}

public sealed record AetheryteInfo(uint AetheryteId, string Name);

public sealed record AetheryteEntry(
    uint AetheryteId,
    uint TerritoryTypeId,
    string Name,
    float MapX,
    float MapY);
