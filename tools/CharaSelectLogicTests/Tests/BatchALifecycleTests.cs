using System.Diagnostics;
using System.Numerics;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using XivMiniUtil;
using XivMiniUtil.Services.CharaSelect;
using XivMiniUtil.Services.TitleBackground;

internal static partial class TestRunner
{
    private static unsafe ISigScanner CreateScanner(nint map, Dictionary<string, int>? offsets = null)
    {
        var module = Process.GetCurrentProcess().MainModule!;
        const long textOffset = 256;
        var addresses = offsets ?? new Dictionary<string, int>
        {
            [TitleBackgroundKnownSignatures.CreateScene] = 2,
            [TitleBackgroundKnownSignatures.LobbyUpdate] = 4,
            [TitleBackgroundKnownSignatures.LoadLobbyScene] = 6,
            [TitleBackgroundKnownSignatures.SetCameraCurveMidPoint] = 8,
            [TitleBackgroundKnownSignatures.CalculateCameraCurveLowAndHighPoint] = 10,
        };
        return BatchService<ISigScanner>((method, args) =>
        {
            switch (method.Name)
            {
                case "get_Module": return module;
                case "get_TextSectionOffset": return textOffset;
                case "get_TextSectionSize": return 32;
                case "get_DataSectionOffset": return (long)(map - module.BaseAddress);
                case "get_DataSectionSize": return sizeof(short);
                case "TryScanText":
                    var found = addresses.TryGetValue((string)args[0]!, out var offset);
                    args[1] = module.BaseAddress + (nint)(textOffset + offset);
                    return found;
                case "TryGetStaticAddressFromSig":
                    args[1] = map;
                    return Equals(args[0], TitleBackgroundKnownSignatures.LobbyCurrentMap);
                default: return null;
            }
        });
    }

    private static bool DuplicateAddresses()
    {
        var baseAddress = Process.GetCurrentProcess().MainModule!.BaseAddress;
        var offsets = new Dictionary<string, int>
        {
            [TitleBackgroundKnownSignatures.CreateScene] = 2,
            [TitleBackgroundKnownSignatures.LobbyUpdate] = 4,
            [TitleBackgroundKnownSignatures.LoadLobbyScene] = 6,
        };
        var resolver = new TitleBackgroundAddressResolver();
        var map = baseAddress + 512;
        if (!resolver.Resolve(CreateScanner(map, offsets)) || resolver.Resolve(CreateScanner(baseAddress + 258, offsets)))
            return false;
        offsets[TitleBackgroundKnownSignatures.SetCameraCurveMidPoint] = 6;
        if (resolver.Resolve(CreateScanner(map, offsets)) || !resolver.LastError.Contains("Duplicate"))
            return false;
        offsets.Remove(TitleBackgroundKnownSignatures.SetCameraCurveMidPoint);
        offsets[TitleBackgroundKnownSignatures.LobbyUpdate] = 2;
        return !resolver.Resolve(CreateScanner(map, offsets));
    }

    private static unsafe bool RunTitleHookCycles(bool preLoginFirst)
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        BatchSet(env.Title, "_sigScanner", CreateScanner((nint)native.Map));
        env.Config.TitleBackgroundOverrideEnabled = true;
        env.LoggedIn = true;
        var records = new List<(nint Address, BatchHookState Hook)>();
        env.Interop.Register = (address, detour) =>
        {
            var state = new BatchHookState(detour);
            records.Add((address, state));
            return state;
        };
        env.Title.ReloadNativeIntegration();

        for (var cycle = 1; cycle <= 2; cycle++)
        {
            if (preLoginFirst)
            {
                env.LoggedIn = false;
                BatchInvoke(env.Title, "OnFrameworkUpdate", env.Framework);
            }
            BatchInvoke(env.Title, "OnLogout", 0, 0);
            env.LoggedIn = false;
            BatchInvoke(env.Title, "OnFrameworkUpdate", env.Framework);

            if (records.Count != cycle * 5 || records.Count(record => record.Hook.Enabled) != 3
                || BatchGet<bool>(env.Title, "_waitingForPreLogin"))
                return false;

            BatchInvoke(env.Title, "StartNativeSession");
            BatchInvoke(env.Title, "WaitForPreLogin");
            BatchInvoke(env.Title, "InitializeHooks");
            BatchInvoke(env.Title, "OnFrameworkUpdate", env.Framework);
            if (records.Count != cycle * 5 || records.Count(record => record.Hook.Enabled) != 3
                || records.Where(record => record.Hook.DisposalCalls == 0).GroupBy(record => record.Address).Any(group => group.Count() > 1))
                return false;

            env.LoggedIn = true;
            BatchInvoke(env.Title, "OnLogin");
            if (records.Any(record => record.Hook.Enabled || record.Hook.DisposalCalls != 1))
                return false;
        }
        return true;
    }

    private static unsafe bool TitleDetourErrors()
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        PrepareScene(env, native);
        var scene = CurrentBatchScene(env);
        BatchSet(env.Title, "_scene", scene);
        env.Config.TitleBackgroundCharaSelectViewEnabled = true;
        env.Config.TitleBackgroundCharaSelectViewPoseCaptured = true;
        env.Config.TitleBackgroundCharaSelectViewCandidateId = scene.Candidate.Id;
        env.Config.TitleBackgroundCharaSelectViewDistance = 2f;
        env.ReadLogin = () => throw new InvalidOperationException("cannot read login state");
        var calls = 0;
        BatchSet(env.Title, "_createSceneHook", new BatchHookState(
            (CreateSceneDelegate)((_, id, _, _, _, _, _) => { calls++; return (int)id; })).Create<CreateSceneDelegate>());
        BatchSet(env.Title, "_updateLobbyHook", new BatchHookState(
            (LobbyUpdateDelegate)((_, _) => { calls++; return 23; })).Create<LobbyUpdateDelegate>());
        BatchSet(env.Title, "_loadSceneHook", new BatchHookState(
            (LoadLobbySceneDelegate)(_ => { calls++; throw new InvalidOperationException("load failed"); }))
            .Create<LoadLobbySceneDelegate>());
        BatchSet(env.Title, "_sceneReadyHook", new BatchHookState(
            (LobbySceneLoadedDelegate)(_ => calls++)).Create<LobbySceneLoadedDelegate>());
        BatchSet(env.Title, "_midPointHook", new BatchHookState(
            (SetCameraCurveMidPointDelegate)((_, _) => calls++)).Create<SetCameraCurveMidPointDelegate>());
        BatchSet(env.Title, "_curveHook", new BatchHookState(
            (CalculateCameraCurveLowAndHighPointDelegate)((_, _) => calls++)).Create<CalculateCameraCurveLowAndHighPointDelegate>());

        var create = BatchDetour<CreateSceneDelegate>(env.Title, "CreateSceneDetour");
        var update = BatchDetour<LobbyUpdateDelegate>(env.Title, "LobbyUpdateDetour");
        var load = BatchDetour<LoadLobbySceneDelegate>(env.Title, "LoadLobbySceneDetour");
        var ready = BatchDetour<LobbySceneLoadedDelegate>(env.Title, "LobbySceneLoadedDetour");
        var midpoint = BatchDetour<SetCameraCurveMidPointDelegate>(env.Title, "SetCameraCurveMidPointDetour");
        var curve = BatchDetour<CalculateCameraCurveLowAndHighPointDelegate>(env.Title, "CalculateCameraCurveLowAndHighPointDetour");
        if (create(null, 17, 0, 0, 0, 0, 0) != 17 || calls != 1 || update(GameLobbyType.Title, 0) != 23 || calls != 2)
            return false;
        BatchInvoke(env.Title, "ArmCamera", scene);
        ready(0);
        var replay = BatchGet<TitleBackgroundCameraReplay>(env.Title, "_cameraReplay");
        replay.Reset();
        midpoint((nint)native.Camera, 0);
        replay.Reset();
        curve((nint)native.Camera, 0);
        load(GameLobbyType.CharaSelect);
        return calls == 6 && env.Warnings.Any(warning => warning.Contains("load-lobby-scene-original"))
            && env.Warnings.Any(warning => warning.Contains("create-scene-prepare"))
            && env.Warnings.Any(warning => warning.Contains("lobby-update-prepare"))
            && env.Warnings.Count(warning => warning.Contains("camera-replay")) >= 2;
    }

    private static bool TitleHookDisposal()
    {
        using var env = new BatchEnvironment();
        var record = new BatchHookState((LoadLobbySceneDelegate)(_ => { })) { FailDispose = true };
        var hook = record.Create<LoadLobbySceneDelegate>();
        hook.Enable();
        BatchSet(env.Title, "_loadSceneHook", hook);
        var creationCalls = 0;
        env.ScanCall = (_, _) => { creationCalls++; throw new InvalidOperationException(); };
        BatchInvoke(env.Title, "StopNativeSession");
        BatchInvoke(env.Title, "InitializeHooks");
        var retained = ReferenceEquals(BatchGet<Hook<LoadLobbySceneDelegate>?>(env.Title, "_loadSceneHook"), hook)
            && hook.IsEnabled && !hook.IsDisposed && creationCalls == 0;
        record.FailDispose = false;
        BatchInvoke(env.Title, "StopNativeSession");
        return retained && hook.IsDisposed && record.DisposalCalls == 2
            && BatchGet<Hook<LoadLobbySceneDelegate>?>(env.Title, "_loadSceneHook") == null;
    }

    private static unsafe bool TitleHookDisposalRetry()
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        BatchSet(env.Title, "_sigScanner", CreateScanner((nint)native.Map));
        env.Config.TitleBackgroundOverrideEnabled = true;
        var hooks = new List<BatchHookState>();
        env.Interop.Register = (_, detour) =>
        {
            var hook = new BatchHookState(detour);
            hooks.Add(hook);
            return hook;
        };
        env.Title.ReloadNativeIntegration();
        var load = hooks[2];
        load.FailDispose = true;
        env.LoggedIn = true;
        BatchInvoke(env.Title, "OnLogin");
        if (load.DisposalCalls != 1 || !load.Enabled || !BatchGet<bool>(env.Title, "_waitingForPreLogin"))
            return false;

        env.LoggedIn = false;
        native.CurrentLobby = null;
        BatchInvoke(env.Title, "OnLogout", 0, 0);
        BatchInvoke(env.Title, "OnFrameworkUpdate", env.Framework);
        if (load.DisposalCalls != 1 || hooks.Count != 5) return false;

        load.FailDispose = false;
        native.CurrentLobby = native.Lobby;
        BatchInvoke(env.Title, "OnFrameworkUpdate", env.Framework);
        return load.DisposalCalls == 2 && !load.Enabled && hooks.Count == 10
            && hooks.Count(hook => hook.Enabled) == 3 && BatchGet<bool>(env.Title, "_hooksReady")
            && !BatchGet<bool>(env.Title, "_waitingForPreLogin");
    }

    private static bool TitleDisposal()
    {
        using var env = new BatchEnvironment();
        var hook = new BatchHookState((LobbyUpdateDelegate)((_, _) => 1)).Create<LobbyUpdateDelegate>();
        BatchSet(env.Title, "_updateLobbyHook", hook);
        BatchSet(env.Title, "_hooksReady", true);
        BatchSet(env.Title, "_scene", CurrentBatchScene(env));
        env.ReadLogin = () => throw new InvalidOperationException("reset map failed");
        env.Title.Dispose();
        return env.FrameSubscriptions == 1 && env.LoginSubscriptions == 0 && env.LogoutSubscriptions == 1
            && BatchGet<bool>(env.Title, "_disposed") && hook.IsDisposed
            && BatchGet<TitleBackgroundScene?>(env.Title, "_scene") == null;
    }

    private static bool TitleConstructorCleanup()
    {
        using var env = new BatchEnvironment();
        if (env.Data.SheetReads != 0) return false;
        env.Config.TitleBackgroundOverrideEnabled = true;
        env.ReadLogin = () => throw new InvalidOperationException("setup failed");
        var threw = Throws<InvalidOperationException>(() => env.CreateTitle());
        var unwound = env.FrameSubscriptions == 2 && env.LoginSubscriptions == 1 && env.LogoutSubscriptions == 2;
        BatchInvoke(env.Title, "LoadLoginConfirmationPrompts", (ushort)1);
        BatchInvoke(env.Title, "LoadLoginConfirmationPrompts", (ushort)1);
        return threw && unwound && env.Data.SheetReads == 1
            && BatchGet<TitleBackgroundLoginWaitBackdropState>(env.Title, "_loginWaitBackdrop").ConfirmationPrompts.Count == 0;
    }

    private static unsafe bool MissingLobbyPauses()
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        var scene = CurrentBatchScene(env);
        BatchSet(env.Title, "_hooksReady", true);
        BatchSet(env.Title, "_scene", scene);
        var backdrop = BatchGet<TitleBackgroundLoginWaitBackdropState>(env.Title, "_loginWaitBackdrop");
        backdrop.ObserveDialog(7);
        native.CurrentLobby = null;
        BatchInvoke(env.Title, "OnFrameworkUpdate", env.Framework);
        var retained = BatchGet<bool>(env.Title, "_hooksReady")
            && BatchGet<TitleBackgroundScene?>(env.Title, "_scene") == scene && backdrop.DialogAddonId == 7;
        env.LoggedIn = true;
        BatchInvoke(env.Title, "OnFrameworkUpdate", env.Framework);
        return retained && !BatchGet<bool>(env.Title, "_hooksReady")
            && BatchGet<TitleBackgroundScene?>(env.Title, "_scene") == null && backdrop.DialogAddonId == 0
            && TitleBackgroundSessionLifecycle.GetPresence(false, true, true) == TitleBackgroundLobbyPresence.LoggedIn;
    }

    private static unsafe void PrepareScene(BatchEnvironment env, BatchNative native)
    {
        var resolver = BatchGet<TitleBackgroundAddressResolver>(env.Title, "_addressResolver");
        if (!resolver.Resolve(CreateScanner((nint)native.Map)))
            throw new InvalidOperationException(resolver.LastError);
        BatchSet(env.Title, "_hooksReady", true);
        env.Config.TitleBackgroundOverrideEnabled = true;
    }

    private static TitleBackgroundScene CurrentBatchScene(BatchEnvironment env)
    {
        TitleBackgroundCharacterSelectOverrideCandidateRegistry.TryGet(env.Config.TitleBackgroundCharacterSelectOverrideCandidateId, out var candidate);
        return new TitleBackgroundScene(BatchGet<TitleBackgroundLobbyTransition>(env.Title, "_transition").Generation,
            candidate, candidate.LayerFilterKey);
    }

    private static unsafe bool PendingLobbyTarget()
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        PrepareScene(env, native);
        *native.Map = GameLobbyType.None;
        var load = BatchDetour<LoadLobbySceneDelegate>(env.Title, "LoadLobbySceneDetour");
        var create = BatchDetour<CreateSceneDelegate>(env.Title, "CreateSceneDetour");
        var update = BatchDetour<LobbyUpdateDelegate>(env.Title, "LobbyUpdateDetour");
        BatchSet(env.Title, "_loadSceneHook", new BatchHookState((LoadLobbySceneDelegate)(map =>
        {
            if (map == GameLobbyType.Title)
            {
                load(GameLobbyType.CharaSelect);
                update(GameLobbyType.Title, 0);
            }
        })).Create<LoadLobbySceneDelegate>());
        BatchSet(env.Title, "_createSceneHook", new BatchHookState(
            (CreateSceneDelegate)((_, id, _, _, _, _, _) => (int)id)).Create<CreateSceneDelegate>());
        load(GameLobbyType.Title);
        var pending = BatchGet<TitleBackgroundLobbyTransition>(env.Title, "_transition");
        if (pending.LoadInProgress || pending.Resolve(GameLobbyType.Title) != GameLobbyType.CharaSelect)
            return false;
        var id = CurrentBatchScene(env).Candidate.TerritoryId;
        if (create(null, 42, 0, 0, 0, 0, 0) != id || pending.HasTarget)
            return false;

        BatchInvoke(env.Title, "ResetScene", false);
        update(GameLobbyType.CharaSelect, 0);
        if (pending.Resolve(GameLobbyType.Title) != GameLobbyType.CharaSelect
            || create(null, 42, 0, 0, 0, 0, 0) != id || pending.HasTarget)
            return false;

        var state = new TitleBackgroundLobbyTransition();
        state.BeginLoad(GameLobbyType.CharaSelect);
        state.Reset(preserveTransition: true);
        state.Consume(state.Generation);
        var held = state.LoadInProgress;
        state.EndLoad();
        return held && !state.LoadInProgress && !state.HasTarget;
    }

    private static unsafe bool ExitingCharacterSelect(bool lobbyUnavailable = false)
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        PrepareScene(env, native);
        *native.Map = GameLobbyType.CharaSelect;
        var before = (ushort)BatchInvoke(env.Title, "ResolveCharacterTerritory")!;
        var load = BatchDetour<LoadLobbySceneDelegate>(env.Title, "LoadLobbySceneDetour");
        load(GameLobbyType.CharaSelect);
        if (lobbyUnavailable) native.CurrentLobby = null;
        load(GameLobbyType.Title);
        native.CurrentLobby = native.Lobby;
        var after = (ushort)BatchInvoke(env.Title, "ResolveCharacterTerritory")!;
        var seen = 0u;
        BatchSet(env.Title, "_createSceneHook", new BatchHookState(
            (CreateSceneDelegate)((_, id, _, _, _, _, _) => { seen = id; return 23; })).Create<CreateSceneDelegate>());
        var result = BatchDetour<CreateSceneDelegate>(env.Title, "CreateSceneDetour")(null, 42, 0, 0, 0, 0, 0);
        return before != 0 && after == 0 && seen == 42 && result == 23
            && BatchGet<TitleBackgroundScene?>(env.Title, "_scene") == null;
    }

    private static bool LoginConfirmationPromptLoadRetry()
    {
        var backdrop = new TitleBackgroundLoginWaitBackdropState();
        var prompt = new TitleBackgroundLoginConfirmationPrompt("", "でログインしますか？");
        var failed = Throws<InvalidOperationException>(() => backdrop.LoadConfirmationPrompts(1, prompts =>
        {
            prompts.Add(prompt);
            throw new InvalidOperationException("sheet unavailable");
        }));
        if (!failed || backdrop.ConfirmationPrompts.Count != 0) return false;

        backdrop.ForgetDialog(1);
        backdrop.LoadConfirmationPrompts(1, prompts => prompts.Add(prompt));
        backdrop.LoadConfirmationPrompts(2, _ => throw new InvalidOperationException("already loaded"));
        return backdrop.ConfirmationPrompts.Count == 1
            && backdrop.TryObserveConfirmation(1, "SelectYesno", "キャラAでログインしますか？");
    }

    private static unsafe bool LoginWaitObserverHookErrors()
    {
        using var env = new BatchEnvironment();
        var state = new BatchHookState((AgentLobby.Delegates.OpenLoginWaitDialog)((_, _) => { })) { FailEnable = true };
        BatchSet(env.Chara, "_openLoginWaitDialogHook", state.Create<AgentLobby.Delegates.OpenLoginWaitDialog>());
        Action<uint> observer = _ => { };
        if (env.Chara.SetLoginWaitDialogObserver(observer)
            || BatchGet<Action<uint>?>(env.Chara, "_loginWaitDialogObserver") != null)
            return false;
        state.FailEnable = false;
        if (!env.Chara.SetLoginWaitDialogObserver(observer) || !state.Enabled) return false;
        state.FailDisable = true;
        if (env.Chara.SetLoginWaitDialogObserver(null)
            || BatchGet<Action<uint>?>(env.Chara, "_loginWaitDialogObserver") != null)
            return false;
        state.FailDisable = false;
        return env.Chara.SetLoginWaitDialogObserver(null) && !state.Enabled
            && env.Warnings.Count(warning => warning.Contains("Failed to toggle CharaSelect hook")) == 2;
    }

    private static unsafe bool StaleSceneRegistration()
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        PrepareScene(env, native);
        *native.Map = GameLobbyType.CharaSelect;
        var load = BatchDetour<LoadLobbySceneDelegate>(env.Title, "LoadLobbySceneDetour");
        var create = BatchDetour<CreateSceneDelegate>(env.Title, "CreateSceneDetour");
        var supersede = true;
        BatchSet(env.Title, "_createSceneHook", new BatchHookState(
            (CreateSceneDelegate)((_, id, _, _, _, _, _) =>
            {
                if (supersede) load(GameLobbyType.CharaSelect);
                return (int)id;
            })).Create<CreateSceneDelegate>());
        var expected = CurrentBatchScene(env).Candidate.TerritoryId;
        var result = create(null, 42, 0, 0, 0, 0, 0);
        if (result != expected || BatchGet<TitleBackgroundScene?>(env.Title, "_scene").HasValue
            || BatchGet<Action?>(env.Chara, "_selectedCharacterChanged") != null)
            return false;
        supersede = false;
        result = create(null, 42, 0, 0, 0, 0, 0);
        return result == expected && BatchGet<TitleBackgroundScene?>(env.Title, "_scene").HasValue;
    }

    private static unsafe bool PartialSceneRegistration()
    {
        using var native = new BatchNative();
        foreach (var failure in Enumerable.Range(0, 8))
        {
            using var env = new BatchEnvironment();
            PrepareScene(env, native);
            var scene = CurrentBatchScene(env);
            var ready = new BatchHookState((LobbySceneLoadedDelegate)(_ => { })) { FailEnable = failure == 0 };
            var mid = new BatchHookState((SetCameraCurveMidPointDelegate)((_, _) => { })) { FailEnable = failure == 1 };
            var curve = new BatchHookState((CalculateCameraCurveLowAndHighPointDelegate)((_, _) => { })) { FailEnable = failure == 2 };
            var dialog = new BatchHookState((AgentLobby.Delegates.OpenLoginWaitDialog)((_, _) => { })) { FailEnable = failure == 7 };
            BatchSet(env.Title, "_sceneReadyHook", ready.Create<LobbySceneLoadedDelegate>());
            BatchSet(env.Title, "_midPointHook", mid.Create<SetCameraCurveMidPointDelegate>());
            BatchSet(env.Title, "_curveHook", curve.Create<CalculateCameraCurveLowAndHighPointDelegate>());
            BatchSet(env.Chara, "_openLoginWaitDialogHook", dialog.Create<AgentLobby.Delegates.OpenLoginWaitDialog>());
            var registered = new HashSet<AddonEvent>();
            var attempt = 3;
            env.AddonCall = (method, args) =>
            {
                if (method.Name == "RegisterListener")
                {
                    if (attempt++ == failure) throw new InvalidOperationException("addon registration failed");
                    registered.Add((AddonEvent)args[0]!);
                }
                if (method.Name == "UnregisterListener") registered.Remove((AddonEvent)args[0]!);
                return null;
            };
            BatchInvoke(env.Title, "TryRegisterScene", scene);
            if (BatchGet<TitleBackgroundScene?>(env.Title, "_scene") != null
                || BatchGet<Action?>(env.Chara, "_selectedCharacterChanged") != null
                || BatchGet<Action<uint>?>(env.Chara, "_loginWaitDialogObserver") != null
                || new[] { ready, mid, curve, dialog }.Any(state => state.Enabled) || registered.Count != 0)
                return false;
        }
        return true;
    }

    private static unsafe bool BackdropUnregisterRetry()
    {
        using var env = new BatchEnvironment();
        var observerHook = new BatchHookState((AgentLobby.Delegates.OpenLoginWaitDialog)((_, _) => { }));
        BatchSet(env.Chara, "_openLoginWaitDialogHook", observerHook.Create<AgentLobby.Delegates.OpenLoginWaitDialog>());
        var listeners = new Dictionary<AddonEvent, int>();
        var fail = true;
        env.AddonCall = (method, args) =>
        {
            var evt = (AddonEvent)args[0]!;
            if (method.Name == "RegisterListener") listeners[evt] = listeners.GetValueOrDefault(evt) + 1;
            if (method.Name == "UnregisterListener")
            {
                if (fail && evt == AddonEvent.PreDraw) throw new InvalidOperationException("unregister failed");
                listeners[evt]--;
            }
            return null;
        };
        BatchInvoke(env.Title, "RegisterLoginWaitBackdrop");
        observerHook.FailDisable = true;
        BatchInvoke(env.Title, "DisposeLoginWaitBackdrop");
        var remaining = BatchGet<HashSet<AddonEvent>>(env.Title, "_backdropListeners").SetEquals([AddonEvent.PreDraw])
            && BatchGet<bool>(env.Title, "_queueObserverRegistered") && observerHook.Enabled;
        BatchInvoke(env.Title, "RegisterLoginWaitBackdrop");
        var single = listeners.Count == 4 && listeners.Values.All(count => count == 1);
        fail = observerHook.FailDisable = false;
        env.Title.Dispose();
        return remaining && single && listeners.Values.All(count => count == 0) && !observerHook.Enabled
            && !BatchGet<bool>(env.Title, "_queueObserverRegistered");
    }

    private static unsafe bool BackdropBeforeLayout()
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        PrepareScene(env, native);
        *native.Map = GameLobbyType.CharaSelect;
        BatchGet<TitleBackgroundLobbyTransition>(env.Title, "_transition").Reset();
        var scene = CurrentBatchScene(env);
        BatchSet(env.Title, "_scene", scene);
        native.Layout->InitState = 6;
        native.Layout->TerritoryTypeId = scene.Candidate.TerritoryId;
        native.Layout->LayerFilterKey = scene.Layer;
        BatchInvoke(env.Title, "OnLoginWaitDialogOpened", 42u);
        var state = BatchGet<TitleBackgroundLoginWaitBackdropState>(env.Title, "_loginWaitBackdrop");
        if ((bool)BatchInvoke(env.Title, "CanRemoveLoginWaitBackdrop")! || !state.IsObservedQueue(42))
            return false;
        native.Layout->InitState = 7;
        if (!(bool)BatchInvoke(env.Title, "CanRemoveLoginWaitBackdrop")! || !state.CanSuppress(42, true, 1, 0, [42]))
            return false;
        BatchInvoke(env.Title, "ResetScene", false);
        return !state.IsObservedQueue(42) && !(bool)BatchInvoke(env.Title, "CanRemoveLoginWaitBackdrop")!;
    }

    private static bool LastSceneDiagnostics()
    {
        using var env = new BatchEnvironment();
        env.Config.DevModeEnabled = true;
        BatchGet<TitleBackgroundLobbyTransition>(env.Title, "_transition").Reset();
        var scene = CurrentBatchScene(env);
        BatchSet(env.Title, "_scene", scene);
        BatchGet<TitleBackgroundCharaSelectPlacementRuntimeState>(env.Title, "_placement").Confirm(
            new TitleBackgroundPlacementPose(Vector3.Zero, 0));
        BatchGet<TitleBackgroundLoginWaitBackdropState>(env.Title, "_loginWaitBackdrop").MarkSuppressed();
        var suppression = BatchGet<TitleBackgroundCharaSelectSceneObjectSuppressionRuntimeState>(env.Title, "_charaSelectSceneObjectSuppression");
        suppression.ArmForGeneration(scene.Generation, rearm: false);
        for (var pass = 0; pass < TitleBackgroundCharaSelectSceneObjectSuppressionRuntimeState.StableStreakTarget; pass++)
        {
            suppression.BeginPass();
            suppression.ObserveMatch();
            suppression.EndPass();
        }
        BatchInvoke(env.Title, "OnLogin");
        var state = env.Title.GetDevState().ToDictionary(item => item.Key, item => item.Value);
        return state["TitleBackground.Generation"] == scene.Generation.ToString()
            && state["TitleBackground.PlacementConfirmed"] == "True"
            && state["TitleBackground.FruSuppression"] == "stable"
            && state["TitleBackground.LoginBackdropSuppressed"] == "True";
    }

    private static unsafe TitleBackgroundScene ActivateBatchScene(BatchEnvironment env, BatchNative native, uint? layer = null)
    {
        PrepareScene(env, native);
        *native.Map = GameLobbyType.CharaSelect;
        BatchGet<TitleBackgroundLobbyTransition>(env.Title, "_transition").Reset();
        var scene = CurrentBatchScene(env);
        if (layer is { } key)
            scene = scene with { Layer = key };
        BatchSet(env.Title, "_scene", scene);
        native.Layout->InitState = 7;
        native.Layout->TerritoryTypeId = scene.Candidate.TerritoryId;
        native.Layout->LayerFilterKey = scene.Layer;
        native.Select(1);
        return scene;
    }

    private static unsafe bool PlacementNativeWriteBounds()
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        const uint layer = 6;
        var config = env.Config;
        config.TitleBackgroundCharacterSelectOverrideCandidateId = Elpis.Id;
        config.TitleBackgroundTerritoryPath = Elpis.TerritoryPath;
        config.TitleBackgroundTerritoryTypeId = config.TitleBackgroundLayoutTerritoryTypeId = Elpis.TerritoryId;
        config.TitleBackgroundLayoutLayerFilterKey = layer;
        config.TitleBackgroundElpisLayoutVerified = true;
        config.TitleBackgroundCharaSelectPlacementEnabled = config.TitleBackgroundCharaSelectPlacementPositionCaptured = true;
        config.TitleBackgroundCharaSelectActivePlacementCandidateId = config.TitleBackgroundCharaSelectPlacementCandidateId = Elpis.Id;
        var scene = ActivateBatchScene(env, native, layer);

        void ObservePlacement()
        {
            for (var frame = 0; frame < 8; frame++)
                BatchInvoke(env.Title, "MaintainPlacement", scene);
        }

        config.TitleBackgroundCharaSelectPlacementPositionX = 100001f;
        ObservePlacement();
        if (native.PositionWrites != 0)
            return false;

        config.TitleBackgroundCharaSelectPlacementPositionX = 100000f;
        config.TitleBackgroundCharaSelectPlacementPositionY = -100000f;
        config.TitleBackgroundCharaSelectPlacementPositionZ = 4f;
        config.TitleBackgroundCharaSelectPlacementRotation = float.PositiveInfinity;
        ObservePlacement();
        if (native.PositionWrites != 0)
            return false;

        config.TitleBackgroundCharaSelectPlacementRotation = 0.25f;
        native.Layout->LayerFilterKey = layer + 1;
        ObservePlacement();
        if (native.PositionWrites != 0)
            return false;

        native.Layout->LayerFilterKey = layer;
        ObservePlacement();
        return native.PositionWrites == 1
            && (Vector3)native.Actor->Position == new Vector3(100000f, -100000f, 4f)
            && native.Actor->Rotation == 0.25f
            && BatchGet<TitleBackgroundCharaSelectPlacementRuntimeState>(env.Title, "_placement").Confirmed;
    }

    private static unsafe bool SavedCameraNativeReplay()
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        var scene = ActivateBatchScene(env, native);
        var config = env.Config;
        config.TitleBackgroundCharaSelectViewEnabled = config.TitleBackgroundCharaSelectViewPoseCaptured = true;
        config.TitleBackgroundCharaSelectViewCandidateId = scene.Candidate.Id;
        config.TitleBackgroundCharaSelectViewDirH = 0.5f;
        config.TitleBackgroundCharaSelectViewDirV = 0.25f;
        config.TitleBackgroundCharaSelectViewDistance = 4f;
        config.TitleBackgroundCharaSelectViewFovY = 0.75f;
        config.TitleBackgroundCharaSelectViewFocusX = 1000f;
        config.TitleBackgroundCharaSelectViewCameraX = 2000f;
        BatchGet<TitleBackgroundCameraReplay>(env.Title, "_cameraReplay").Reset();
        BatchSet(env.Title, "_frameworkFrame", 12);

        var calls = 0;
        void RunOriginal()
        {
            calls++;
            native.Camera->DirH = -2f;
            native.Actor->Rotation = -2f;
        }
        BatchSet(env.Title, "_midPointHook", new BatchHookState(
            (SetCameraCurveMidPointDelegate)((_, _) => RunOriginal())).Create<SetCameraCurveMidPointDelegate>());
        BatchSet(env.Title, "_curveHook", new BatchHookState(
            (CalculateCameraCurveLowAndHighPointDelegate)((_, _) => RunOriginal())).Create<CalculateCameraCurveLowAndHighPointDelegate>());
        var midpoint = BatchDetour<SetCameraCurveMidPointDelegate>(env.Title, "SetCameraCurveMidPointDetour");
        var curve = BatchDetour<CalculateCameraCurveLowAndHighPointDelegate>(env.Title, "CalculateCameraCurveLowAndHighPointDetour");

        bool IsReplayed(float yaw) => native.Camera->DirH == 0.5f && native.Camera->DirV == 0.25f
            && native.Camera->Distance == 4f && native.Camera->InterpDistance == 4f && native.Camera->FoV == 0.75f
            && MathF.Abs(native.Actor->Rotation - yaw) < 0.001f
            && (Vector3)native.Camera->Camera.CameraBase.SceneCamera.LookAtVector == Vector3.Zero
            && (Vector3)native.Camera->Camera.CameraBase.SceneCamera.Position == Vector3.Zero;

        midpoint((nint)native.Camera, 0);
        if (!IsReplayed(0.5f) || calls != 1)
            return false;

        config.TitleBackgroundCharaSelectFacingCalibrationCaptured = true;
        config.TitleBackgroundCharaSelectFacingCalibrationCandidateId = Fru;
        config.TitleBackgroundCharaSelectFacingCalibrationOffset = 0.25f;
        curve((nint)native.Camera, 0);
        if (!IsReplayed(0.5f) || calls != 2)
            return false;

        BatchSet(env.Title, "_frameworkFrame", 120);
        native.Select(2);
        config.TitleBackgroundCharaSelectFacingCalibrationCandidateId = scene.Candidate.Id;
        curve((nint)native.Camera, 0);
        if (!IsReplayed(0.75f) || calls != 3)
            return false;

        native.CurrentLobby = null;
        midpoint((nint)native.Camera, 0);
        return native.Camera->DirH == -2f && native.Actor->Rotation == -2f && calls == 4;
    }
}
