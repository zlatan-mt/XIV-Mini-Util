using System.Numerics;
using XivMiniUtil.Services.CharaSelect;
using XivMiniUtil.Services.TitleBackground;
using ClientVector3 = FFXIVClientStructs.FFXIV.Common.Math.Vector3;

internal static partial class TestRunner
{
    private static void AddTitleBackgroundSafetyTests(List<LogicTestCase> tests)
    {
        void Test(int order, string name, Func<bool> assertion) => tests.Add(new(order, name, assertion));

        var registry = TitleBackgroundCharacterSelectOverrideCandidateRegistry.All;
        var fru = registry.Single(candidate => candidate.Id == "custom:fru-clear-stage");
        var scene = new TitleBackgroundScene(5, fru, 0);
        var otherMap = GameLobbyType.Title;
        var selection = GameLobbyType.CharaSelect;

        Test(700, "only the three curated backgrounds are selectable", () =>
            registry.Select(c => c.Id).SequenceEqual(new[] { "custom:n4f4", "custom:elpis-flower-field", fru.Id })
            && TitleBackgroundCharacterSelectOverrideCandidateRegistry.TryGet("custom:ultima-thule-elpis", out var elpis)
            && elpis.Id == "custom:elpis-flower-field" && elpis.TerritoryId == 960 && elpis.RequiresSourceBackedLayout
            && TitleBackgroundCharacterSelectOverrideCandidateRegistry.TryGet("custom:n4f4", out var ilMheg)
            && ilMheg.TerritoryId == 816 && ilMheg.LayerFilterKey == 51
            && !TitleBackgroundCharacterSelectOverrideCandidateRegistry.TryGet("custom:unknown", out _));

        Test(701, "scene replacement is pre-login, active-hook, character-select only", () =>
            TitleBackgroundWriteGate.CanReplaceScene(true, true, selection)
            && !TitleBackgroundWriteGate.CanReplaceScene(false, true, selection)
            && !TitleBackgroundWriteGate.CanReplaceScene(true, false, selection)
            && !TitleBackgroundWriteGate.CanReplaceScene(true, true, otherMap));

        Test(702, "writes require a current generation, matching candidate, and ready layout", () =>
            TitleBackgroundWriteGate.CanWrite(true, true, selection, 5, 5, true, true)
            && !TitleBackgroundWriteGate.CanWrite(false, true, selection, 5, 5, true, true)
            && !TitleBackgroundWriteGate.CanWrite(true, false, selection, 5, 5, true, true)
            && !TitleBackgroundWriteGate.CanWrite(true, true, otherMap, 5, 5, true, true)
            && !TitleBackgroundWriteGate.CanWrite(true, true, selection, 0, 0, true, true)
            && !TitleBackgroundWriteGate.CanWrite(true, true, selection, 6, 5, true, true)
            && !TitleBackgroundWriteGate.CanWrite(true, true, selection, 5, 5, false, true)
            && !TitleBackgroundWriteGate.CanWrite(true, true, selection, 5, 5, true, false));

        Test(703, "ready layout requires the live territory and the explicit zero FRU layer", () =>
            TitleBackgroundWriteGate.LayoutMatches(scene, 7, 1238, 0)
            && !TitleBackgroundWriteGate.LayoutMatches(scene, 6, 1238, 0)
            && !TitleBackgroundWriteGate.LayoutMatches(scene, 7, 816, 0)
            && !TitleBackgroundWriteGate.LayoutMatches(scene, 7, 1238, 1));

        Test(704, "FRU anchor only authorizes the exact curated route and coordinates", () =>
            TitleBackgroundCharaSelectStaticAnchorLogic.TryAuthorize(scene, out var anchor) && anchor == new Vector3(100, 0, 100)
            && !TitleBackgroundCharaSelectStaticAnchorLogic.TryAuthorize(scene with { Generation = 0 }, out _)
            && !TitleBackgroundCharaSelectStaticAnchorLogic.TryAuthorize(scene with { Layer = 1 }, out _)
            && !TitleBackgroundCharaSelectStaticAnchorLogic.TryAuthorize(scene with { Candidate = fru with { TerritoryId = 960 } }, out _)
            && !TitleBackgroundCharaSelectStaticAnchorLogic.TryAuthorize(scene with { Candidate = fru with { TerritoryPath = "n4gw" } }, out _)
            && !TitleBackgroundCharaSelectStaticAnchorLogic.TryAuthorize(scene with { Candidate = fru with { Id = "custom:n4f4" } }, out _)
            && !TitleBackgroundCharaSelectStaticAnchorLogic.TryAuthorize(scene with { Candidate = fru with { LayerFilterKeyExplicit = false } }, out _)
            && !TitleBackgroundCharaSelectStaticAnchorLogic.TryAuthorize(scene with { Candidate = fru with { ApprovedStaticAnchor = new(float.NaN, 0, 100) } }, out _));

        Test(705, "FRU applies 13:00 ET and Clear Skies, Elpis keeps Fair Skies", () =>
            TitleBackgroundEnvironmentTimePolicy.ResolveDayTimeSeconds(fru.Id) == 46800
            && TitleBackgroundEnvironmentTimePolicy.ResolveDayTimeSeconds("custom:n4f4") == 43200
            && TitleBackgroundEnvironmentWeatherPolicy.ResolveRequestedWeatherId(fru.Id) == 1
            && TitleBackgroundEnvironmentWeatherPolicy.ResolveRequestedWeatherId("custom:elpis-flower-field") == 2);

        Test(706, "FRU suppression matches fight SharedGroups and preserves scenery", () =>
        {
            var fight = new[] { "sgbg_n4gw_a2_GMC01", "_ice01", "_mag01", "_dst01", "sgvf_w_lvd_b0095", "sgvf_n4gw_b3557" };
            var scenery = new[] { "_flo", "_plt", "_tree", "_enkei", "_a8_", "_lig", "_light" };
            return fight.All(TitleBackgroundCharaSelectSceneObjectSuppressionLogic.ShouldSuppressSharedGroup)
                && scenery.All(token => !TitleBackgroundCharaSelectSceneObjectSuppressionLogic.ShouldSuppressSharedGroup("n4gw_gmc" + token))
                && !TitleBackgroundCharaSelectSceneObjectSuppressionLogic.ShouldSuppressSharedGroup("n4gw_main");
        });

        Test(707, "FRU suppression bounds writes and rearms for a different generation", () =>
        {
            var state = new TitleBackgroundCharaSelectSceneObjectSuppressionRuntimeState();
            state.ArmForGeneration(5, false);
            for (var pass = 0; pass < TitleBackgroundCharaSelectSceneObjectSuppressionRuntimeState.MaxPassesPerGeneration; pass++)
            {
                state.BeginPass();
                state.ObserveMatch();
                if (state.TryConsumeWriteBudget(123) != (pass < 8))
                    return false;
                state.EndPass();
            }

            if (state.StopReason != "budget-exhausted" || state.TotalWriteCalls != 8)
                return false;
            state.ArmForGeneration(5, false);
            if (!state.Completed)
                return false;
            state.ArmForGeneration(6, false);
            return !state.Completed && state.TotalWriteCalls == 0 && state.TryConsumeWriteBudget(123);
        });

        Test(708, "FRU suppression closes on five clean passes or after the no-match grace", () =>
        {
            var state = new TitleBackgroundCharaSelectSceneObjectSuppressionRuntimeState();
            state.ArmForGeneration(5, false);
            for (var pass = 0; pass < 120; pass++)
            {
                if (state.Completed)
                    return false;
                state.BeginPass();
                state.EndPass();
            }

            if (state.StopReason != "no-matched-instances")
                return false;
            state.ArmForGeneration(5, true);
            for (var pass = 0; pass < 6; pass++)
            {
                if (state.Completed)
                    return false;
                state.BeginPass();
                state.ObserveMatch();
                if (pass == 0)
                    state.TryConsumeWriteBudget(1);
                state.EndPass();
            }
            return state.StopReason == "stable";
        });

        Test(709, "placement needs stable finite samples, an unchanged actor identity and generation", () =>
        {
            var state = new TitleBackgroundCharaSelectPlacementRuntimeState();
            var actor = new CharaSelectActorIdentityKey(1, 2, 3, 4);
            var source = CharaSelectIdentityResolveSource.CurrentCharacterMapping;
            var pose = new TitleBackgroundPlacementPose(new(1f, 2f, 3f), 0.25f);
            state.Begin(5, actor, source);
            for (var i = 0; i < 4; i++)
                if (state.Observe(pose)) return false;

            if (state.Observe(pose with { Rotation = float.NaN }) || state.TryConsumeWrite(5, actor, source))
                return false;
            for (var i = 0; i < 5; i++)
                if (state.Observe(pose) != (i == 4)) return false;

            if (state.TryConsumeWrite(6, actor, source) || state.TryConsumeWrite(5, actor with { EntityId = 5 }, source)
                || state.TryConsumeWrite(5, actor, CharaSelectIdentityResolveSource.HoveredCharacter)
                || !state.TryConsumeWrite(5, actor, source))
                return false;

            state.Confirm(pose);
            if (!state.Confirmed || state.LastPlacement != pose || state.TryConsumeWrite(5, actor, source))
                return false;
            state.Begin(6, actor, source);
            return !state.Matches(5, actor, source) && !state.Confirmed && !state.TryConsumeWrite(6, actor, source);
        });

        Test(710, "FRU focus waits for confirmed draw X/Z and preserves the native Y", () =>
        {
            var state = new TitleBackgroundFruFocusState();
            var focus = new ClientVector3(1, 25, -1);
            var placed = new Vector3(100, 0, 100);
            if (state.TrySynchronize(ref focus, placed, placed))
                return false;
            state.Arm();
            if (state.TrySynchronize(ref focus, null, placed) || state.TrySynchronize(ref focus, new(102, 0, 100), placed)
                || state.TrySynchronize(ref focus, new(100, float.NaN, 100), placed))
                return false;
            return state.TrySynchronize(ref focus, new(100, 2, 100), placed)
                && focus.X == 100 && focus.Y == 25 && focus.Z == 100 && !state.Pending;
        });

        Test(711, "FRU focus expires without a confirmed draw", () =>
        {
            var state = new TitleBackgroundFruFocusState();
            state.Arm();
            var focus = new ClientVector3(1, 25, -1);
            var placed = new Vector3(100, 0, 100);
            for (var i = 0; i < TitleBackgroundFruFocusState.AttemptBudget; i++)
                if (state.TrySynchronize(ref focus, null, placed)) return false;
            return !state.Pending && !state.TrySynchronize(ref focus, placed, placed) && focus.X == 1 && focus.Z == -1;
        });

        Test(712, "queue dimming requires a visible dialog and sole ownership of the normal filter", () =>
        {
            var state = new TitleBackgroundLoginWaitBackdropState();
            state.ObserveDialog(41);
            if (!state.CanSuppress(41, true, 1, 0, [0, 41, 0])
                || state.CanSuppress(41, false, 1, 0, [41])
                || state.CanSuppress(42, true, 1, 0, [42])
                || state.CanSuppress(41, true, 2, 0, [41, 42])
                || state.CanSuppress(41, true, 1, 1, [41])
                || state.CanSuppress(41, true, 1, 0, [])
                || state.CanSuppress(41, true, 1, 0, [41, 42])
                || state.CanSuppress(41, true, 1, 0, [41, 41]))
                return false;
            state.ForgetDialog(42);
            if (state.DialogAddonId != 41)
                return false;
            state.ForgetDialog(41);
            return !state.CanSuppress(41, true, 1, 0, [41]);
        });

        Test(713, "login confirmation recognizes a localized prompt and rejects unrelated dialogs", () =>
        {
            var state = new TitleBackgroundLoginWaitBackdropState();
            state.ConfirmationPrompts.Add(new TitleBackgroundLoginConfirmationPrompt("", "でログインしますか？"));
            return !state.TryObserveConfirmation(14, "SelectYesno", "終了しますか？")
                && !state.TryObserveConfirmation(14, "OtherDialog", "テストでログインしますか？")
                && state.TryObserveConfirmation(14, "SelectYesno", "テストでログインしますか？")
                && state.Kind == TitleBackgroundLoginDialogKind.Confirmation
                && state.CanSuppress(14, true, 1, 0, [14]);
        });

        Test(714, "saved camera accepts a finite orbit pose and rejects unbounded or nonfinite fields", () =>
        {
            var pose = new TitleBackgroundCameraPose(0.4f, 0.2f, 3f, 0.7f);
            return pose.IsUsable && !(pose with { Yaw = float.NaN }).IsUsable
                && !(pose with { Pitch = float.PositiveInfinity }).IsUsable
                && !(pose with { Distance = 0 }).IsUsable && !(pose with { Distance = 1001 }).IsUsable
                && !(pose with { FovY = 181 }).IsUsable && !(pose with { FovY = float.NaN }).IsUsable;
        });

        Test(715, "native frame, camera, placement, suppression and dialog paths use the shared write gate", () =>
        {
            var update = ReadTitleMethod("TitleScreenBackgroundService.cs", "private void OnFrameworkUpdate(");
            var preLogin = ReadTitleMethod("TitleScreenBackgroundService.cs", "private bool IsPreLogin(");
            var camera = ReadTitleMethod("TitleScreenBackgroundService.CameraProfiles.cs", "private void MaintainCamera(");
            var capture = ReadTitleMethod("TitleScreenBackgroundService.CameraProfiles.cs", "public bool TryCaptureCharaSelectViewFromCurrentCamera(");
            var placement = ReadTitleMethod("TitleScreenBackgroundService.CharaSelectPlacement.cs", "private void MaintainPlacement(");
            var suppression = ReadTitleMethod("TitleScreenBackgroundService.SceneObjectSuppression.cs", "private void MaintainFruSceneObjectSuppression(");
            var gateIndex = update.IndexOf("!CanWriteScene(scene)", StringComparison.Ordinal);
            return preLogin.Contains("_clientState.IsLoggedIn") && preLogin.Contains("!agent->IsLoggedIn")
                && gateIndex >= 0 && gateIndex < update.IndexOf("TryApplyDayTimeSeconds", StringComparison.Ordinal)
                && camera.Contains("!CanWriteScene(scene)") && capture.Contains("!CanWriteScene(scene)")
                && placement.Contains("!CanWriteScene(scene)") && suppression.Contains("!CanWriteScene(scene)")
                && placement.Contains("TryConsumeWrite") && suppression.Contains("TryAuthorize")
                && ReadTitleFile("TitleScreenBackgroundService.LoginWaitBackdrop.cs").Contains("&& CanWriteScene(scene);");
        });

        Test(716, "native camera replay uses orbit fields and only the FRU curve callback can edit focus", () =>
        {
            var camera = ReadTitleMethod("TitleScreenBackgroundService.CameraProfiles.cs", "private void MaintainCamera(");
            var saved = ReadTitleMethod("TitleScreenBackgroundService.CameraProfiles.cs", "private bool TryGetSavedCameraPose(");
            var focus = ReadTitleMethod("TitleScreenBackgroundService.FruFocus.cs", "private void TrySynchronizeFruFocusAfterCurveOriginal(");
            var callback = ReadTitleMethod("TitleScreenBackgroundService.NativeHooks.cs", "private void SetCameraCurveMidPointDetour(");
            var originalIndex = callback.IndexOf(".OriginalDisposeSafe(", StringComparison.Ordinal);
            return camera.Contains("camera->DirH = pose.Yaw") && camera.Contains("camera->DirV = pose.Pitch")
                && camera.Contains("camera->Distance = pose.Distance") && camera.Contains("camera->FoV = pose.FovY")
                && !camera.Contains("LookAtVector") && !camera.Contains("FixOn") && !camera.Contains("SetPosition")
                && saved.Contains("TitleBackgroundCharaSelectViewCandidateId == candidateId") && saved.Contains("pose.IsUsable")
                && focus.Contains("_placement.Confirmed") && focus.Contains("_placement.Matches")
                && focus.Contains("TryAuthorize") && focus.Contains("!CanWriteScene(scene)") && focus.Contains("actor.DrawReady")
                && originalIndex >= 0 && originalIndex < callback.IndexOf("TrySynchronizeFruFocusAfterCurveOriginal", StringComparison.Ordinal);
        });

        Test(717, "dimming skips only the owned Filter draw and preserves modal state", () =>
        {
            var body = ReadTitleMethod("TitleScreenBackgroundService.LoginWaitBackdrop.cs", "private void OnLoginWaitBackdropDraw(");
            return body.Contains("filter != manager->AddonFilter") && body.Contains("Filter.NumActiveSystemFilters")
                && body.Contains("filter->RequestingAddonIds") && CountOccurrences(body, "PreventOriginal()") == 1
                && !body.Contains("SetVisibility") && !body.Contains("SetAlpha") && !body.Contains("->Close(")
                && !body.Contains("FireCallback") && !body.Contains("RemoveFilter");
        });

        Test(718, "login and disposal reset scene state, unregister events and release all six native hooks", () =>
        {
            var login = ReadTitleMethod("TitleScreenBackgroundService.cs", "private void OnLogin(");
            var dispose = ReadTitleMethod("TitleScreenBackgroundService.cs", "public void Dispose(");
            var teardown = ReadTitleMethod("TitleScreenBackgroundService.cs", "private void StopNativeSession(");
            var reset = ReadTitleMethod("TitleScreenBackgroundService.cs", "private void ResetScene(");
            var hooks = ReadTitleMethod("TitleScreenBackgroundService.NativeHooks.cs", "private void DisposeHooks(");
            var sceneHooks = ReadTitleMethod("TitleScreenBackgroundService.NativeHooks.cs", "private void StopSceneHooks(");
            var lobbyUpdate = ReadTitleMethod("TitleScreenBackgroundService.NativeHooks.cs", "private byte LobbyUpdateDetour(");
            var backdrop = ReadTitleMethod("TitleScreenBackgroundService.LoginWaitBackdrop.cs", "private void DisposeLoginWaitBackdrop(");
            return login.Contains("StopNativeSession()") && dispose.Contains("StopNativeSession()")
                && dispose.Contains("_framework.Update -= OnFrameworkUpdate") && dispose.Contains("_clientState.Login -= OnLogin")
                && dispose.Contains("_clientState.Logout -= OnLogout") && teardown.Contains("SetTitleBackgroundTerritoryResolver(null)")
                && reset.Contains("SelectedCharacterChanged -= OnCharaSelectSelectionChanged")
                && teardown.Contains("ResetScene()") && teardown.Contains("StopSceneHooks()") && teardown.Contains("DisposeHooks()")
                && lobbyUpdate.Contains("map != GameLobbyType.CharaSelect") && lobbyUpdate.Contains("StopSceneHooks()")
                && CountOccurrences(sceneHooks, "DisableHook(") == 3 && sceneHooks.Contains("DisposeLoginWaitBackdrop()")
                && CountOccurrences(hooks, "DisposeHook(ref ") == 6 && hooks.Contains("_hooksReady = false")
                && backdrop.Contains("UnregisterBackdropListener") && backdrop.Contains("SetLoginWaitDialogObserver(null)");
        });

        Test(719, "native hooks require an existing curated scene file", () =>
        {
            var start = ReadTitleMethod("TitleScreenBackgroundService.cs", "private void StartNativeSession(");
            var registerScene = ReadTitleMethod("TitleScreenBackgroundService.NativeHooks.cs", "private void TryRegisterScene(");
            var fileCheck = start.IndexOf("!_dataManager.FileExists", StringComparison.Ordinal);
            return TitleBackgroundPathHelper.BuildLvbPath(fru.TerritoryPath) == "bg/ex3/01_nvt_n4/goe/n4gw/level/n4gw.lvb"
                && fileCheck >= 0 && fileCheck < start.IndexOf("InitializeHooks()", StringComparison.Ordinal)
                && start.Contains("SetTitleBackgroundTerritoryResolver(ResolveCharacterTerritory)")
                && registerScene.Contains("SelectedCharacterChanged += OnCharaSelectSelectionChanged");
        });

        Test(720, "Elpis verifies the source layout and matches the captured zero layer exactly", () =>
        {
            var elpis = registry.Single(candidate => candidate.RequiresSourceBackedLayout);
            var elpisScene = new TitleBackgroundScene(6, elpis, 0);
            var capture = ReadTitleMethod("TitleScreenBackgroundService.SourceLayout.cs", "private void CaptureElpisLayout(");
            var layer = ReadTitleMethod("TitleScreenBackgroundService.SourceLayout.cs", "private bool TryResolveLayer(");
            return TitleBackgroundWriteGate.LayoutMatches(elpisScene, 7, 960, 0)
                && !TitleBackgroundWriteGate.LayoutMatches(elpisScene, 7, 960, 1)
                && capture.Contains("layout->TerritoryTypeId != candidate.TerritoryId") && capture.Contains("row.Bg.ToString()")
                && !capture.Contains("PlacementPosition") && layer.Contains("HasSavedSourceLayout(candidate)");
        });

        Test(722, "disabled title background update exits before reading native lobby state", () =>
        {
            var type = typeof(TitleScreenBackgroundService);
            var service = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            type.GetMethod("OnFrameworkUpdate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(service, [null]);
            return true;
        });

        Test(723, "camera replay runs only after the original game callbacks", () =>
        {
            var update = ReadTitleMethod("TitleScreenBackgroundService.cs", "private void OnFrameworkUpdate(");
            var cameraHooks = new[]
            {
                "private void SetCameraCurveMidPointDetour(",
                "private void CalculateCameraCurveLowAndHighPointDetour(",
                "private void LobbySceneLoadedDetour(",
            };
            return !update.Contains("MaintainCamera") && cameraHooks.All(signature =>
            {
                var body = ReadTitleMethod("TitleScreenBackgroundService.NativeHooks.cs", signature);
                var original = body.IndexOf(".OriginalDisposeSafe(", StringComparison.Ordinal);
                return original >= 0 && original < body.IndexOf("TryMaintainCameraFromHook(", StringComparison.Ordinal);
            });
        });

        Test(724, "resetting saved framing preserves the active background, Elpis layout and placement", () =>
        {
            var type = typeof(TitleScreenBackgroundService);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var service = (TitleScreenBackgroundService)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            var elpis = registry.Single(candidate => candidate.RequiresSourceBackedLayout);
            var config = new XivMiniUtil.Configuration
            {
                TitleBackgroundOverrideEnabled = true,
                TitleBackgroundCharacterSelectOverrideCandidateId = elpis.Id,
                TitleBackgroundEnvironmentNoonEnabled = false,
                TitleBackgroundCharaSelectPlacementEnabled = true,
                TitleBackgroundCharaSelectPlacementCandidateId = elpis.Id,
                TitleBackgroundCharaSelectPlacementPositionCaptured = true,
                TitleBackgroundCharaSelectPlacementPositionX = 25f,
                TitleBackgroundElpisLayoutVerified = true,
                TitleBackgroundTerritoryPath = elpis.TerritoryPath,
                TitleBackgroundTerritoryTypeId = elpis.TerritoryId,
                TitleBackgroundLayoutTerritoryTypeId = elpis.TerritoryId,
                TitleBackgroundLayoutLayerFilterKey = 3,
                TitleBackgroundCharaSelectViewEnabled = true,
                TitleBackgroundCharaSelectViewCandidateId = elpis.Id,
                TitleBackgroundCharaSelectViewPoseCaptured = true,
                TitleBackgroundCharaSelectViewDistance = 2.7f,
                TitleBackgroundCharaSelectFacingCalibrationCaptured = true,
                TitleBackgroundCharaSelectFacingCalibrationCandidateId = elpis.Id,
                TitleBackgroundCharaSelectFacingCalibrationOffset = 0.5f,
            };
            type.GetField("_configuration", flags)!.SetValue(service, config);
            type.GetField("_devDiagnostics", flags)!.SetValue(service, new XivMiniUtil.Services.Common.DevDiagnosticsService(config));
            type.GetField("_scene", flags)!.SetValue(service, new TitleBackgroundScene(1, elpis, 3));
            type.GetField("_cameraReplay", flags)!.SetValue(service, new TitleBackgroundCameraReplay());
            service.ResetSavedCharaSelectView();
            return !service.HasSavedCharaSelectView()
                && config.TitleBackgroundCharaSelectViewCandidateId == string.Empty && config.TitleBackgroundCharaSelectViewDistance == 0
                && config.TitleBackgroundCharaSelectFacingCalibrationCandidateId == string.Empty
                && config.TitleBackgroundCharaSelectFacingCalibrationOffset == 0
                && config.TitleBackgroundOverrideEnabled && config.TitleBackgroundCharacterSelectOverrideCandidateId == elpis.Id
                && !config.TitleBackgroundEnvironmentNoonEnabled
                && config.TitleBackgroundCharaSelectPlacementEnabled && config.TitleBackgroundCharaSelectPlacementPositionCaptured
                && config.TitleBackgroundCharaSelectPlacementCandidateId == elpis.Id && config.TitleBackgroundCharaSelectPlacementPositionX == 25f
                && config.TitleBackgroundElpisLayoutVerified && config.TitleBackgroundTerritoryPath == elpis.TerritoryPath
                && config.TitleBackgroundTerritoryTypeId == elpis.TerritoryId && config.TitleBackgroundLayoutTerritoryTypeId == elpis.TerritoryId
                && config.TitleBackgroundLayoutLayerFilterKey == 3
                && (bool)type.GetField("_reloadRequested", flags)!.GetValue(service)!;
        });
    }

    private static string ReadTitleFile(string name)
        => File.ReadAllText(Path.Combine(FindRepositoryRoot(), "projects", "XIV-Mini-Util", "Services", "TitleBackground", name));

    private static string ReadTitleMethod(string name, string signature) => ExtractMethodBody(ReadTitleFile(name), signature);
}
