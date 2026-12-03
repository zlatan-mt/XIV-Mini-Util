using Dalamud.Game;
using Dalamud.Plugin.Services;
using Lumina;
using Lumina.Data;
using Lumina.Data.Files;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System.Buffers.Binary;
using System.Reflection;
using XivMiniUtil;
using XivMiniUtil.Services.Common;
using XivMiniUtil.Services.Shop;

internal static partial class TestRunner
{
    private static void AddBatchCExcelTests(List<LogicTestCase> tests)
    {
        // Set XMU_TEST_SQPACK to a local FFXIV game/sqpack directory to include the API 15 data regressions.
        var sqpack = Environment.GetEnvironmentVariable("XMU_TEST_SQPACK");
        if (string.IsNullOrWhiteSpace(sqpack))
            return;

        void Test(int order, string name, Func<GameData, bool> assertion)
        {
            tests.Add(new(order, name, () =>
            {
                using var game = new GameData(sqpack, new LuminaOptions
                {
                    DefaultExcelLanguage = Language.English,
                    PanicOnSheetChecksumMismatch = false,
                });
                return assertion(game);
            }));
        }

        Test(617, "API 15 TopicSelect resolves NPC 1012227 and the item 11448 exchange", BatchCTopicSelect);
        Test(618, "API 15 SpecialShop reads item costs, currency, collectability, unlocks and NQ/HQ receive counts", BatchCSpecialShop);
        Test(619, "API 15 GilShop notes include Mega-Potion quests, achievement and a no-condition row", BatchCGilShop);
        Test(620, "API 15 background Stain index maps both single and multiple item references", BatchCStain);
        Test(621, "API 15 NPC resolver handles Level offsets, Limsa floors, missing manual territory and cancellation between LGB files", BatchCNpcMap);
        Test(622, "API 15 initial cache cancel, retry and search isolate UI, map, teleport and chat failures", BatchCSearch);
    }

    private static bool BatchCTopicSelect(GameData game)
    {
        var npc = game.Excel.GetSheet<ENpcBase>().GetRow(1012227);
        var topics = game.Excel.GetSheet<TopicSelect>();
        var shop = game.Excel.GetSheet<SpecialShop>().GetRow(1769579);
        var references = new EnpcDataShopResolver().ResolveShopReferences(npc, topics, [], [1769579], new Dictionary<uint, string>());
        return npc.ENpcData.Any(entry => entry.RowId == 3276802)
            && topics.GetRow(3276802).Shop.Any(entry => entry.RowId == 1769579)
            && references.Count(refEntry => refEntry is { ShopId: 1769579, IsGilShop: false }) == 1
            && shop.Item.Any(entry => entry.ReceiveItems.Any(receive => receive.Item.RowId == 11448));
    }

    private static bool BatchCSpecialShop(GameData game)
    {
        var items = game.Excel.GetSheet<Item>();
        var shops = game.Excel.GetSheet<SpecialShop>();
        var costs = new SpecialShopCostNoteBuilder(items, game.Excel.GetSheet<TomestonesItem>());
        var extractor = new SpecialShopEntryExtractor(costs);
        var barter = shops.GetRow(1769579);
        var itemName = items.GetRow(12674).Name.ToString();
        if (!barter.Item.SelectMany(entry => extractor.Extract(barter, entry)).Any(entry =>
                entry.ItemId == 11448 && entry.CostNote.Contains($"{itemName} x2")))
            return false;

        bool HasCurrency(uint shopId, byte costType, uint currencyId, uint itemId)
        {
            var shop = shops.GetRow(shopId);
            var name = items.GetRow(itemId).Name.ToString();
            return shop.Item.Any(entry => entry.ItemCosts.Any(cost =>
                cost.CostType == costType && cost.CurrencyCost > 0 && cost.ItemCost.RowId == currencyId)
                && costs.BuildCostNote(shop, entry).Contains(name));
        }

        if (!HasCurrency(1769533, 2, 1, 28) || !HasCurrency(1770982, 2, 3, 49)
            || !HasCurrency(1770507, 3, 6, 41784) || !HasCurrency(1770310, 3, 2, 33913))
            return false;

        // Two alternatives for the same item in a synthetic API 15 row. The installed rows need not contain this combination.
        var row = new byte[5800];
        BatchCWriteUInt(row, 4, 1);
        BatchCWriteUInt(row, 4 + 4, 3);
        BatchCWriteUInt(row, 4 + 20, 11448);
        BatchCWriteUInt(row, 4 + 24, 11448);
        BatchCWriteUInt(row, 4 + 8, 2);
        BatchCWriteUInt(row, 4 + 36, 12674);
        BatchCWriteUInt(row, 4 + 48, 67634);
        BatchCWriteUInt(row, 4 + 68, 1657);
        BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(4 + 76), 350);
        row[4 + 94] = 1;
        var page = (ExcelPage)Activator.CreateInstance(typeof(ExcelPage), BindingFlags.Instance | BindingFlags.NonPublic,
            null, [barter.ExcelPage.Sheet, row, (ushort)0], null)!;
        var shopRow = new SpecialShop(page, 0, 1769579);
        var offers = extractor.Extract(shopRow, shopRow.Item[0]).ToArray();
        return offers.Length == 2 && offers[0] is { ItemId: 11448, ReceiveCount: 1, ReceiveHq: false }
            && offers[1] is { ItemId: 11448, ReceiveCount: 3, ReceiveHq: true }
            && offers[1].CostNote.Contains($"{itemName} x2（収集価値 350）")
            && offers[1].CostNote.Contains("クエスト") && offers[1].CostNote.Contains("アチーブメント");
    }

    private static void BatchCWriteUInt(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);

    private static bool BatchCGilShop(GameData game)
    {
        var sheet = game.Excel.GetSubrowSheet<GilShopItem>();
        var notes = new GilShopItemNotes();
        var megaPotion = sheet.GetRow(262145).First(item => item.Item.RowId == 4553);
        var quests = megaPotion.QuestRequired.Where(quest => quest.RowId != 0).ToArray();
        var condition = notes.GetCondition(megaPotion);
        var achievementRow = sheet.SelectMany(row => row).First(item => item.AchievementRequired.RowId == 1558 && item.Item.RowId != 0);
        var unconditional = sheet.SelectMany(row => row).First(item => item.Item.RowId != 0
            && item.QuestRequired.All(quest => quest.RowId == 0) && item.AchievementRequired.RowId == 0
            && item.StateRequired == 0 && item.Patch == 0);
        return quests.Select(quest => quest.RowId).SequenceEqual(new uint[] { 66646, 66647 })
            && quests.All(quest => condition.Contains(quest.Value.Name.ToString()))
            && notes.GetCondition(achievementRow).Contains(achievementRow.AchievementRequired.Value.Name.ToString())
            && notes.GetCondition(unconditional) == "条件なし";
    }

    private static bool BatchCStain(GameData game)
    {
        var stains = game.Excel.GetSheet<Stain>();
        var names = new ShopNameIndex(game.Excel.GetSheet<Item>(), stains, default);
        return ShopDataExtractors.GetStainItemIds(stains.GetRow(10)).SequenceEqual(new uint[] { 52254 })
            && names.GetStainItemCandidates(101).SequenceEqual(new uint[] { 13114, 8732 })
            && names.IsColorant(52254) && names.IsColorant(8732) && names.IsColorant(5728)
            && names.GetItemIdFromName("Terebinth") == 5728;
    }

    private static bool BatchCNpcMap(GameData game)
    {
        var levels = game.Excel.GetSheet<Level>();
        var territory = game.Excel.GetSheet<TerritoryType>();
        var maps = game.Excel.GetSheet<Map>();
        var files = 0;
        using var stop = new CancellationTokenSource();
        var stopped = new NpcLocationResolver(new BatchCDataManager(game, _ =>
        {
            files++;
            stop.Cancel();
            return null;
        }), BatchService<IPluginLog>());
        var canceled = BatchCThrows<OperationCanceledException>(
            Task.Run(() => stopped.BuildNpcLocationMapping(levels, territory, maps, stop.Token)));
        if (!canceled || files != 1)
            return false;

        var resolver = new NpcLocationResolver(new BatchCDataManager(game, path =>
            path.StartsWith("bg/ffxiv/sea_s1/twn/s1t1/level/", StringComparison.Ordinal)
                ? game.GetFile<LgbFile>(path) : null), BatchService<IPluginLog>());
        var locations = resolver.BuildNpcLocationMapping(levels, territory, maps, default);
        var zeroOffset = levels.GetRow(3636824);
        return NpcLocationResolver.ResolveManualLocation(territory, uint.MaxValue, "", 10, 10) == null
            && locations[1005422].Any(location => location.IsManuallyAdded && location.TerritoryTypeId == 129)
            && locations[1009236].Any(location => location.TerritoryTypeId == 128 && location.MapId == 74)
            && !locations[1009236].Any(location => location.TerritoryTypeId == 128 && location.MapId == 11)
            && locations[1005184].Any(location => location.MapId == 51 && FormatBatchCPoint(location) == "4.6,5.5")
            && locations[zeroOffset.Object.RowId].Any(location => location.MapId == 16 && FormatBatchCPoint(location) == "32.7,19.8");
    }

    private static string FormatBatchCPoint(NpcLocationInfo location) =>
        FormattableString.Invariant($"{location.MapX:0.0},{location.MapY:0.0}");

    private static bool BatchCSearch(GameData game)
    {
        var buildReachedLgb = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseInitialBuild = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var initialThread = 0;
        var initialFileReads = 0;
        var reads = 0;
        var data = new BatchCDataManager(game, path =>
        {
            var thread = Environment.CurrentManagedThreadId;
            if (Interlocked.Increment(ref reads) == 1)
            {
                initialThread = thread;
                buildReachedLgb.SetResult();
                releaseInitialBuild.Task.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
            }
            if (thread == initialThread)
            {
                Interlocked.Increment(ref initialFileReads);
                return null;
            }
            return path.StartsWith("bg/ex1/02_dra_d2/twn/d2t1/level/", StringComparison.Ordinal)
                ? game.GetFile<LgbFile>(path) : null;
        });
        var markerAttempts = 0;
        var teleportAttempts = 0;
        var echoes = 0;
        var subscribers = 0;
        var errors = 0;
        var warnings = 0;
        var verboseMessages = 0;
        var log = BatchService<IPluginLog>((method, args) =>
        {
            if (method.Name == "Warning")
                warnings++;
            if (method.Name == "Error")
                errors++;
            if (method.Name == "Information" && args[0] is string message
                && (message.Contains("SubrowCollection") || message.Contains("ENpcData") || message.Contains("GilShopNPC発見")))
                verboseMessages++;
            return null;
        });
        var configuration = new Configuration
        {
            ShopSearchAutoTeleportEnabled = true, ShopDataVerboseLogging = true, ShopSearchAreaPriority = [],
        };
        using var cache = new ShopDataCache(data, log, configuration);
        var initial = cache.InitializeAsync();
        try
        {
            var first = Task.WhenAny(initial, buildReachedLgb.Task).WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
            if (first == initial)
            {
                initial.GetAwaiter().GetResult();
                throw new InvalidOperationException("Initial build skipped the LGB scan.");
            }
            if (cache.BuildStatus.State != ShopCacheBuildState.Running || cache.GetItemIdFromStain(10) != 52254)
                return false;

            cache.CancelBuild();
            if (cache.BuildStatus.State != ShopCacheBuildState.Canceled || cache.IsInitialized)
                return false;

            cache.RebuildAsync("検索画面から再試行").WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        }
        finally
        {
            releaseInitialBuild.TrySetResult();
        }

        if (!BatchCThrows<OperationCanceledException>(initial) || initialFileReads != 1 || warnings != 0 || verboseMessages != 0
            || cache.BuildStatus.State != ShopCacheBuildState.Completed)
            return false;

        var service = new ShopSearchService(cache,
            _ =>
            {
                markerAttempts++;
                throw new InvalidOperationException("marker test");
            },
            _ =>
            {
                teleportAttempts++;
                throw new InvalidOperationException("teleport test");
            },
            (_, _) =>
            {
                echoes++;
                throw new InvalidOperationException("chat test");
            },
            _ => { }, configuration, log);
        service.OnSearchCompleted += _ => throw new InvalidOperationException("subscriber test");
        service.OnSearchCompleted += _ => subscribers++;
        var result = service.Search(11448);
        if (!result.Success || !result.Locations.Any(location => location.NpcId == 1012227 && location.ShopId == 1769579)
            || markerAttempts != 1 || teleportAttempts != 1 || echoes != 1 || subscribers != 1 || errors != 4)
            throw new InvalidOperationException($"Search={result.Success}, rows={result.Locations.Count}, marker/teleport/chat/subscribers/errors={markerAttempts}/{teleportAttempts}/{echoes}/{subscribers}/{errors}");

        using var stop = new CancellationTokenSource();
        using var hits = cache.SearchItemsByName(result.ItemName, 50, stop.Token).GetEnumerator();
        if (!hits.MoveNext())
            return false;
        stop.Cancel();
        var abortedScan = BatchCThrows<OperationCanceledException>(Task.Run(() => hits.MoveNext()));
        var unknownLocation = cache.SearchItemsByName("a", int.MaxValue).First(entry => !cache.HasShopData(entry.Id));
        return abortedScan
            && service.Search(unknownLocation.Id).ErrorMessage?.Contains("位置を特定できません") == true
            && service.Search(499999).ErrorMessage?.Contains("販売されていません") == true;
    }

    private sealed class BatchCDataManager(GameData game, Func<string, LgbFile?> getLgb) : IDataManager
    {
        public ClientLanguage Language => ClientLanguage.English;
        public GameData GameData => game;
        public ExcelModule Excel => game.Excel;
        public bool HasModifiedGameDataFiles => false;

        public ExcelSheet<T> GetExcelSheet<T>(ClientLanguage? language = null, string? name = null)
            where T : struct, IExcelRow<T> => Excel.GetSheet<T>(name: name);

        public SubrowExcelSheet<T> GetSubrowExcelSheet<T>(ClientLanguage? language = null, string? name = null)
            where T : struct, IExcelSubrow<T> => Excel.GetSubrowSheet<T>(name: name);

        public FileResource? GetFile(string path) => game.GetFile(path);

        public T? GetFile<T>(string path) where T : FileResource => typeof(T) == typeof(LgbFile)
            ? getLgb(path) as T : game.GetFile<T>(path);

        public Task<T> GetFileAsync<T>(string path, CancellationToken cancellationToken = default) where T : FileResource =>
            throw new NotSupportedException();

        public bool FileExists(string path) => game.FileExists(path);
    }
}
