using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.NativeWrapper;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using XivMiniUtil;
using XivMiniUtil.Models.Desynth;
using XivMiniUtil.Models.Materia;
using XivMiniUtil.Models.Submarine;
using XivMiniUtil.Services.Common;
using XivMiniUtil.Services.Desynth;
using XivMiniUtil.Services.Materia;
using XivMiniUtil.Services.Notification;
using XivMiniUtil.Services.Submarine;

internal static partial class TestRunner
{
    private static void AddBatchBTests(List<LogicTestCase> tests)
    {
        void Test(int order, string name, Func<bool> check) => tests.Add(new(order, name, check));
        Test(850, "desynth rejects a same-slot swap distinguished by dye or materia", DesynthInstanceSwap);
        Test(851, "desynth requires a result event with decrement, empty slot, or reuse", DesynthConsumption);
        Test(852, "materia retrieval never confirms a delayed dialog from a canceled run", DelayedMateriaDialog);
        Test(853, "materia retrieval requires confirmation and one removal from the same item", StrictMateriaObservation);
        Test(854, "materia retrieval resets consecutive retries after each verified removal", MateriaAttemptsReset);
        Test(855, "occupied deadline uses elapsed ticks and cannot be pushed forward", MateriaOccupiedDeadline);
        Test(856, "territory changes cancel a delayed retrieval and release extraction", () => MateriaRunStops("zone"));
        Test(857, "between-areas interrupts the retrieve wait before its next tick", () => MateriaRunStops("between"));
        Test(858, "persistent occupied wait fails retrieval and releases extraction", () => MateriaRunStops("occupied"));
        Test(859, "unexpected dialog interrupts retrieval before the next request", () => MateriaRunStops("SelectYesno"));
        Test(860, "materia extraction waits on a nonmatching tab and halts on unchanged spiritbond", ExtractWaitAndHalt);
        Test(861, "button click selection skips unrelated event types, listeners, and targets", ButtonClickSelection);
        Test(862, "combat role excludes MIN, BTN and FSH with the game's role zero", () =>
            new byte[] { 1, 2, 3, 4 }.All(JobService.IsCombatRole) && !JobService.IsCombatRole(0) && !JobService.IsCombatRole(255));
        Test(863, "transient partial workshop roster preserves four submarines", SubmarinePartialRoster);
        Test(864, "genuine last submarine removal survives save and reload", SubmarineLastRemoval);
        Test(865, "storage waits for slow disk work and retries read and write failures", SubmarineFlushRetries);
        Test(866, "storage quarantines corrupt bytes and saves fresh data", SubmarineQuarantinesCorruption);
        Test(867, "storage merges concurrent clients without reverting a newer voyage", SubmarineConflictingClients);
        Test(868, "unchanged submarine snapshots are reused and read-only", SubmarineImmutableSnapshot);
        Test(869, "redeploying between polls produces one notice and pre-send failure stays pending", SubmarineVoyageDiff);
        Test(870, "Discord rejects HTTP and FTP for both normal and test sends", DiscordHttpsOnly);
        Test(871, "Discord does not retry a POST after timeout or lost response", DiscordAmbiguousDelivery);
        Test(872, "Discord stops its next 429 retry when submarine tracking is turned off", DiscordDisabled429);
        Test(873, "manual Discord test retries a 429 after the advertised cooldown", DiscordRetry429);
        Test(874, "duty-ready remains the same pop without draw events through minimize and restore", () => DutyReadyLifecycle());
        Test(875, "duty-ready falls back to beep and owned test playback stops on dispose", DutyReadyPlayback);
        Test(876, "addon lifecycle records a brief salvage result across framework polls", SalvageResultLifecycle);
        Test(877, "Dalamud map coordinates use zero and nonzero offsets", MapOffsets);
        Test(878, "Southern Thanalan MapMarkers resolve the correct unlocked aetheryte first", SouthernThanalanTeleport);
        Test(879, "config roundtrip preserves an empty area list and normalizes null and invalid fields", CoreSettingsRoundTrip);
        Test(880, "desynth refuses invalid mode and rechecks changed job settings during select and confirm", DesynthSettingsChange);
        Test(881, "inventory cache does not scan when both previews are off", InventoryCacheIdle);
        Test(882, "materia queue reuses its top-five presentation until queue state changes", MateriaQueueDisplayCache);
        Test(883, "storage recovers unsaved changes after a shutdown-time file lock", SubmarineRecoversPendingChanges);
        Test(884, "pending voyages survive a new login without duplicate observations", SubmarinePendingAfterLogin);
        Test(885, "workshop polling retries initial storage reads with the UI closed", SubmarineRetriesOutsideUi);
        Test(886, "materia retrieval refuses a different or unverifiable dialog target", MateriaDialogTargetMustMatch);
        Test(887, "Dalamud config loading replaces the shop area priority including an empty list", NewtonsoftShopAreaPriority);
        Test(888, "deletion during a submarine save survives the next flush", SubmarineRemovalDuringSave);
        Test(889, "Discord 404 is dropped and the next voyage notification is sent", DiscordDropsDeletedWebhook);
        Test(890, "submarine queue honors 429 cooldown and caps retries before sending the next voyage", DiscordQueueRetryLimit);
        Test(891, "duty-ready chimes once for a popup opened while sound was disabled", () => DutyReadyLifecycle(disableBetweenPopups: true));
    }

    private static unsafe bool DesynthInstanceSwap()
    {
        var native = new InventoryItem { ItemId = 55, Quantity = 2, SpiritbondOrCollectability = 10000 };
        native.Stains[0] = 2;
        native.Materia[0] = 100;
        native.MateriaGrades[0] = 1;
        var preview = BatchBItem() with { Identity = InventoryItemIdentity.Capture(&native) };
        native.Stains[0] = 3;
        var dyed = preview with { Identity = InventoryItemIdentity.Capture(&native) };
        native.Stains[0] = 2;
        native.MateriaGrades[0] = 2;
        var grade = preview with { Identity = InventoryItemIdentity.Capture(&native) };
        native.MateriaGrades[0] = 1;
        native.Materia[0] = 101;
        var materia = preview with { Identity = InventoryItemIdentity.Capture(&native) };
        return DesynthService.MatchesPreview(preview, preview)
            && !DesynthService.MatchesPreview(preview, dyed)
            && !DesynthService.MatchesPreview(preview, grade)
            && !DesynthService.MatchesPreview(preview, materia);
    }

    private static InventoryItemInfo BatchBItem() =>
        new(55, "Test gear", 30, 10000, 2, InventoryType.Inventory1, 0, true, true);

    private static bool DesynthConsumption()
    {
        var before = BatchBItem();
        var reused = before with { Identity = before.Identity with { Stain1 = 2 } };
        return !DesynthService.WasConsumed(before, reused, false, false)
            && !DesynthService.WasConsumed(before, before, false, true)
            && !DesynthService.WasConsumed(before, null, false, true)
            && DesynthService.WasConsumed(before, reused, false, true)
            && DesynthService.WasConsumed(before, null, true, true)
            && DesynthService.WasConsumed(before, before with { Quantity = 1 }, false, true);
    }

    private static bool DelayedMateriaDialog()
    {
        var guard = new MateriaRetrievalDialogGuard();
        if (!guard.TryIssue(InventoryType.Inventory1, 0, 55)) return false;
        guard.EndRun();
        if (!guard.HasAbandonedRequests || guard.TryIssue(InventoryType.Inventory1, 0, 55)) return false;
        guard.Observe(10, requestWaiting: false);
        if (guard.Owns(10) || guard.TryIssue(InventoryType.Inventory1, 1, 55)) return false;
        guard.Close(10);
        if (!guard.TryIssue(InventoryType.Inventory1, 1, 55) || guard.Owns(10)) return false;
        guard.Observe(20, requestWaiting: true);
        return guard.Owns(20) && !guard.Owns(10);
    }

    private static unsafe bool MateriaDialogTargetMustMatch()
    {
        var addon = new AddonMateriaRetrieveDialog();
        addon.IsVisible = true;
        var address = (nint)(&addon);
        var guard = new MateriaRetrievalDialogGuard();
        if (!guard.TryIssue(InventoryType.Inventory1, 0, 55)) return false;
        guard.Observe(address, requestWaiting: true);

        var itemA = System.Text.Encoding.UTF8.GetBytes("ItemA\0");
        var itemB = System.Text.Encoding.UTF8.GetBytes("ItemB\0");
        fixed (byte* ptrA = itemA)
        fixed (byte* ptrB = itemB)
        {
            var values = stackalloc FFXIVClientStructs.FFXIV.Component.GUI.AtkValue[1];
            values[0].Type = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.String;
            values[0].String = ptrB;
            addon.AtkUnitBase.AtkValues = values;
            addon.AtkUnitBase.AtkValuesCount = 1;

            var gameUi = new GameUiService(BatchBGameGui(address), BatchService<IPluginLog>());
            if (gameUi.TryConfirmMateriaRetrieveDialog(address, guard, "ItemA"))
                return false;

            if (GameUiService.MatchesMateriaRetrieveDialogText(&addon.AtkUnitBase, "ItemA"))
                return false;

            values[0].String = ptrA;
            if (!GameUiService.MatchesMateriaRetrieveDialogText(&addon.AtkUnitBase, "ItemA"))
                return false;
        }

        return guard.OwnsTarget(address, (InventoryType.Inventory1, 0, 55))
            && !guard.OwnsTarget(address, (InventoryType.Inventory1, 0, 56))
            && !guard.OwnsTarget(address, (InventoryType.Inventory1, 1, 55))
            && !guard.OwnsTarget(address, null);
    }

    private static bool StrictMateriaObservation()
    {
        var start = RetrievalIdentity(1, 101, 102, 103);
        var oneLess = RetrievalIdentity(1, 101, 103);
        var item = RetrievalItem(0, 3, 55, itemIdentity: start);
        var queue = new MateriaRetrievalQueue();
        queue.TryEnqueue(item);
        queue.TryBeginNext();
        item.RecordAttempt(DateTimeOffset.UnixEpoch, 3, start);
        return queue.ObserveCurrentState(oneLess, 2, false) == MateriaRetrievalObservation.Invalid
            && queue.ObserveCurrentState(RetrievalIdentity(1, 101), 1, true) == MateriaRetrievalObservation.Invalid
            && queue.ObserveCurrentState(RetrievalIdentity(2, 101, 103), 2, true) == MateriaRetrievalObservation.Invalid
            && queue.ObserveCurrentState(RetrievalIdentity(1, 103, 101), 2, true) == MateriaRetrievalObservation.Invalid
            && queue.ObserveCurrentState(oneLess, 2, true) == MateriaRetrievalObservation.Progressed;
    }

    private static bool MateriaAttemptsReset()
    {
        ushort[] ids = [101, 102, 103, 104, 105];
        var item = RetrievalItem(0, 5, 55, itemIdentity: RetrievalIdentity(1, ids));
        var queue = new MateriaRetrievalQueue();
        queue.TryEnqueue(item);
        queue.TryBeginNext();
        for (var before = ids.Length; before > 0; before--)
        {
            var identity = RetrievalIdentity(1, ids[..before]);
            item.RecordAttempt(DateTimeOffset.UnixEpoch, before, identity);
            if (before == 2)
            {
                if (!MateriaRetrievalSafety.CanRetry(item.Attempts, 3)) return false;
                item.RecordAttempt(DateTimeOffset.UnixEpoch, before, identity);
            }
            var result = queue.ObserveCurrentState(RetrievalIdentity(1, ids[..(before - 1)]), before - 1, true);
            if (item.Attempts != 0 || result != (before == 1 ? MateriaRetrievalObservation.Completed : MateriaRetrievalObservation.Progressed))
                return false;
        }
        return queue.SuccessCount == 1;
    }

    private static bool MateriaOccupiedDeadline()
    {
        long? deadline = null;
        return !MateriaRetrievalService.OccupiedWaitExpired(ref deadline, 100) && deadline == 5100
            && !MateriaRetrievalService.OccupiedWaitExpired(ref deadline, 5099)
            && MateriaRetrievalService.OccupiedWaitExpired(ref deadline, 5100) && deadline == 5100;
    }

    private static bool MateriaRunStops(string trigger)
    {
        Delegate? territoryChanged = null;
        var client = BatchService<IClientState>((method, args) =>
        {
            if (method.Name == "add_TerritoryChanged") territoryChanged = Delegate.Combine(territoryChanged, (Delegate)args[0]!);
            if (method.Name == "remove_TerritoryChanged") territoryChanged = Delegate.Remove(territoryChanged, (Delegate)args[0]!);
            return method.Name == "get_IsLoggedIn" ? true : null;
        });
        var framework = BatchService<IFramework>();
        var condition = BatchService<ICondition>((method, args) => method.Name == "get_Item"
            ? trigger == "between" && Equals(args[0], ConditionFlag.BetweenAreas)
                || trigger == "occupied" && Equals(args[0], ConditionFlag.Occupied) : null);
        IAddonLifecycle.AddonEventDelegate? anyAddonShow = null;
        var lifecycle = BatchService<IAddonLifecycle>((method, args) =>
        {
            if (method.Name == "RegisterListener" && args is [AddonEvent.PreShow, IAddonLifecycle.AddonEventDelegate callback])
                anyAddonShow = callback;
            return null;
        });
        var log = BatchService<IPluginLog>();
        var gameGui = BatchBGameGui(0);
        var data = BatchService<IDataManager>();
        var inventory = new InventoryService(client, data, log);
        var gameUi = new GameUiService(gameGui, log);
        var config = new Configuration { MateriaFeatureEnabled = true };
        using var tracker = new AddonStateTracker(lifecycle, log, gameGui);
        using var extract = new MateriaExtractService(framework, condition, log, inventory, gameUi, config, tracker);
        using var retrieve = new MateriaRetrievalService(framework, condition, client, lifecycle, BatchService<IContextMenu>(),
            data, log, inventory, gameUi, extract, config, tracker);
        if (!extract.TryPauseForRetrieval(out var pause)) return false;
        BatchSet(retrieve, "_extractPauseLease", pause);
        var queue = BatchGet<MateriaRetrievalQueue>(retrieve, "_queue");
        queue.TryEnqueue(RetrievalItem(0, 1, 55));
        BatchInvoke(retrieve, "BeginRun");
        BatchSet(retrieve, "_nextActionAt", trigger == "occupied" ? 0L : long.MaxValue);
        if (trigger == "zone")
            territoryChanged?.DynamicInvoke(5u);
        else
        {
            if (trigger == "occupied") BatchSet(retrieve, "_occupiedDeadline", (long?)Environment.TickCount64);
            if (trigger == "SelectYesno")
            {
                var args = (AddonShowArgs)Activator.CreateInstance(typeof(AddonShowArgs), nonPublic: true)!;
                typeof(AddonArgs).GetProperty(nameof(AddonArgs.AddonName))!.SetValue(args, "SelectYesno");
                BatchSet(retrieve, "_watchingUnexpectedAddons", true);
                anyAddonShow?.Invoke(AddonEvent.PreShow, args);
            }
            BatchInvoke(retrieve, "OnFrameworkUpdate", framework);
        }
        var expected = trigger is "zone" or "between" ? MateriaRetrievalRunState.Aborted : MateriaRetrievalRunState.Failed;
        return retrieve.RunState == expected && !extract.IsPausedForRetrieval && queue.RemainingCount == 0;
    }

    private static bool ExtractWaitAndHalt()
    {
        var config = new Configuration { MateriaFeatureEnabled = true, MateriaExtractEnabled = true };
        var log = BatchService<IPluginLog>();
        using var tracker = new AddonStateTracker(BatchService<IAddonLifecycle>(), log, BatchBGameGui(0));
        using var extract = new MateriaExtractService(BatchService<IFramework>(), BatchService<ICondition>(), log,
            null!, null!, config, tracker);
        var target = BatchBItem();
        for (var frame = 0; frame < 4; frame++)
            BatchInvoke(extract, "SelectListEntry", 100L, target with { Spiritbond = 5000 });
        if (!config.MateriaExtractEnabled || BatchGet<int>(extract, "_consecutiveUiFailures") != 0
            || extract.HasPendingMaterializeDialog) return false;
        BatchSet(extract, "_waitingForResult", true);
        BatchSet(extract, "_resultExpectedBy", 600L);
        BatchInvoke(extract, "ApplyPendingResult", 599L, target, target, false);
        if (!config.MateriaExtractEnabled || !extract.HasPendingMaterializeDialog) return false;
        BatchInvoke(extract, "ApplyPendingResult", 600L, target, target, false);
        return !config.MateriaExtractEnabled && !extract.HasPendingMaterializeDialog
            && MateriaExtractService.ExtractionObserved(target, target with { Spiritbond = 0 }, false);
    }

    private static unsafe bool ButtonClickSelection()
    {
        var node = new AtkResNode();
        var otherNode = new AtkResNode();
        var listener = new AtkEventListener();
        var otherListener = new AtkEventListener();
        var proper = new AtkEvent { Target = &node.AtkEventTarget, Listener = &listener };
        proper.State.EventType = AtkEventType.ButtonClick;
        var wrongTarget = proper;
        wrongTarget.Target = &otherNode.AtkEventTarget;
        wrongTarget.NextEvent = &proper;
        var wrongListener = proper;
        wrongListener.Listener = &otherListener;
        wrongListener.NextEvent = &wrongTarget;
        var head = proper;
        head.State.EventType = AtkEventType.MouseDown;
        head.NextEvent = &wrongListener;
        if (GameUiService.FindButtonClickEvent(&head, &listener, &node) != &proper) return false;
        wrongTarget.NextEvent = null;
        return GameUiService.FindButtonClickEvent(&head, &listener, &node) == null;
    }

    private static IGameGui BatchBGameGui(nint address) =>
        BatchService<IGameGui>((method, _) => method.Name == "GetAddonByName" ? new AtkUnitBasePtr(address) : null);

    private static unsafe bool DutyReadyLifecycle(bool disableBetweenPopups = false)
    {
        var addon = new AtkUnitBase();
        addon.IsVisible = true;
        var log = BatchService<IPluginLog>();
        var framework = BatchService<IFramework>();
        using var tracker = new AddonStateTracker(BatchService<IAddonLifecycle>(), log, BatchBGameGui((nint)(&addon)));
        const string name = "ContentsFinderConfirm";
        tracker.Register(name);
        var inactive = true;
        var starts = 0;
        var stops = 0;
        var playback = new DutyReadySoundPlayback(log, () => { starts++; return true; }, () => false, () => stops++);
        var config = new Configuration { DutyReadySoundNotificationEnabled = true };
        using var duty = new DutyReadyNotificationService(framework, config, tracker, playback, () => inactive);
        BatchInvoke(tracker, "OnAddonEvent", name, AddonEvent.PostSetup, (nint)(&addon));
        BatchInvoke(duty, "OnFrameworkUpdate", framework);
        inactive = false;
        BatchSet(duty, "_nextWindowCheckAt", 0L);
        BatchInvoke(duty, "OnFrameworkUpdate", framework);
        inactive = true;
        BatchSet(duty, "_nextWindowCheckAt", 0L);
        BatchInvoke(duty, "OnFrameworkUpdate", framework);
        if (starts != 1 || stops != 1 || !tracker.GetSnapshot(name).Visible) return false;
        if (disableBetweenPopups)
        {
            config.DutyReadySoundNotificationEnabled = false;
            BatchInvoke(duty, "OnFrameworkUpdate", framework);
        }
        BatchInvoke(tracker, "OnAddonEvent", name, AddonEvent.PreHide, (nint)(&addon));
        if (!disableBetweenPopups)
            BatchInvoke(duty, "OnFrameworkUpdate", framework);
        BatchInvoke(tracker, "OnAddonEvent", name, AddonEvent.PreShow, (nint)(&addon));
        config.DutyReadySoundNotificationEnabled = true;
        BatchInvoke(duty, "OnFrameworkUpdate", framework);
        BatchInvoke(duty, "OnFrameworkUpdate", framework);
        return starts == 2;
    }

    private static bool DutyReadyPlayback()
    {
        var waveSucceeds = false;
        var beeps = 0;
        var stops = 0;
        var log = BatchService<IPluginLog>();
        var playback = new DutyReadySoundPlayback(log, () => waveSucceeds, () => { beeps++; return true; }, () => stops++);
        using var tracker = new AddonStateTracker(BatchService<IAddonLifecycle>(), log, BatchBGameGui(0));
        var duty = new DutyReadyNotificationService(BatchService<IFramework>(), new(), tracker, playback, () => false);
        duty.PlayTest();
        waveSucceeds = true;
        duty.PlayTest();
        duty.Dispose();
        return beeps == 1 && stops == 1;
    }

    private static unsafe bool SalvageResultLifecycle()
    {
        var addon = new AtkUnitBase();
        using var tracker = new AddonStateTracker(BatchService<IAddonLifecycle>(), BatchService<IPluginLog>(),
            BatchBGameGui((nint)(&addon)));
        const string name = "SalvageResult";
        tracker.Register(name);
        var baseline = tracker.GetOpenVersion(name);
        BatchInvoke(tracker, "OnAddonEvent", name, AddonEvent.PreSetup, (nint)(&addon));
        BatchInvoke(tracker, "OnAddonEvent", name, AddonEvent.PostSetup, (nint)(&addon));
        BatchInvoke(tracker, "OnAddonEvent", name, AddonEvent.PreFinalize, (nint)(&addon));
        var observed = tracker.GetOpenVersion(name) != baseline;
        return !tracker.GetSnapshot(name).Visible && DesynthService.WasConsumed(BatchBItem(), null, true, observed);
    }

    private static bool MapOffsets() =>
        Near(MapCoordinateConverter.ConvertFromFloat(0, 0, 400, false), 6.12f)
        && Near(MapCoordinateConverter.ConvertFromFloat(0, -77, 400, false), 4.58f)
        && Near(MapCoordinateConverter.ConvertFromFloat(100, -77, 400, true), 6.6f)
        && Near(MapCoordinateConverter.ConvertFromFloat(-96, 0, 100, false), 19.56f);

    private static bool SouthernThanalanTeleport()
    {
        // Map 23, MapMarker range 42, subrows 18 and 22.
        var littleAlaMhigo = new AetheryteEntry(19, 146, "Little Ala Mhigo",
            MapCoordinateConverter.ConvertFromMarker(865, 100), MapCoordinateConverter.ConvertFromMarker(607, 100));
        var forgottenSprings = new AetheryteEntry(20, 146, "Forgotten Springs",
            MapCoordinateConverter.ConvertFromMarker(697, 100), MapCoordinateConverter.ConvertFromMarker(1430, 100));
        AetheryteEntry[] markers = [littleAlaMhigo, forgottenSprings];
        return TeleportService.MatchesAetheryteMarker(3, 19, 19)
            && !TeleportService.MatchesAetheryteMarker(1, 19, 19)
            && !TeleportService.MatchesAetheryteMarker(3, 20, 19)
            && Near(littleAlaMhigo.MapX, 18.316f) && Near(littleAlaMhigo.MapY, 13.152f)
            && Near(forgottenSprings.MapX, 14.954f) && Near(forgottenSprings.MapY, 29.628f)
            && TeleportService.SelectNearest(markers, new HashSet<uint> { 19, 20 }, 18, 13) == littleAlaMhigo
            && TeleportService.SelectNearest(markers, new HashSet<uint> { 20 }, 18, 13) == forgottenSprings
            && TeleportService.SelectNearest(markers, new HashSet<uint>(), 18, 13) == null;
    }

    private static bool Near(float actual, float expected) => Math.Abs(actual - expected) <= .002f;

    private static bool CoreSettingsRoundTrip()
    {
        var saved = new Configuration { ShopSearchAreaPriority = [], DiscordWebhookUrl = null!,
            DesynthTargetMode = (DesynthTargetMode)99, DesynthTargetCount = 200 };
        var restarted = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(saved))!;
        restarted.NormalizeAndMigrate();
        if (!restarted.TryParseImport(saved.ExportToBase64(), out var imported, out _)) return false;
        var applied = new Configuration();
        applied.ApplyFrom(imported);
        var unset = JsonSerializer.Deserialize<Configuration>("{}")!;
        var explicitNull = new Configuration { ShopSearchAreaPriority = null! };
        explicitNull.NormalizeAndMigrate();
        return restarted.ShopSearchAreaPriority.Count == 0 && applied.ShopSearchAreaPriority.Count == 0
            && unset.ShopSearchAreaPriority.Count == 6 && explicitNull.ShopSearchAreaPriority.Count == 6
            && restarted.DiscordWebhookUrl == "" && applied.DiscordWebhookUrl == ""
            && restarted.DesynthTargetMode == DesynthTargetMode.Count && restarted.DesynthTargetCount == 1
            && applied.DesynthTargetMode == DesynthTargetMode.Count && applied.DesynthTargetCount == 1;
    }

    private static bool NewtonsoftShopAreaPriority()
    {
        var empty = Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>("""{"ShopSearchAreaPriority":[]}""")!;
        var limsa = Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>("""{"ShopSearchAreaPriority":[128]}""")!;
        empty.NormalizeAndMigrate();
        limsa.NormalizeAndMigrate();
        return empty.ShopSearchAreaPriority.Count == 0 && limsa.ShopSearchAreaPriority.SequenceEqual([128u]);
    }

    private static bool DesynthSettingsChange()
    {
        var client = BatchService<IClientState>((method, _) => method.Name == "get_IsLoggedIn" ? true : null);
        var player = BatchService<IPlayerState>((method, _) => method.Name switch
        {
            "get_IsLoaded" => true,
            "get_ClassJob" => new Lumina.Excel.RowRef<Lumina.Excel.Sheets.ClassJob>(null!, 16),
            _ => null,
        });
        var log = BatchService<IPluginLog>();
        var framework = BatchService<IFramework>();
        var config = new Configuration { DesynthFeatureEnabled = true, DesynthTargetMode = (DesynthTargetMode)99,
            DesynthJobCondition = JobCondition.Any };
        using var tracker = new AddonStateTracker(BatchService<IAddonLifecycle>(), log, BatchBGameGui(0));
        using var desynth = new DesynthService(framework, BatchService<ICondition>(), client, log,
            new InventoryService(client, BatchService<IDataManager>(), log), new JobService(player, log), null!, config, tracker);
        var options = new DesynthOptions(desynth.PreviewVersion, [new DesynthTarget(BatchBItem(), 1)]);
        if (!desynth.StartDesynthAsync(options).IsCompleted || desynth.IsProcessing) return false;
        config.DesynthTargetMode = DesynthTargetMode.Count;
        foreach (var phase in new[] { "Selecting", "WaitingForDialog" })
        {
            config.DesynthJobCondition = JobCondition.Any;
            var task = desynth.StartDesynthAsync(options);
            if (!desynth.IsProcessing) return false;
            var state = desynth.GetType().GetField("_state", BatchMembers)!.FieldType;
            BatchSet(desynth, "_state", Enum.Parse(state, phase));
            BatchSet(desynth, "_nextActionAt", long.MaxValue);
            config.DesynthJobCondition = JobCondition.CrafterOnly;
            BatchInvoke(desynth, "OnFrameworkUpdate", framework);
            if (!task.IsCompletedSuccessfully || desynth.IsProcessing) return false;
        }
        config.DesynthJobCondition = JobCondition.Any;
        config.DesynthTargetCount = 2;
        var twoItems = new DesynthOptions(desynth.PreviewVersion, [new DesynthTarget(BatchBItem(), 2)]);
        var countChanged = desynth.StartDesynthAsync(twoItems);
        if (!desynth.IsProcessing) return false;
        config.DesynthTargetCount = 1;
        BatchInvoke(desynth, "OnFrameworkUpdate", framework);
        if (!countChanged.IsCompletedSuccessfully || desynth.IsProcessing) return false;

        var imported = desynth.StartDesynthAsync(options);
        if (!desynth.IsProcessing) return false;
        desynth.SyncFromConfiguration();
        return imported.IsCompletedSuccessfully && desynth.PreviewVersion != options.PreviewVersion
            && desynth.StartDesynthAsync(options).IsCompletedSuccessfully && !desynth.IsProcessing;
    }

    private static bool InventoryCacheIdle()
    {
        var scans = 0;
        var client = BatchService<IClientState>((method, _) => method.Name == "get_IsLoggedIn" ? true : null);
        var excel = BatchService<IDataManager>((method, _) =>
        {
            if (method.Name == "GetExcelSheet") scans++;
            return null;
        });
        var log = BatchService<IPluginLog>();
        var cache = new InventoryCacheService(new InventoryService(client, excel, log), log);
        var request = new DesynthPreviewRequest(1, 999, DesynthTargetMode.Count, 1);
        var a = cache.GetSnapshot(request, false, false);
        cache.MarkDirty();
        var b = cache.GetSnapshot(request, false, false, forceRefresh: true);
        return scans == 0 && Equals(a, b);
    }

    private static bool MateriaQueueDisplayCache()
    {
        var queue = new MateriaRetrievalQueue();
        for (var i = 0; i < 8; i++) queue.TryEnqueue(RetrievalItem(i, 1, (uint)(55 + i)));
        var first = queue.GetSnapshot();
        var again = queue.GetSnapshot();
        queue.TryBeginNext();
        var changed = queue.GetSnapshot();
        return ReferenceEquals(first.WaitingItemNames, again.WaitingItemNames)
            && !ReferenceEquals(again.WaitingItemNames, changed.WaitingItemNames)
            && changed.WaitingItemNames.Count == 5 && changed.WaitingCount == 7;
    }

    private static readonly DateTime BatchBTime = new(2026, 12, 3, 1, 0, 0, DateTimeKind.Utc);

    private static SubmarineData[] BatchBSubmarines() =>
        Enumerable.Range(1, 4).Select(i => new SubmarineData { Name = $"Sub {i}", RegisterTime = BatchBTime.AddDays(-1),
            ReturnTime = BatchBTime.AddHours(i), Status = SubmarineStatus.Exploring }).ToArray();

    private static bool WithBatchBStorage(Func<string, IPluginLog, bool> run)
    {
        var directory = Directory.CreateTempSubdirectory("xiv-batch-b-");
        try
        {
            return run(Path.Combine(directory.FullName, "submarine_data.json"), BatchService<IPluginLog>());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static bool WaitForStorage(SubmarineDataStorage storage) =>
        SpinWait.SpinUntil(() => storage.HasLoadedData, TimeSpan.FromSeconds(3));

    private static bool SubmarinePartialRoster() => WithBatchBStorage((path, log) =>
    {
        using var storage = new SubmarineDataStorage(path, log);
        if (!WaitForStorage(storage)) return false;
        var roster = new SubmarineRosterObservation();
        var four = BatchBSubmarines();
        storage.Update(1, "FC Member", four, BatchBTime);
        var partial = four.Take(1).ToArray();
        var previous = storage.Get(1)!.Submarines;
        return !roster.CanApply(previous, partial) && storage.Get(1)!.Submarines.Count == 4 && roster.CanApply(previous, four);
    });

    private static bool SubmarineLastRemoval() => WithBatchBStorage((path, log) =>
    {
        SubmarineData[] one = [BatchBSubmarines()[0]];
        var roster = new SubmarineRosterObservation();
        using (var initial = new SubmarineDataStorage(path, log))
        {
            if (!WaitForStorage(initial)) return false;
            initial.Update(1, "FC Member", one, BatchBTime);
        }
        using (var storage = new SubmarineDataStorage(path, log))
        {
            if (!WaitForStorage(storage) || storage.Get(1)?.Submarines.Count != 1) return false;
            if (roster.CanApply(one, []) || !roster.CanApply(one, [])) return false;
            storage.Update(1, "FC Member", [], BatchBTime.AddSeconds(5));
        }
        using var restarted = new SubmarineDataStorage(path, log);
        return WaitForStorage(restarted) && restarted.Get(1)?.Submarines.Count == 0;
    });

    private static bool SubmarineRemovalDuringSave() => WithBatchBStorage((path, log) =>
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(3);
        var writes = 0;
        using (var storage = new SubmarineDataStorage(path, log, replaceFile: (source, destination) =>
        {
            if (Interlocked.Increment(ref writes) == 1)
            {
                entered.Set();
                if (!release.Wait(timeout)) throw new IOException("Timed out waiting for the test edit");
            }
            File.Move(source, destination, true);
        }))
        {
            if (!BatchGet<Task>(storage, "_diskWork").Wait(timeout) || !storage.HasLoadedData) return false;
            storage.Update(1, "FC Member", [BatchBSubmarines()[0]], BatchBTime);
            storage.Save();
            try
            {
                if (!entered.Wait(timeout)) return false;
                storage.Update(1, "FC Member", [], BatchBTime.AddSeconds(1));
            }
            finally
            {
                release.Set();
            }
            if (!BatchGet<Task>(storage, "_diskWork").Wait(timeout) || storage.Get(1)?.Submarines.Count != 0)
                return false;
            storage.Save();
            if (!BatchGet<Task>(storage, "_diskWork").Wait(timeout)) return false;
        }
        using var restarted = new SubmarineDataStorage(path, log);
        return WaitForStorage(restarted) && restarted.Get(1)?.Submarines.Count == 0 && writes == 2;
    });

    private static bool SubmarineFlushRetries() => WithBatchBStorage((path, log) =>
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var reads = 0;
        var writes = 0;
        using var storage = new SubmarineDataStorage(path, log, file =>
        {
            var attempt = Interlocked.Increment(ref reads);
            if (attempt == 1)
            {
                started.Set();
                release.Wait(TimeSpan.FromSeconds(3));
            }
            if (attempt <= 2) throw new IOException("Simulated read lock");
            return File.ReadAllText(file);
        }, (source, destination) =>
        {
            if (Interlocked.Increment(ref writes) == 1) throw new IOException("Simulated write lock");
            File.Move(source, destination, true);
        });
        if (!started.Wait(TimeSpan.FromSeconds(3))) return false;
        storage.Update(1, "FC Member", BatchBSubmarines(), BatchBTime);
        var disposeTask = Task.Run(storage.Dispose);
        bool completedPrematurely;
        try { completedPrematurely = disposeTask.Wait(1100); }
        finally { release.Set(); }
        return !completedPrematurely && disposeTask.Wait(TimeSpan.FromSeconds(5))
            && reads == 4 && writes == 2 && File.Exists(path);
    });

    private static bool SubmarineRetriesOutsideUi() => WithBatchBStorage((path, log) =>
    {
        var reads = 0;
        using var storage = new SubmarineDataStorage(path, log, file =>
        {
            if (Interlocked.Increment(ref reads) == 1) throw new IOException("Read locked");
            return File.ReadAllText(file);
        });
        var initialRead = (Task)typeof(SubmarineDataStorage).GetField("_diskWork", BatchMembers)!.GetValue(storage)!;
        if (!initialRead.Wait(TimeSpan.FromSeconds(3)) || storage.HasLoadedData) return false;

        BatchSet(storage, "_nextDiskCheck", 0L);
        var framework = BatchService<IFramework>();
        using var service = new SubmarineService(framework, BatchService<IClientState>(), BatchService<IObjectTable>(),
            BatchService<IPlayerState>(), log, new Configuration { SubmarineTrackerEnabled = false }, storage, null!);
        BatchInvoke(service, "OnUpdate", framework);
        return WaitForStorage(storage) && reads == 2;
    });

    private static bool SubmarineRecoversPendingChanges() => WithBatchBStorage((path, log) =>
    {
        using (var locked = new SubmarineDataStorage(path, log, replaceFile: (_, _) => throw new IOException("Locked"),
                   shutdownRetryMilliseconds: 50))
        {
            if (!WaitForStorage(locked)) return false;
            locked.Update(1, "FC Member", BatchBSubmarines(), BatchBTime);
        }

        var pending = Directory.GetFiles(Path.GetDirectoryName(path)!, "submarine_data.json.pending.*.json").Single();
        using var restarted = new SubmarineDataStorage(path, log);
        return WaitForStorage(restarted) && restarted.Get(1)?.Submarines.Count == 4
            && File.Exists(path) && !File.Exists(pending);
    });

    private static bool SubmarineQuarantinesCorruption() => WithBatchBStorage((path, log) =>
    {
        const string corrupt = "{broken-json";
        File.WriteAllText(path, corrupt);
        using (var storage = new SubmarineDataStorage(path, log))
        {
            if (!WaitForStorage(storage)) return false;
            storage.Update(1, "FC Member", BatchBSubmarines(), BatchBTime);
        }
        var backup = Directory.GetFiles(Path.GetDirectoryName(path)!, "submarine_data.json.corrupt.*.bak").Single();
        using var restarted = new SubmarineDataStorage(path, log);
        return File.ReadAllText(backup) == corrupt && WaitForStorage(restarted) && restarted.Get(1)?.Submarines.Count == 4;
    });

    private static bool SubmarineConflictingClients() => WithBatchBStorage((path, log) =>
    {
        var initial = BatchBSubmarines();
        using (var seed = new SubmarineDataStorage(path, log))
        {
            if (!WaitForStorage(seed)) return false;
            seed.Update(1, "FC Member", initial, BatchBTime);
        }
        using var older = new SubmarineDataStorage(path, log);
        using var newer = new SubmarineDataStorage(path, log);
        if (!WaitForStorage(older) || !WaitForStorage(newer)) return false;
        var olderObservation = initial.ToArray();
        olderObservation[0] = initial[0] with { ReturnTime = BatchBTime.AddHours(12) };
        olderObservation[1] = initial[1] with { Rank = 2 };
        var newerObservation = initial.ToArray();
        newerObservation[0] = initial[0] with { ReturnTime = BatchBTime.AddHours(18) };
        older.Update(1, "FC Member", olderObservation, BatchBTime.AddSeconds(5));
        newer.Update(1, "FC Member", newerObservation, BatchBTime.AddSeconds(10));
        newer.Dispose();
        older.Dispose();
        using var reader = new SubmarineDataStorage(path, log);
        return WaitForStorage(reader) && reader.Get(1) is { } character
            && character.Submarines.Single(s => s.Name == initial[0].Name).ReturnTime == BatchBTime.AddHours(18)
            && character.Submarines.Single(s => s.Name == initial[1].Name).Rank == 2;
    });

    private static bool SubmarineImmutableSnapshot() => WithBatchBStorage((path, log) =>
    {
        using var storage = new SubmarineDataStorage(path, log);
        if (!WaitForStorage(storage)) return false;
        var before = storage.GetAll();
        var four = BatchBSubmarines();
        storage.Update(1, "FC Member", four, BatchBTime);
        var snapshot = storage.GetAll();
        four[0] = four[0] with { Name = "Changed outside storage" };
        return before.Count == 0 && ReferenceEquals(snapshot, storage.GetAll())
            && snapshot[1].Submarines[0].Name == "Sub 1";
    });

    private static bool SubmarineVoyageDiff()
    {
        var tracker = new SubmarineVoyageNotifications();
        var first = BatchBSubmarines();
        tracker.Observe(first);
        if (tracker.Pending != null) return false;
        var next = first.ToArray();
        next[0] = first[0] with { ReturnTime = first[0].ReturnTime.AddDays(1) };
        tracker.Observe(next);
        tracker.Observe(next);
        if (tracker.Pending != next) return false;
        tracker.Complete(new(DiscordDeliveryResult.Retryable), 0, 3);
        if (tracker.Pending != next) return false;
        tracker.Complete(new(DiscordDeliveryResult.Sent), 0, 3);
        tracker.Observe(next);
        tracker.Observe(next.Take(3).Reverse().ToArray());
        tracker.Observe(first);
        if (tracker.Pending != null) return false;
        tracker.Observe(first.Select(sub => sub with { ReturnTime = sub.ReturnTime.AddDays(2) }).ToArray());
        if (tracker.Pending == null) return false;
        tracker.Complete(new(DiscordDeliveryResult.Unknown), 0, 3);
        return tracker.Pending == null;
    }

    private static bool SubmarinePendingAfterLogin()
    {
        var tracker = new SubmarineVoyageNotifications();
        var first = BatchBSubmarines();
        tracker.Observe(first);
        var next = first.Select(sub => sub with { ReturnTime = sub.ReturnTime.AddDays(1) }).ToArray();
        tracker.Observe(next);
        tracker.SendPending(true, 0, 3, _ => Task.FromResult(new DiscordDelivery(DiscordDeliveryResult.Retryable)));

        tracker.BeginSession();
        tracker.Observe(first);
        tracker.Observe(next);
        var sends = 0;
        Task<DiscordDelivery> Send(IReadOnlyList<SubmarineData> voyage)
        {
            if (ReferenceEquals(voyage, next)) sends++;
            return Task.FromResult(new DiscordDelivery(DiscordDeliveryResult.Sent));
        }

        tracker.SendPending(true, 5000, 3, Send);
        tracker.SendPending(true, 10000, 3, Send);
        return sends == 1 && tracker.Pending == null;
    }

    private static Configuration TestDiscordConfiguration() => new()
    {
        DiscordWebhookUrl = "https://example.invalid/",
        SubmarineTrackerEnabled = true,
        SubmarineNotificationEnabled = true,
    };

    private static DiscordService TestDiscord(Configuration config, HttpMessageHandler handler,
        Func<TimeSpan, CancellationToken, Task>? delay = null) =>
        new(config, BatchService<IPluginLog>(), BatchService<IChatGui>(), handler, delay ?? ((_, _) => Task.CompletedTask));

    private static bool DiscordHttpsOnly()
    {
        var config = TestDiscordConfiguration();
        var handler = new BatchBHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        using var discord = TestDiscord(config, handler);
        foreach (var scheme in new[] { "http", "ftp" })
        {
            config.DiscordWebhookUrl = $"{scheme}://example.invalid/";
            if (discord.SendPayloadAsync(new()).GetAwaiter().GetResult().Result != DiscordDeliveryResult.Rejected
                || discord.SendPayloadAsync(new(), isTest: true).GetAwaiter().GetResult().Result != DiscordDeliveryResult.Rejected)
                return false;
        }
        return handler.Calls == 0;
    }

    private static bool DiscordAmbiguousDelivery()
    {
        foreach (var failure in new Exception[] { new TaskCanceledException("Timed out"),
            new HttpRequestException(HttpRequestError.ResponseEnded, "Response lost") })
        {
            var handler = new BatchBHttpHandler(_ => Task.FromException<HttpResponseMessage>(failure));
            using var discord = TestDiscord(TestDiscordConfiguration(), handler);
            if (discord.SendPayloadAsync(new()).GetAwaiter().GetResult().Result != DiscordDeliveryResult.Unknown || handler.Calls != 1)
                return false;
        }
        return true;
    }

    private static HttpResponseMessage BatchBRateLimit(int seconds = 2)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        return response;
    }

    private static bool DiscordDisabled429()
    {
        var config = TestDiscordConfiguration();
        var handler = new BatchBHttpHandler(_ => Task.FromResult(BatchBRateLimit()));
        using var discord = TestDiscord(config, handler);
        var (queue, _) = QueueTwoVoyageNotifications();
        Task<DiscordDelivery> Send(IReadOnlyList<SubmarineData> _) => discord.SendPayloadAsync(new());
        queue.SendPending(true, 0, 3, Send);
        config.SubmarineTrackerEnabled = false;
        queue.SendPending(false, 5000, 3, Send);
        queue.SendPending(false, 10000, 3, Send);
        return queue.Pending != null && handler.Calls == 1;
    }

    private static bool DiscordRetry429()
    {
        var handler = new BatchBHttpHandler(call => Task.FromResult(call == 1
            ? BatchBRateLimit() : new HttpResponseMessage(HttpStatusCode.NoContent)));
        var waited = TimeSpan.Zero;
        using var discord = TestDiscord(TestDiscordConfiguration(), handler, (delay, _) =>
        {
            waited += delay;
            return Task.CompletedTask;
        });
        return discord.SendPayloadAsync(new(), isTest: true).GetAwaiter().GetResult().Result == DiscordDeliveryResult.Sent
            && handler.Calls == 2 && waited == TimeSpan.FromSeconds(2);
    }

    private static (SubmarineVoyageNotifications Queue, SubmarineData[] Second) QueueTwoVoyageNotifications()
    {
        var queue = new SubmarineVoyageNotifications();
        var baseline = BatchBSubmarines();
        queue.Observe(baseline);
        queue.Observe(baseline.Select(sub => sub with { ReturnTime = sub.ReturnTime.AddDays(1) }).ToArray());
        var second = baseline.Select(sub => sub with { ReturnTime = sub.ReturnTime.AddDays(2) }).ToArray();
        queue.Observe(second);
        return (queue, second);
    }

    private static bool DiscordDropsDeletedWebhook()
    {
        var handler = new BatchBHttpHandler(call => Task.FromResult(new HttpResponseMessage(
            call == 1 ? HttpStatusCode.NotFound : HttpStatusCode.NoContent)));
        var warnings = 0;
        var log = BatchService<IPluginLog>((method, _) =>
        {
            if (method.Name == "Warning") warnings++;
            return null;
        });
        using var discord = TestDiscord(TestDiscordConfiguration(), handler);
        var (queue, second) = QueueTwoVoyageNotifications();
        Task<DiscordDelivery> Send(IReadOnlyList<SubmarineData> voyage) =>
            SubmarineNotificationDispatcher.SendSafeAsync(discord, log, "Test", "World", voyage);

        queue.SendPending(true, 0, 3, Send);
        queue.SendPending(true, 5000, 3, Send);
        if (handler.Calls != 2 || queue.Pending != second || warnings != 1) return false;
        queue.SendPending(true, 10000, 3, Send);
        return queue.Pending == null;
    }

    private static bool DiscordQueueRetryLimit()
    {
        var handler = new BatchBHttpHandler(call => Task.FromResult(call <= 2
            ? BatchBRateLimit(12) : new HttpResponseMessage(HttpStatusCode.NoContent)));
        using var discord = TestDiscord(TestDiscordConfiguration(), handler);
        var log = BatchService<IPluginLog>();
        var (queue, second) = QueueTwoVoyageNotifications();
        Task<DiscordDelivery> Send(IReadOnlyList<SubmarineData> voyage) =>
            SubmarineNotificationDispatcher.SendSafeAsync(discord, log, "Test", "World", voyage);

        queue.SendPending(true, 0, 1, Send);
        queue.SendPending(true, 1000, 1, Send);
        queue.SendPending(true, 12_999, 1, Send);
        if (handler.Calls != 1 || queue.Pending == second) return false;
        queue.SendPending(true, 13_000, 1, Send);
        queue.SendPending(true, 14_000, 1, Send);
        queue.SendPending(true, 25_999, 1, Send);
        if (handler.Calls != 2 || queue.Pending != second) return false;
        queue.SendPending(true, 26_000, 1, Send);
        queue.SendPending(true, 27_000, 1, Send);
        return handler.Calls == 3 && queue.Pending == null;
    }

    private sealed class BatchBHttpHandler(Func<int, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(++Calls);
    }
}
