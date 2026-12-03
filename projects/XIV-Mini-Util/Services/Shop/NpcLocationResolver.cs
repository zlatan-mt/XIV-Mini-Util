// Path: projects/XIV-Mini-Util/Services/NpcLocationResolver.cs
// Description: NPCの位置情報をLevel/LGB/手動データから解決する
// Reason: ShopDataCacheの責務を分離して保守性を高める
// RELEVANT FILES: projects/XIV-Mini-Util/Services/ShopDataCache.cs
using Dalamud.Plugin.Services;
using System.Numerics;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using XivMiniUtil.Services.Common;

namespace XivMiniUtil.Services.Shop;

internal sealed class NpcLocationResolver
{
    private readonly IDataManager _dataManager;
    private readonly IPluginLog _pluginLog;

    public NpcLocationResolver(IDataManager dataManager, IPluginLog pluginLog)
    {
        _dataManager = dataManager;
        _pluginLog = pluginLog;
    }

    public Dictionary<uint, List<NpcLocationInfo>> BuildNpcLocationMapping(
        ExcelSheet<Level> levelSheet,
        ExcelSheet<TerritoryType> territorySheet,
        ExcelSheet<Map> mapSheet,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<uint, List<NpcLocationInfo>>();
        foreach (var level in levelSheet)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (level.Type == 8 && level.Object.RowId != 0
                && level.Territory.ValueNullable is { } territory && level.Map.ValueNullable is { SizeFactor: > 0 } map)
            {
                AddLocation(result, level.Object.RowId, CreateLocation(territory, map, level.X, level.Z));
            }
        }

        var mapsByTerritory = mapSheet.Where(map => map.SizeFactor > 0).ToLookup(map => map.TerritoryType.RowId);
        foreach (var territory in territorySheet)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bg = territory.Bg.ToString();
            var levelIndex = bg.IndexOf("/level/", StringComparison.Ordinal);
            if (territory.RowId == 0 || levelIndex < 0)
                continue;

            var maps = mapsByTerritory[territory.RowId].ToDictionary(map => map.RowId);
            if (territory.Map.ValueNullable is { SizeFactor: > 0 } mainMap)
                maps.TryAdd(mainMap.RowId, mainMap);
            if (maps.Count == 0)
                continue;

            var basePath = $"bg/{bg[..(levelIndex + 7)]}";
            var placements = new List<(uint NpcId, Vector3 Position)>();
            var ranges = new List<MapRange>();
            ReadPlacementFile($"{basePath}planevent.lgb", placements, ranges, cancellationToken);
            ReadPlacementFile($"{basePath}bg.lgb", placements, ranges, cancellationToken);
            if (maps.Count > 1)
                ReadPlacementFile($"{basePath}planmap.lgb", placements, ranges, cancellationToken);

            var soleMapId = maps.Count == 1 ? maps.Keys.First() : 0;
            foreach (var (npcId, position) in placements)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var mapId = soleMapId != 0 ? soleMapId : ResolvePlacementMap(position, ranges);
                if (maps.TryGetValue(mapId, out var map))
                    AddLocation(result, npcId, CreateLocation(territory, map, position.X, position.Z));
            }
        }

        foreach (var (npcId, location) in ManualNpcLocations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ResolveManualLocation(territorySheet, location.TerritoryId, location.AreaName, location.X, location.Y) is { } manual)
                AddLocation(result, npcId, manual);
        }

        _pluginLog.Debug($"NPC位置取得: {result.Count} ID");
        return result;
    }

    internal static NpcLocationInfo? ResolveManualLocation(
        ExcelSheet<TerritoryType> territories, uint territoryId, string areaName, float x, float y)
    {
        if (territories.GetRowOrDefault(territoryId) is not { } territory
            || territory.Map.ValueNullable is not { SizeFactor: > 0 } map)
            return null;

        return new NpcLocationInfo(territoryId, areaName, string.Empty, map.RowId, x, y, IsManuallyAdded: true);
    }

    internal static void AddLocation(Dictionary<uint, List<NpcLocationInfo>> locations, uint npcId, NpcLocationInfo location)
    {
        if (!locations.TryGetValue(npcId, out var entries))
        {
            entries = new List<NpcLocationInfo>();
            locations.Add(npcId, entries);
        }

        if (!entries.Exists(existing => existing.TerritoryTypeId == location.TerritoryTypeId
            && existing.MapId == location.MapId && existing.MapX == location.MapX && existing.MapY == location.MapY))
        {
            entries.Add(location);
        }
    }

    private static NpcLocationInfo CreateLocation(TerritoryType territory, Map map, float x, float z) =>
        new(territory.RowId,
            territory.PlaceName.ValueNullable?.Name.ToString() ?? string.Empty,
            map.PlaceNameSub.ValueNullable?.Name.ToString() ?? string.Empty,
            map.RowId,
            MapCoordinateConverter.ConvertFromFloat(x, map.OffsetX, map.SizeFactor, false),
            MapCoordinateConverter.ConvertFromFloat(z, map.OffsetY, map.SizeFactor, false));

    private void ReadPlacementFile(
        string path,
        List<(uint NpcId, Vector3 Position)> placements,
        List<MapRange> ranges,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LgbFile? file;
        try
        {
            file = _dataManager.GetFile<LgbFile>(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _pluginLog.Debug($"LGBファイル解析エラー: {path} - {ex.Message}");
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (file == null)
            return;

        foreach (var layer in file.Layers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var instance in layer.InstanceObjects)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var transform = instance.Transform;
                var position = new Vector3(transform.Translation.X, transform.Translation.Y, transform.Translation.Z);
                if (instance.Object is LayerCommon.ENPCInstanceObject npc && npc.ParentData.ParentData.BaseId != 0)
                {
                    placements.Add((npc.ParentData.ParentData.BaseId, position));
                }
                else if (instance.Object is LayerCommon.MapRangeInstanceObject range
                    && range.MapEnabled != 0 && range.ParentData.Enabled != 0 && range.Map != 0)
                {
                    var rotation = Quaternion.CreateFromYawPitchRoll(
                        transform.Rotation.Y, transform.Rotation.X, transform.Rotation.Z);
                    var scale = new Vector3(transform.Scale.X, transform.Scale.Y, transform.Scale.Z);
                    ranges.Add(new MapRange(range.Map, range.ParentData.Priority, range.ParentData.TriggerBoxShape,
                        position, Quaternion.Inverse(rotation), Vector3.Abs(scale)));
                }
            }
        }
    }

    internal static uint ResolvePlacementMap(Vector3 position, IReadOnlyList<MapRange> ranges)
    {
        var bestPriority = int.MinValue;
        uint mapId = 0;
        foreach (var range in ranges)
        {
            if (range.Priority < bestPriority || !range.Contains(position))
                continue;

            var candidate = range.HasKnownShape ? range.MapId : 0;
            if (range.Priority > bestPriority)
            {
                bestPriority = range.Priority;
                mapId = candidate;
            }
            else if (mapId != candidate)
            {
                mapId = 0;
            }
        }

        return mapId;
    }

    internal readonly record struct MapRange(uint MapId, short Priority, TriggerBoxShape Shape,
        Vector3 Center, Quaternion InverseRotation, Vector3 Extent)
    {
        public bool HasKnownShape => Shape is TriggerBoxShape.TriggerBoxShapeBox
            or TriggerBoxShape.TriggerBoxShapeCylinder or TriggerBoxShape.TriggerBoxShapeSphere;

        public bool Contains(Vector3 position)
        {
            if (Extent.X <= 0 || Extent.Y <= 0 || Extent.Z <= 0)
                return false;
            var local = Vector3.Transform(position - Center, InverseRotation) / Extent;
            return Shape switch
            {
                TriggerBoxShape.TriggerBoxShapeCylinder => MathF.Abs(local.Y) <= 1 && local.X * local.X + local.Z * local.Z <= 1,
                TriggerBoxShape.TriggerBoxShapeSphere => local.LengthSquared() <= 1,
                _ => MathF.Abs(local.X) <= 1 && MathF.Abs(local.Y) <= 1 && MathF.Abs(local.Z) <= 1,
            };
        }
    }

    /// <summary>
    /// ゲームデータに位置情報がないNPCのフォールバック位置データ
    /// </summary>
    private static readonly Dictionary<uint, (uint TerritoryId, string AreaName, float X, float Y)> ManualNpcLocations = new()
    {
        // リムサ・ロミンサ下甲板のよろず屋（オーシャンフィッシング関連）
        // NPC ID 1005422 - Merchant & Mender at Limsa Lominsa Lower Decks (3.3, 12.9)
        { 1005422, (129, "リムサ・ロミンサ：下甲板層", 3.3f, 12.9f) },
    };
}

internal sealed record NpcLocationInfo(
    uint TerritoryTypeId,
    string AreaName,
    string SubAreaName,
    uint MapId,
    float MapX,
    float MapY,
    bool IsManuallyAdded = false);
