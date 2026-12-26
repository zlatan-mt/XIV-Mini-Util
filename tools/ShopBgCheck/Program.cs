using Lumina;
using Lumina.Data;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;

// After a game patch, check the files skipped by NpcLocationResolver.
// Exit 0 = safe to skip, 1 = review placements, 2 = incomplete check.
if (args.Length != 1 || !Directory.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: dotnet run --project tools/ShopBgCheck -c Release -- <game/sqpack>");
    return 2;
}

var current = "game sheets";
try
{
    using var data = new GameData(args[0], new LuminaOptions
    {
        DefaultExcelLanguage = Language.Japanese,
        LoadMultithreaded = false,
    });
    var maps = data.GetExcelSheet<Map>() ?? throw new InvalidDataException();
    var territories = data.GetExcelSheet<TerritoryType>() ?? throw new InvalidDataException();
    var mapped = maps.Where(m => m.SizeFactor > 0)
        .Select(m => m.TerritoryType.RowId).ToHashSet();
    var paths = new HashSet<string>(StringComparer.Ordinal);
    foreach (var territory in territories)
    {
        if (territory.RowId == 0 || (!mapped.Contains(territory.RowId)
            && territory.Map.ValueNullable is not { SizeFactor: > 0 }))
            continue;

        var bg = territory.Bg.ToString();
        const string level = "/level/";
        var index = bg.IndexOf(level, StringComparison.Ordinal);
        if (index >= 0)
            paths.Add($"bg/{bg[..(index + level.Length)]}bg.lgb");
    }

    long objects = 0;
    var hits = 0;
    foreach (var path in paths)
    {
        current = path;
        var file = data.GetFile<LgbFile>(path) ?? throw new FileNotFoundException();
        var npcs = 0;
        var ranges = 0;
        foreach (var layer in file.Layers)
        {
            foreach (var instance in layer.InstanceObjects)
            {
                objects++;
                if (instance.Object is LayerCommon.ENPCInstanceObject npc && npc.ParentData.ParentData.BaseId != 0)
                    npcs++;
                else if (instance.Object is LayerCommon.MapRangeInstanceObject range
                    && range.MapEnabled != 0 && range.ParentData.Enabled != 0 && range.Map != 0)
                    ranges++;
            }
        }

        if (npcs + ranges > 0)
        {
            Console.Error.WriteLine($"{path}: ENPC={npcs}, MapRange={ranges}");
            hits++;
        }
    }

    Console.WriteLine($"bg.lgb: files={paths.Count}, objects={objects}, files with placements={hits}");
    if (objects == 0)
    {
        Console.Error.WriteLine("No objects scanned. Check the game sheets and paths.");
        return 2;
    }
    return hits == 0 ? 0 : 1;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Incomplete check at {current} ({ex.GetType().Name}).");
    return 2;
}
