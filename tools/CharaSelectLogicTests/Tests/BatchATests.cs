using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using XivMiniUtil;
using XivMiniUtil.Services.CharaSelect;
using XivMiniUtil.Services.TitleBackground;

internal static partial class TestRunner
{
    private const BindingFlags BatchMembers = BindingFlags.Instance | BindingFlags.NonPublic;
    private static TitleBackgroundCharacterSelectOverrideCandidate Elpis =>
        TitleBackgroundCharacterSelectOverrideCandidateRegistry.All.Single(candidate => candidate.RequiresSourceBackedLayout);
    private static string Fru => TitleBackgroundCharacterSelectOverrideCandidateRegistry.FruCandidateId;

    private static void AddBatchATests(List<LogicTestCase> tests)
    {
        void Test(int order, string name, Func<bool> check) => tests.Add(new LogicTestCase(order, name, check));

        Test(801, "title hooks start once per cycle when pre-login precedes logout", () => RunTitleHookCycles(true));
        Test(802, "title hooks start once per cycle when logout precedes pre-login", () => RunTitleHookCycles(false));
        Test(803, "title detours preserve the original result and call count through plugin errors", TitleDetourErrors);
        Test(804, "failed title hook disposal retains the original and blocks replacement until cleanup", TitleHookDisposal);
        Test(805, "title disposal releases subscriptions and hooks when map reset throws", TitleDisposal);
        Test(806, "CharaSelect display isolates pre and post exceptions while preserving its result", DisplayDetourErrors);
        Test(807, "territory restoration refuses changed entry identity or territory", () =>
            CharaSelectService.CanRestoreTerritory(10, 10, 2, 2)
            && !CharaSelectService.CanRestoreTerritory(10, 11, 2, 2)
            && !CharaSelectService.CanRestoreTerritory(10, 10, 2, 3));
        Test(808, "load and backup import ignore all supplied native signatures", KnownSignaturesOnLoadAndImport);
        Test(809, "address resolution rejects duplicates among required, optional and data targets", DuplicateAddresses);
        Test(810, "0.4.4 mode migration and import cannot activate a probe configuration", LegacyModeMigration);
        Test(811, "0.4.4 journal restores settings before migration and archives once after save", LegacyJournalRecovery);
        Test(812, "failed recovery save and unsupported future config retain the recovery journal", LegacyJournalFailure);
        Test(813, "constructor unwinds subscriptions and only reads the Lobby sheet on demand", TitleConstructorCleanup);
        Test(814, "a missing lobby pauses an active session while confirmed login stops it", MissingLobbyPauses);
        Test(815, "nested loads and delayed scene creation retain only the latest lobby target", PendingLobbyTarget);
        Test(816, "a pending Title map overrides a still-current Character Select map", () => ExitingCharacterSelect());
        Test(817, "a superseded scene cannot register after its original returns", StaleSceneRegistration);
        Test(818, "each partial scene-hook or backdrop start rolls back the active scene", PartialSceneRegistration);
        Test(819, "failed backdrop unregister retains only that group and avoids duplicate registration", BackdropUnregisterRetry);
        Test(820, "display slot normalization accepts only 0..39 and 100..139, including signed input", DisplayIndexBoundaries);
        Test(821, "a missing lobby immediately blocks stale character preset deletion", StalePresetSelection);
        Test(822, "disable or refresh stops only the tracked actor loop before refreshing live CharaSelect", RefreshEmoteDuringSelection);
        Test(823, "placement bounds are enforced during startup, import and native application", PlacementBounds);
        Test(824, "Elpis data survives switching to FRU and back", PreserveElpisPlacement);
        Test(825, "saved view replay has separate per-curve authorization after default framing expires", SavedCameraReplay);
        Test(826, "uncalibrated and different-candidate saved views use zero facing offset", FacingCalibration);
        Test(827, "queue notification is retained until layout matches and discarded with its scene", BackdropBeforeLayout);
        Test(828, "confirmation prompt can become valid or invalid using the same addon ID", UpdatedConfirmationPrompt);
        Test(829, "future configuration cannot be loaded, migrated, imported or overwritten", FutureConfiguration);
        Test(830, "display and execute hooks track real demand through feature, recording and disposal changes", OnDemandCharaHooks);
        Test(831, "unavailable emote polling remembers actor and emote until changes", UnavailableEmote);
        Test(832, "diagnostics retain placement, FRU and backdrop outcomes after login", LastSceneDiagnostics);
        Test(833, "version command uses fixed JST and sends the DLL path only to logging", VersionCommand);
        Test(834, "disposed CharaSelect detours skip observation, retain failed hooks and tolerate absent originals", DisposedCharaDetours);
        Test(835, "live placement gate rejects out-of-bounds poses and applies valid boundary coordinates", PlacementNativeWriteBounds);
        Test(836, "both camera curves replay the saved pose each time on the active lobby camera", SavedCameraNativeReplay);
        Test(837, "framework polling does not retry unavailable emotes until preset or actor changes", MissingEmotePolling);
        Test(840, "Title load recorded without AgentLobby supersedes Character Select", () => ExitingCharacterSelect(lobbyUnavailable: true));
        Test(841, "invalid recovery journal preserves the file and initializes other features", InvalidLegacyJournal);
        Test(842, "login hook disposal failure is retried on the next pre-login frame", TitleHookDisposalRetry);
        Test(843, "failed login confirmation prompt load retries on the next dialog", LoginConfirmationPromptLoadRetry);
        Test(844, "login wait dialog observer contains hook enable and disable exceptions", LoginWaitObserverHookErrors);
    }

    private static T BatchService<T>(Func<MethodInfo, object?[], object?>? call = null) where T : class
    {
        var service = DispatchProxy.Create<T, BatchServiceProxy>();
        ((BatchServiceProxy)(object)service).Call = call;
        return service;
    }

    private static MethodInfo BatchMethod(object instance, string method) =>
        instance.GetType().GetMethod(method, BatchMembers)!;

    private static object? BatchInvoke(object instance, string method, params object?[] args) =>
        BatchMethod(instance, method).Invoke(instance, args);

    private static T BatchGet<T>(object instance, string field) =>
        (T)instance.GetType().GetField(field, BatchMembers)!.GetValue(instance)!;

    private static void BatchSet(object instance, string field, object? value) =>
        instance.GetType().GetField(field, BatchMembers)!.SetValue(instance, value);

    private static T BatchDetour<T>(object instance, string name) where T : Delegate =>
        BatchMethod(instance, name).CreateDelegate<T>(instance);

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }

    private static Configuration ReadStoredConfig(string json) => Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>(json)!;

    private static string Backup(string configJson) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"Version\":1,\"Config\":" + configJson + "}"));

    private static bool KnownSignaturesOnLoadAndImport()
    {
        var signatures = typeof(Configuration).GetProperties()
            .Where(property => property.Name.StartsWith("TitleBackground") && property.Name.EndsWith("Signature"))
            .ToArray();
        var json = JsonSerializer.Serialize(signatures.ToDictionary(property => property.Name, _ => "DE AD BE EF"));
        var defaults = new Configuration();
        var loaded = ReadStoredConfig(json);
        var untouched = signatures.All(property => Equals(property.GetValue(loaded), "DE AD BE EF"));
        loaded.Initialize(BatchService<IDalamudPluginInterface>());
        if (!defaults.TryParseImport(Backup(json), out var imported, out _))
            return false;
        var applied = new Configuration();
        applied.ApplyFrom(imported);
        return signatures.Length == 6 && untouched && signatures.All(property =>
            new[] { loaded, imported, applied }.All(config => Equals(property.GetValue(defaults), property.GetValue(config))));
    }

    private static bool LegacyModeMigration()
    {
        foreach (var (value, allow) in new[] { ("0", false), ("1", false), ("2", true),
                     ("3", true), ("4", false), ("99", false), ("\"ResolveOnly\"", false), ("\"HookProbe\"", false) })
        {
            var json = $$"""
                {"Version":{{Configuration.CurrentVersion}},"TitleBackgroundOverrideEnabled":true,
                 "TitleBackgroundCharacterSelectOverrideCandidateId":"{{Fru}}",
                 "TitleBackgroundCharaSelectPlacementEnabled":true,"TitleBackgroundRuntimeMode":{{value}}}
                """;
            var loaded = ReadStoredConfig(json);
            loaded.Initialize(BatchService<IDalamudPluginInterface>());
            var applied = new Configuration();
            if (!applied.TryParseImport(Backup(json), out var imported, out _))
                return false;
            applied.ApplyFrom(imported);
            if (!new[] { loaded, applied }.All(config => config.TitleBackgroundOverrideEnabled == allow
                && config.TitleBackgroundCharaSelectPlacementEnabled == allow && config.TitleBackgroundRuntimeMode == null))
                return false;
        }
        return true;
    }

    private static string LegacyJournal() => $$"""
        {"SchemaVersion":1,"OriginalSettings":{
          "OverrideEnabled":true,"RuntimeMode":2,"CandidateId":"{{Elpis.Id}}",
          "TerritoryPath":"{{Elpis.TerritoryPath}}","TerritoryTypeId":{{Elpis.TerritoryId}},
          "LayoutTerritoryTypeId":{{Elpis.TerritoryId}},"LayoutLayerFilterKey":42,
          "CharaSelectPlacementEnabled":true,"CharaSelectPlacementCandidateId":"{{Elpis.Id}}",
          "CharaSelectPlacementPositionCaptured":true,"CharaSelectPlacementPositionX":4,
          "CharaSelectPlacementPositionY":5,"CharaSelectPlacementPositionZ":6,
          "CharaSelectPlacementRotation":0.5,
          "ViewEnabled":true,"ViewCandidateId":"{{Elpis.Id}}","ViewPoseCaptured":true,
          "ViewDirH":0.3,"ViewDirV":0.1,"ViewDistance":3,"ViewFovY":0.9,
          "FacingCalibrationCaptured":true,"FacingCalibrationCandidateId":"{{Elpis.Id}}",
          "FacingCalibrationOffset":0.2} }
        """;

    private static bool LegacyJournalRecovery()
    {
        var directory = Directory.CreateTempSubdirectory("xmu-legacy-");
        try
        {
            var path = Path.Combine(directory.FullName, TitleBackgroundLegacyRecovery.FileName);
            var journal = LegacyJournal();
            File.WriteAllText(path, journal);
            var config = new Configuration { Version = Configuration.CurrentVersion - 1,
                TitleBackgroundCharacterSelectOverrideCandidateId = Fru };
            var saves = 0;
            var persisted = false;
            var provider = BatchService<IDalamudPluginInterface>((method, args) =>
            {
                if (method.Name == "SavePluginConfig" && args[0] is Configuration saved)
                {
                    saves++;
                    persisted = File.Exists(path) && saved.Version == Configuration.CurrentVersion
                        && saved.TitleBackgroundOverrideEnabled && saved.TitleBackgroundRuntimeMode == null
                        && saved.TitleBackgroundCharacterSelectOverrideCandidateId == Elpis.Id
                        && saved.TitleBackgroundLayoutLayerFilterKey == 42
                        && saved.TitleBackgroundCharaSelectActivePlacementCandidateId == Elpis.Id
                        && saved.TitleBackgroundCharaSelectPlacementPositionCaptured
                        && saved.TitleBackgroundCharaSelectPlacementPositionX == 4
                        && saved.TitleBackgroundCharaSelectPlacementPositionY == 5
                        && saved.TitleBackgroundCharaSelectPlacementPositionZ == 6
                        && saved.TitleBackgroundCharaSelectPlacementRotation == 0.5f
                        && saved.TitleBackgroundCharaSelectViewPoseCaptured
                        && saved.TitleBackgroundCharaSelectViewDistance == 3
                        && saved.TitleBackgroundCharaSelectFacingCalibrationOffset == 0.2f;
                }
                return null;
            });
            using var env = new BatchEnvironment();
            TitleBackgroundLegacyRecovery.Initialize(directory.FullName, config, recovered => config.Initialize(provider, recovered), env.Log);
            var archived = directory.GetFiles().Single();
            TitleBackgroundLegacyRecovery.Initialize(directory.FullName, config, recovered => config.Initialize(provider, recovered), env.Log);
            return persisted && saves == 1 && !File.Exists(path) && File.ReadAllText(archived.FullName) == journal;
        }
        finally { directory.Delete(recursive: true); }
    }

    private static bool LegacyJournalFailure()
    {
        var directory = Directory.CreateTempSubdirectory("xmu-legacy-failure-");
        try
        {
            var path = Path.Combine(directory.FullName, TitleBackgroundLegacyRecovery.FileName);
            var journal = LegacyJournal();
            File.WriteAllText(path, journal);
            var config = new Configuration();
            using var env = new BatchEnvironment();
            var provider = BatchService<IDalamudPluginInterface>((method, _) =>
                method.Name == "SavePluginConfig" ? throw new IOException("save failed") : null);
            TitleBackgroundLegacyRecovery.Initialize(directory.FullName, config, recovered => config.Initialize(provider, recovered), env.Log);
            var failedSaveIsSafe = !config.TitleBackgroundOverrideEnabled && !config.TitleBackgroundCharaSelectPlacementEnabled
                && env.Warnings.Any(warning => warning.Contains("could not be saved"));
            var future = new Configuration { Version = Configuration.CurrentVersion + 1 };
            var rejected = Throws<NotSupportedException>(() => TitleBackgroundLegacyRecovery.Initialize(
                directory.FullName, future, _ => throw new InvalidOperationException("unexpected initialization"), env.Log));
            return failedSaveIsSafe && rejected && File.ReadAllText(path) == journal && directory.GetFiles().Length == 1;
        }
        finally { directory.Delete(recursive: true); }
    }

    private static bool InvalidLegacyJournal()
    {
        var directory = Directory.CreateTempSubdirectory("xmu-invalid-legacy-");
        try
        {
            using var env = new BatchEnvironment();
            var provider = BatchService<IDalamudPluginInterface>();
            var path = Path.Combine(directory.FullName, TitleBackgroundLegacyRecovery.FileName);
            var journal = LegacyJournal();
            foreach (var invalid in new[] { journal[..^5], journal.Replace("\"ViewDistance\":3", "\"ViewDistance\":[]") })
            {
                if (invalid == journal) return false;
                File.WriteAllText(path, invalid);
                var config = new Configuration
                {
                    TitleBackgroundOverrideEnabled = true, TitleBackgroundCharaSelectPlacementEnabled = true,
                    TitleBackgroundCharacterSelectOverrideCandidateId = Fru,
                    TitleBackgroundCharaSelectViewDistance = 6, DutyReadySoundNotificationEnabled = true,
                };
                var initialized = false;
                TitleBackgroundLegacyRecovery.Initialize(directory.FullName, config, recovered =>
                {
                    config.Initialize(provider, recovered);
                    initialized = !recovered;
                }, env.Log);
                if (!initialized || config.TitleBackgroundOverrideEnabled || config.TitleBackgroundCharaSelectPlacementEnabled
                    || config.TitleBackgroundCharacterSelectOverrideCandidateId != Fru || config.TitleBackgroundCharaSelectViewDistance != 6
                    || !config.DutyReadySoundNotificationEnabled || File.ReadAllText(path) != invalid
                    || directory.GetFiles().Length != 1)
                    return false;
            }
            return env.Warnings.Count(warning => warning.Contains("could not be read")) == 2;
        }
        finally { directory.Delete(recursive: true); }
    }

    private static bool FutureConfiguration()
    {
        var next = Configuration.CurrentVersion + 1;
        var json = $$"""{"Version":{{next}},"FutureField":{"Value":42},"TitleBackgroundOverrideEnabled":true}""";
        var future = ReadStoredConfig(json);
        var target = new Configuration();
        var saves = 0;
        var provider = BatchService<IDalamudPluginInterface>((method, _) =>
        {
            if (method.Name == "SavePluginConfig") saves++;
            return null;
        });
        var refused = Throws<NotSupportedException>(() => future.Initialize(provider))
            && Throws<NotSupportedException>(() => target.ApplyFrom(future))
            && Throws<NotSupportedException>(() => future.ApplyFrom(target))
            && !target.TryParseImport(Backup(json), out _, out var message) && message.Length > 0;
        future.Save();
        return refused && saves == 0 && future.Version == next && future.TitleBackgroundOverrideEnabled
            && target.Version == Configuration.CurrentVersion && !target.TitleBackgroundOverrideEnabled;
    }

    private static bool PlacementBounds()
    {
        var invalid = new[] { new Vector3(100001, 0, 0), new Vector3(0, -100001, 0), new Vector3(0, 0, 100001) };
        foreach (var position in invalid)
        {
            var json = $$"""
                {"TitleBackgroundCharaSelectPlacementPositionCaptured":true,
                 "TitleBackgroundCharaSelectPlacementPositionX":{{position.X}},
                 "TitleBackgroundCharaSelectPlacementPositionY":{{position.Y}},
                 "TitleBackgroundCharaSelectPlacementPositionZ":{{position.Z}}}
                """;
            var loaded = ReadStoredConfig(json);
            loaded.Initialize(BatchService<IDalamudPluginInterface>());
            if (loaded.TitleBackgroundCharaSelectPlacementPositionCaptured
                || !loaded.TryParseImport(Backup(json), out var imported, out _)
                || imported.TitleBackgroundCharaSelectPlacementPositionCaptured
                || new TitleBackgroundPlacementPose(position, 0f).IsWithinWriteBounds)
                return false;
        }
        return new TitleBackgroundPlacementPose(new Vector3(-100000, 100000, -100000), 0f).IsWithinWriteBounds
            && !new TitleBackgroundPlacementPose(Vector3.Zero, float.PositiveInfinity).IsWithinWriteBounds;
    }

    private static bool PreserveElpisPlacement()
    {
        using var env = new BatchEnvironment();
        BatchSet(env.Title, "_disposed", true);
        env.Config.TitleBackgroundTerritoryPath = Elpis.TerritoryPath;
        env.Config.TitleBackgroundTerritoryTypeId = Elpis.TerritoryId;
        env.Config.TitleBackgroundLayoutTerritoryTypeId = Elpis.TerritoryId;
        env.Config.TitleBackgroundCharaSelectPlacementCandidateId = Elpis.Id;
        env.Config.TitleBackgroundCharaSelectPlacementPositionCaptured = true;
        env.Config.TitleBackgroundCharaSelectPlacementPositionX = 123;
        env.Config.TitleBackgroundCharaSelectPlacementRotation = 0.7f;
        env.Title.SelectTitleBackgroundPreset(Elpis.Id);
        env.Title.SelectTitleBackgroundPreset(Fru);
        var fruActive = env.Config.TitleBackgroundCharaSelectActivePlacementCandidateId == Fru;
        var restored = new Configuration();
        restored.ApplyFrom(env.Config);
        env.Config.ApplyFrom(restored);
        env.Title.SelectTitleBackgroundPreset(Elpis.Id);
        return fruActive && env.Config.TitleBackgroundCharaSelectPlacementEnabled
            && env.Config.TitleBackgroundCharaSelectActivePlacementCandidateId == Elpis.Id
            && env.Config.TitleBackgroundCharaSelectPlacementCandidateId == Elpis.Id
            && env.Config.TitleBackgroundCharaSelectPlacementPositionCaptured
            && env.Config.TitleBackgroundCharaSelectPlacementPositionX == 123
            && env.Config.TitleBackgroundCharaSelectPlacementRotation == 0.7f;
    }

    private static bool SavedCameraReplay()
    {
        var replay = new TitleBackgroundCameraReplay();
        replay.Reset();
        for (var frame = 1; frame <= 8; frame++)
        {
            if (!replay.CanApply(false, false, frame))
                return false;
            replay.RecordDefaultApplied(frame);
            if (replay.CanApply(false, true, frame))
                return false;
        }
        replay.SavedViewApplied = true;
        return !replay.CanApply(false, true, 9) && !replay.CanApply(true, false, 9)
            && replay.CanApply(true, true, 9) && replay.CanApply(true, true, 9)
            && replay.CanApply(true, true, 600);
    }

    private static bool FacingCalibration() =>
        TitleBackgroundCameraReplay.ResolveFacingOffset(Elpis.Id, false, Elpis.Id, 1f) == 0f
        && TitleBackgroundCameraReplay.ResolveFacingOffset(Elpis.Id, true, Fru, 1f) == 0f
        && TitleBackgroundCameraReplay.ResolveFacingOffset(Elpis.Id, true, Elpis.Id, 1f) == 1f;

    private static bool DisplayIndexBoundaries() =>
        new[] { (39, 39), (40, -1), (99, -1), (100, 0), (127, 27), (128, 28), (139, 39), (140, -1), (255, -1) }
            .All(pair => CharaSelectService.NormalizeDisplayIndex(unchecked((sbyte)pair.Item1)) == pair.Item2);

    private static bool UnavailableEmote()
    {
        var tracker = new CharaSelectReplayTracker();
        var actor = new CharaSelectActorIdentityKey(1, 0, 0, 10);
        tracker.MarkUnavailable(actor, 123);
        return Enumerable.Range(0, 10).All(_ => tracker.IsUnavailable(actor, 123))
            && !tracker.IsUnavailable(actor, 124)
            && !tracker.IsUnavailable(new CharaSelectActorIdentityKey(2, 0, 0, 11), 123)
            && ClearAndCheck();

        bool ClearAndCheck()
        {
            tracker.Clear();
            return !tracker.IsUnavailable(actor, 123);
        }
    }

    private static bool UpdatedConfirmationPrompt()
    {
        var state = new TitleBackgroundLoginWaitBackdropState();
        state.ConfirmationPrompts.Add(new TitleBackgroundLoginConfirmationPrompt("", "でログインしますか？"));
        return !state.TryObserveConfirmation(42, "SelectYesno", "")
            && !state.TryObserveConfirmation(42, "SelectYesno", "削除しますか？")
            && state.TryObserveConfirmation(42, "SelectYesno", "キャラAでログインしますか？")
            && state.CanSuppress(42, true, 1, 0, [42])
            && !state.TryObserveConfirmation(42, "SelectYesno", "削除しますか？")
            && !state.CanSuppress(42, true, 1, 0, [42]);
    }

    private static bool VersionCommand()
    {
        var jst = Plugin.ToJst(new DateTime(2026, 12, 3, 20, 1, 0, DateTimeKind.Utc));
        var plugin = (Plugin)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Plugin));
        var location = new FileInfo(Path.Combine(AppContext.BaseDirectory, "version-test.dll"));
        var chat = new List<string>();
        var logs = new List<string>();
        BatchSet(plugin, "_pluginInterface", BatchService<IDalamudPluginInterface>((method, _) => method.Name switch
        {
            "get_AssemblyLocation" => location,
            "get_LoadTimeUTC" => jst.UtcDateTime,
            _ => null,
        }));
        BatchSet(plugin, "_chatGui", BatchService<IChatGui>((method, args) =>
        {
            if (method.Name == "Print") chat.AddRange(args.OfType<string>());
            return null;
        }));
        BatchSet(plugin, "_pluginLog", BatchService<IPluginLog>((method, args) =>
        {
            if (method.Name == "Information") logs.AddRange(args.OfType<object[]>().SelectMany(values => values.OfType<string>()));
            return null;
        }));
        BatchInvoke(plugin, "PrintVersionInfo");
        return jst.Offset == TimeSpan.FromHours(9) && jst.Day == 4 && jst.Hour == 5
            && logs.Contains(location.FullName) && chat.All(line => !line.Contains(location.FullName))
            && chat.Any(line => line.Contains("2026-12-04 05:01:00 JST"));
    }
}

public class BatchServiceProxy : DispatchProxy
{
    public Func<MethodInfo, object?[], object?>? Call { get; set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var method = targetMethod!;
        return Call?.Invoke(method, args ?? [])
            ?? (method.ReturnType != typeof(void) && method.ReturnType.IsValueType
                ? Activator.CreateInstance(method.ReturnType) : null);
    }
}
