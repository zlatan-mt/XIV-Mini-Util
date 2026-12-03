using Dalamud.Plugin.Services;
using Lumina.Data.Parsing.Layer;
using System.Net;
using System.Net.Http.Headers;
using System.Numerics;
using System.Text;
using XivMiniUtil;
using XivMiniUtil.Services.Market;
using XivMiniUtil.Services.Shop;
using XivMiniUtil.Windows.Components;

internal static partial class TestRunner
{
    private static void AddBatchCTests(List<LogicTestCase> tests)
    {
        void Test(int order, string name, Func<bool> assertion) => tests.Add(new(order, name, assertion));

        Test(600, "shop cancel invalidates the generation before allowing a rebuild", BatchCCancelAndRebuild);
        Test(601, "shop placements keep different floors and manual and game coordinates", BatchCPlacements);
        Test(602, "LGB floor selection uses containment and priority and rejects ambiguous floors", BatchCLgbFloors);
        Test(603, "shop dedup preserves different NPC IDs, coordinates, costs, receive counts and HQ", BatchCShopDedup);
        Test(604, "shop progress handles crossed milestones without duplicate reports", () =>
        {
            var bucket = 0;
            return !ShopDataCache.TryAdvanceProgress(499, ref bucket)
                && ShopDataCache.TryAdvanceProgress(501, ref bucket) && bucket == 1
                && !ShopDataCache.TryAdvanceProgress(501, ref bucket)
                && ShopDataCache.TryAdvanceProgress(1000, ref bucket) && bucket == 2
                && !ShopDataCache.TryAdvanceProgress(1000, ref bucket);
        });
        Test(605, "colorant selection handles real Stain candidates and Japanese and English dye remover", () =>
        {
            uint[] single = [52254];
            uint[] multiple = [13114, 8732];
            return ColorantItemResolver.ResolveSelection(single, "", 0) == 52254
                && ColorantItemResolver.ResolveSelection(multiple, "Dye", 0) == 0
                && ColorantItemResolver.ResolveSelection(multiple, "Dye", 8732) == 8732
                && ColorantItemResolver.ResolveSelection(single, "Dye", 8732) == 0
                && ColorantItemResolver.ResolveSelection(single, "テレビン油", 0) == 5728
                && ColorantItemResolver.ResolveSelection(single, "Terebinth", 0) == 5728;
        });
        Test(606, "event-item and invalid item variants don't become shop or HQ IDs", () =>
        {
            ulong[] invalid = [0, 500000, 1000000, 1500001, 2000000, 2000042, uint.MaxValue, ulong.MaxValue];
            return invalid.All(id => ShopItemIdentity.Normalize(id) == 0
                    && ShopItemIdentity.GetQuality(id) == UniversalisItemQuality.Normal)
                && ShopItemIdentity.Normalize(499999) == 499999
                && ShopItemIdentity.Normalize(999999) == 499999
                && ShopItemIdentity.Normalize(1499999) == 499999
                && ShopItemIdentity.GetQuality(1499999) == UniversalisItemQuality.HighQuality;
        });
        Test(607, "settings can paste large backups and preserve disabled features and empty priority", BatchCBackup);
        Test(608, "desynth IL edit uses the same clamping and sorting as load", () =>
        {
            var live = new Configuration { DesynthMinLevel = 1450, DesynthMaxLevel = -20 };
            var loaded = new Configuration { DesynthMinLevel = live.DesynthMinLevel, DesynthMaxLevel = live.DesynthMaxLevel };
            return live.NormalizeDesynthLevelRange() && loaded.NormalizeAndMigrate()
                && live.DesynthMinLevel == 1 && live.DesynthMaxLevel == 999
                && live.DesynthMinLevel == loaded.DesynthMinLevel && live.DesynthMaxLevel == loaded.DesynthMaxLevel;
        });
        Test(609, "Universalis coalesces DC fetches and retries an empty response", () => BatchCDataCentersAsync().GetAwaiter().GetResult());
        Test(610, "Universalis applies the request timeout to a stalled response body", () => BatchCBodyTimeoutAsync().GetAwaiter().GetResult());
        Test(611, "Universalis shares Retry-After across endpoints and bounds concurrent requests", () => BatchCRequestGuardAsync().GetAwaiter().GetResult());
        Test(612, "Universalis caps its price cache and evicts expired results", BatchCMarketCache);
        Test(613, "Shop UI clears stale results, reloads teleports only when shown, and keeps version paths in logs", BatchCShopUi);
        Test(614, "Home and Submarine reuse idle snapshots, provide re-enable controls and show first desynth error", BatchCCoreUi);
        Test(615, "Debug manifest copies after packaging and release scripts stage fresh artifacts", BatchCBuildWiring);
        Test(616, "Dev diagnostic backup captures and copies UI state before writing in the background", BatchCDiagnosticsUi);

        AddBatchCExcelTests(tests);
    }

    private static bool BatchCCancelAndRebuild()
    {
        using var coordinator = new ShopCacheBuildCoordinator();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = ShopCacheBuildState.Idle;
        var stalePublished = false;
        var initial = coordinator.Start(false, async (generation, token) =>
        {
            started.SetResult();
            await released.Task.WaitAsync(TimeSpan.FromSeconds(5));
            coordinator.IfCurrent(generation, () => stalePublished = true);
            token.ThrowIfCancellationRequested();
        }, () => state = ShopCacheBuildState.Running);
        started.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        coordinator.Cancel(() => state = ShopCacheBuildState.Canceled);
        var canceledImmediately = state == ShopCacheBuildState.Canceled;
        var rebuild = coordinator.Start(true, (generation, _) =>
        {
            coordinator.IfCurrent(generation, () => state = ShopCacheBuildState.Completed);
            return Task.CompletedTask;
        }, () => state = ShopCacheBuildState.Running);
        rebuild.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        released.TrySetResult();
        return canceledImmediately && state == ShopCacheBuildState.Completed
            && BatchCThrows<OperationCanceledException>(initial) && !stalePublished;
    }

    private static bool BatchCPlacements()
    {
        var locations = new Dictionary<uint, List<NpcLocationInfo>>();
        var game = new NpcLocationInfo(128, "Area", "", 11, 12.1f, 15.2f);
        NpcLocationResolver.AddLocation(locations, 1012227, game);
        NpcLocationResolver.AddLocation(locations, 1012227, game);
        NpcLocationResolver.AddLocation(locations, 1012227, game with { MapId = 74 });
        NpcLocationResolver.AddLocation(locations, 1012227, game with
        {
            TerritoryTypeId = 129, MapId = 12, MapX = 3.3f, IsManuallyAdded = true,
        });
        return locations[1012227].Count == 3 && locations[1012227][2].IsManuallyAdded;
    }

    private static bool BatchCLgbFloors()
    {
        var lower = new NpcLocationResolver.MapRange(11, 2, TriggerBoxShape.TriggerBoxShapeBox,
            Vector3.Zero, Quaternion.Identity, new Vector3(10, 2, 10));
        var upper = lower with { MapId = 74, Center = new Vector3(0, 5, 0) };
        var overlap = upper with { Center = Vector3.Zero };
        return NpcLocationResolver.ResolvePlacementMap(new Vector3(0, 0, 0), [lower, upper]) == 11
            && NpcLocationResolver.ResolvePlacementMap(new Vector3(0, 4, 0), [lower, upper]) == 74
            && NpcLocationResolver.ResolvePlacementMap(new Vector3(0, 20, 0), [lower, upper]) == 0
            && NpcLocationResolver.ResolvePlacementMap(Vector3.Zero, [lower, overlap]) == 0
            && NpcLocationResolver.ResolvePlacementMap(Vector3.Zero, [lower, overlap with { Priority = 3 }]) == 74;
    }

    private static bool BatchCShopDedup()
    {
        var index = new ShopDataCache.ShopItemIndex();
        var npc = new NpcShopInfo(1, "NPC", 10, "Shop", 128, "Area", "", 11, 12.1f, 15.2f);
        var other = npc with { NpcId = 2 };
        var moved = npc with { MapX = 12.2f };
        var otherFloor = npc with { MapId = 74 };
        var missing = npc with { MapId = 0 };

        return ShopDataCache.AddItemLocations(index, 11448, [npc, npc, other, moved, otherFloor, missing],
                10, "Shop", 0, "Cost", 1, false, "12674:2") == 4
            && ShopDataCache.AddItemLocations(index, 11448, [npc], 10, "Shop", 0, "Cost", 1, false, "12674:3") == 1
            && ShopDataCache.AddItemLocations(index, 11448, [npc], 10, "Shop", 0, "Cost", 3, true, "12674:2") == 1
            && index.Locations[11448].Last().ReceiveLabel == "受取 3個（HQ）";
    }

    private static bool BatchCBackup()
    {
        var source = new Configuration
        {
            MateriaFeatureEnabled = false, DesynthFeatureEnabled = false,
            ShopSearchAreaPriority = Enumerable.Range(2000, 18000).Select(id => (uint)id).ToList(),
        };
        var backup = source.ExportToBase64();
        var capacity = SettingsTab.GetBackupInputCapacity(string.Empty, backup);
        if (backup.Length <= 65_536 || Encoding.UTF8.GetByteCount(backup) >= capacity
            || !source.TryParseImport(backup, out var imported, out _))
            return false;

        var target = new Configuration();
        target.ApplyFrom(imported);
        return !target.MateriaFeatureEnabled && !target.DesynthFeatureEnabled
            && target.ShopSearchAreaPriority.SequenceEqual(source.ShopSearchAreaPriority)
            && source.TryParseImport(new Configuration { ShopSearchAreaPriority = [] }.ExportToBase64(), out var empty, out _)
            && empty.ShopSearchAreaPriority.Count == 0
            && SettingsTab.GetBackupInputCapacity(new string('A', 70_000)) > 70_000;
    }

    private static async Task<bool> BatchCDataCentersAsync()
    {
        var requests = 0;
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var market = NewBatchCMarket((_, _) => ++requests == 1
            ? pending.Task : Task.FromResult(BatchCJson("""[{"name":"Mana","region":"Japan","worlds":[23]}]""")));

        var first = market.GetDataCentersAsync(default);
        var parallel = market.GetDataCentersAsync(default);
        using var canceled = new CancellationTokenSource();
        var canceledWaiter = market.GetDataCentersAsync(canceled.Token);
        canceled.Cancel();
        var shared = requests == 1 && ReferenceEquals(first, parallel);
        pending.SetResult(BatchCJson("[]"));
        return shared && BatchCThrows<OperationCanceledException>(canceledWaiter)
            && (await first).Count == 0 && (await parallel).Count == 0
            && (await market.GetDataCentersAsync(default)).Single().Worlds.Single() == 23
            && (await market.GetDataCentersAsync(default)).Count == 1 && requests == 2;
    }

    private static async Task<bool> BatchCBodyTimeoutAsync()
    {
        var stream = new BatchCStalledStream();
        using var market = NewBatchCMarket((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream),
        }), timeout: TimeSpan.FromMilliseconds(300));
        var fetch = market.GetDataCentersAsync(default);
        await stream.Reading.Task.WaitAsync(TimeSpan.FromSeconds(3));
        return BatchCThrows<OperationCanceledException>(fetch) && stream.Canceled;
    }

    private static async Task<bool> BatchCRequestGuardAsync()
    {
        var clock = new BatchCClock();
        var requests = 0;
        var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var market = NewBatchCMarket(async (_, token) =>
        {
            if (Interlocked.Increment(ref requests) == 1)
            {
                var throttled = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                throttled.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(20));
                return throttled;
            }

            await wait.Task.WaitAsync(token);
            return BatchCJson("[]");
        }, clock);

        if (!await BatchCHasStatus(market.GetDataCentersAsync(default), HttpStatusCode.TooManyRequests)
            || !await BatchCHasStatus(market.GetJsonAsync<int[]>("Mana/42", default), HttpStatusCode.TooManyRequests)
            || requests != 1)
            return false;

        clock.Now += TimeSpan.FromSeconds(20);
        var running = Enumerable.Range(1, 3).Select(id => market.GetJsonAsync<int[]>($"Mana/{id}", default)).ToArray();
        var limited = await BatchCHasStatus(market.GetDataCentersAsync(default), HttpStatusCode.ServiceUnavailable);
        wait.TrySetResult();
        await Task.WhenAll(running);
        return limited && requests == 4;
    }

    private static bool BatchCMarketCache()
    {
        var clock = new BatchCClock();
        using var market = NewBatchCMarket((_, _) => throw new InvalidOperationException(), clock);
        var result = new UniversalisMarketService.LowestPriceResult([], false, "Mana", null);
        for (var i = 0; i <= UniversalisMarketService.MaxCachedResults; i++)
        {
            market.SetCachedResult(i.ToString(), result);
            clock.Now += TimeSpan.FromMilliseconds(1);
        }

        if (market.TryGetCachedResult("0", out _) || !market.TryGetCachedResult("1", out var hit) || hit != result)
            return false;

        clock.Now += TimeSpan.FromSeconds(30);
        market.SetCachedResult("fresh", result);
        clock.Now -= TimeSpan.FromSeconds(30);
        return !market.TryGetCachedResult("1", out _) && market.TryGetCachedResult("fresh", out _);
    }

    private static async Task<bool> BatchCHasStatus(Task task, HttpStatusCode status)
    {
        try { await task.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (HttpRequestException ex) { return ex.StatusCode == status; }
        return false;
    }

    private static bool BatchCThrows<T>(Task task) where T : Exception
    {
        try { task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }
        catch (T) { return true; }
        return false;
    }

    private static UniversalisMarketService NewBatchCMarket(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        TimeProvider? clock = null, TimeSpan? timeout = null) =>
        new(BatchService<IDataManager>(), BatchService<IObjectTable>(), BatchService<IClientState>(),
            BatchService<IFramework>(), BatchService<IChatGui>(), BatchService<IPluginLog>(), new Configuration(),
            new HttpClient(new BatchCHttpHandler(send)), clock ?? TimeProvider.System, timeout ?? TimeSpan.FromSeconds(6));

    private static HttpResponseMessage BatchCJson(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class BatchCHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private sealed class BatchCClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class BatchCStalledStream : MemoryStream
    {
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Canceled { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Reading.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            finally { Canceled = cancellationToken.IsCancellationRequested; }
            return 0;
        }
    }

    private static string BatchCSource(string path) =>
        File.ReadAllText(Path.Combine(FindRepositoryRoot(), "projects", "XIV-Mini-Util", path));

    private static bool BatchCShopUi()
    {
        var search = BatchCSource("Windows/Components/SearchTab.cs");
        var run = ExtractMethodBody(search, "private async Task ExecuteSearchAsync");
        var settings = BatchCSource("Windows/Components/SettingsTab.Shop.cs");
        var events = BatchCSource("Plugin.UiEvents.cs");
        var version = ExtractMethodBody(BatchCSource("Plugin.CommandHandlers.cs"), "private void PrintVersionInfo");
        var results = BatchCSource("Windows/ShopSearchResultWindow.cs");
        return run.Contains("_searchResults = Array.Empty") && run.Contains("SearchItemsByName(query, 50, token)")
            && search.Contains("!isSearching && results.Count > 0")
            && search.Contains("ShopCacheBuildState.Failed or ShopCacheBuildState.Canceled") && search.Contains("_shopDataCache.RebuildAsync(")
            && settings.Contains("_shopDataCache.CancelBuild()") && settings.Contains("_shopDataCache.RebuildAsync(")
            && events.Contains("IsOpen = false;") && events.IndexOf("if (show)", StringComparison.Ordinal)
                < events.IndexOf("SetResult(result)", StringComparison.Ordinal)
            && results.Contains("_currentUnlocks.SetEquals(_unlockedAetherytes)") && results.Contains("MaxTeleportButtons = 10")
            && version.Contains("_pluginLog.Information(\"XIV Mini Util DLL:")
            && version.Split('\n').Where(line => line.Contains("_chatGui")).All(line => !line.Contains("location") && !line.Contains("FullName"));
    }

    private static bool BatchCCoreUi()
    {
        var settings = BatchCSource("Windows/Components/SettingsTab.CoreFeatures.cs");
        var home = BatchCSource("Windows/Components/HomeTab.cs");
        var refresh = ExtractMethodBody(home, "private void RefreshSnapshotIfNeeded");
        var submarine = BatchCSource("Windows/Components/SubmarineTab.cs");
        return settings.IndexOf("分解機能を有効化", StringComparison.Ordinal) < settings.IndexOf("BeginDisabled", StringComparison.Ordinal)
            && settings.IndexOf("マテリア機能を有効化", StringComparison.Ordinal) < settings.IndexOf("BeginDisabled", StringComparison.Ordinal)
            && refresh.Contains("!_configuration.MateriaFeatureEnabled && !_configuration.DesynthFeatureEnabled")
            && refresh.IndexOf("return;", StringComparison.Ordinal) < refresh.IndexOf("GetSnapshot", StringComparison.Ordinal)
            && home.Contains("ReferenceEquals(snapshot, _renderedQueueSnapshot)") && home.Contains("result.Errors[0]")
            && submarine.Contains("_submarineDataStorage.GetAll()") && !submarine.Contains("GetAll().ToList(");
    }

    private static bool BatchCBuildWiring()
    {
        var project = BatchCSource("XivMiniUtil.csproj");
        var root = FindRepositoryRoot();
        var powershell = File.ReadAllText(Path.Combine(root, "scripts", "release-build.ps1"));
        var bash = File.ReadAllText(Path.Combine(root, "scripts", "release-build.sh"));
        return project.Contains("AfterTargets=\"DefaultDalamudPackagerDebug\"") && project.Contains("<Name>XIV Mini Util (Dev)</Name>")
            && powershell.Contains("-c Release -o $stage") && bash.Contains("-c Release -o \"$stage\"")
            && bash.Contains("is_api15_hooks \"$DALAMUD_HOME\"") && bash.Contains("mktemp -d");
    }

    private static bool BatchCDiagnosticsUi()
    {
        var settings = BatchCSource("Windows/Components/SettingsTab.cs");
        var draw = ExtractMethodBody(settings, "private void DrawDevDiagnosticsSection");
        var capture = draw.IndexOf("BuildSnapshotText(", StringComparison.Ordinal);
        var clipboard = draw.IndexOf("SetClipboardText(", StringComparison.Ordinal);
        var worker = draw.IndexOf("Task.Run(", StringComparison.Ordinal);
        return capture >= 0 && capture < clipboard && clipboard < worker
            && worker < draw.IndexOf("SaveSnapshot(", StringComparison.Ordinal);
    }
}
