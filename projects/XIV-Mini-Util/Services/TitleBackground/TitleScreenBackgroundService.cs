using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using XivMiniUtil.Services.CharaSelect;
using XivMiniUtil.Services.Common;

namespace XivMiniUtil.Services.TitleBackground;

internal readonly record struct TitleBackgroundScene(
    int Generation, TitleBackgroundCharacterSelectOverrideCandidate Candidate, uint Layer);

internal static class TitleBackgroundWriteGate
{
    public static bool CanReplaceScene(bool preLogin, bool hooksReady, GameLobbyType map)
        => preLogin && hooksReady && map == GameLobbyType.CharaSelect;

    public static bool LayoutMatches(TitleBackgroundScene scene, int initState, uint territory, uint layer)
        => initState == 7 && territory == scene.Candidate.TerritoryId
            && layer == scene.Layer;

    public static bool CanWrite(bool preLogin, bool hooksReady, GameLobbyType map,
        int activeGeneration, int expectedGeneration, bool candidateMatches, bool layoutMatches)
        => CanReplaceScene(preLogin, hooksReady, map) && activeGeneration > 0
            && activeGeneration == expectedGeneration && candidateMatches && layoutMatches;
}

public sealed unsafe partial class TitleScreenBackgroundService : IDisposable
{
    private readonly IGameInteropProvider _gameInteropProvider;
    private readonly ISigScanner _sigScanner;
    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly IDataManager _dataManager;
    private readonly IPluginLog _log;
    private readonly Configuration _configuration;
    private readonly CharaSelectService _charaSelectService;
    private readonly DevDiagnosticsService _devDiagnostics;
    private readonly TitleBackgroundAddressResolver _addressResolver = new();
    private bool _disposed;
    private bool _hooksReady;
    private bool _reloadRequested;
    private bool _waitingForPreLogin;
    private long _nextNativeSessionAttemptAt;
    private string _hookStatus = "停止";
    private readonly TitleBackgroundLobbyTransition _transition = new();
    private TitleBackgroundScene? _scene;
    private (int Generation, bool PlacementConfirmed, string FruSuppression, bool BackdropSuppressed)? _lastSession;

    public TitleScreenBackgroundService(IGameInteropProvider gameInteropProvider, ISigScanner sigScanner,
        IAddonLifecycle addonLifecycle, IFramework framework, IClientState clientState, IDataManager dataManager,
        IPluginLog log, Configuration configuration, CharaSelectService charaSelectService,
        DevDiagnosticsService devDiagnostics)
    {
        _gameInteropProvider = gameInteropProvider;
        _sigScanner = sigScanner;
        _framework = framework;
        _clientState = clientState;
        _dataManager = dataManager;
        _log = log;
        _configuration = configuration;
        _charaSelectService = charaSelectService;
        _devDiagnostics = devDiagnostics;

        _backdropAddonLifecycle = addonLifecycle;
        try
        {
            _framework.Update += OnFrameworkUpdate;
            _clientState.Login += OnLogin;
            _clientState.Logout += OnLogout;
            ReloadNativeIntegration();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private bool IsPreLogin()
    {
        if (_disposed || _clientState.IsLoggedIn)
            return false;
        var agent = AgentLobby.Instance();
        return agent != null && !agent->IsLoggedIn;
    }

    private TitleBackgroundLobbyPresence GetLobbyPresence()
    {
        if (_clientState.IsLoggedIn)
            return TitleBackgroundLobbyPresence.LoggedIn;
        var agent = AgentLobby.Instance();
        return TitleBackgroundSessionLifecycle.GetPresence(false, agent != null, agent != null && agent->IsLoggedIn);
    }

    private GameLobbyType ResolveTargetMap()
    {
        var current = GameLobbyType.None;
        if (!_transition.HasTarget)
            TryReadCurrentLobbyMap(out current);
        return _transition.Resolve(current);
    }

    private bool TryGetSelectedCandidate(out TitleBackgroundCharacterSelectOverrideCandidate candidate)
    {
        candidate = default;
        return _configuration.TitleBackgroundOverrideEnabled
            && TitleBackgroundCharacterSelectOverrideCandidateRegistry.TryGet(
                _configuration.TitleBackgroundCharacterSelectOverrideCandidateId, out candidate);
    }

    private ushort ResolveCharacterTerritory()
    {
        if (!_hooksReady || !IsPreLogin() || !TryGetSelectedCandidate(out var candidate)
            || !TryResolveLayer(candidate, out _)
            || ResolveTargetMap() != GameLobbyType.CharaSelect)
            return 0;

        return (ushort)candidate.TerritoryId;
    }

    internal void SelectTitleBackgroundPreset(string? candidateId)
    {
        if (!TitleBackgroundCharacterSelectOverrideCandidateRegistry.TryGet(candidateId, out var candidate))
        {
            SetEnabled(false);
            return;
        }

        _configuration.TitleBackgroundOverrideEnabled = true;
        _configuration.TitleBackgroundCharacterSelectOverrideCandidateId = candidate.Id;
        _configuration.TitleBackgroundCharaSelectPlacementEnabled = candidate.ApprovedStaticAnchor.HasValue
            || HasSavedPlacement(candidate);
        _configuration.TitleBackgroundCharaSelectActivePlacementCandidateId =
            _configuration.TitleBackgroundCharaSelectPlacementEnabled ? candidate.Id : string.Empty;
        CaptureElpisLayout(candidate);
        _configuration.Save();
        ReloadNativeIntegration();
        RecordDevEvent(candidate.Id);
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            SelectTitleBackgroundPreset(TitleBackgroundCharacterSelectOverrideCandidateRegistry.TryGet(
                _configuration.TitleBackgroundCharacterSelectOverrideCandidateId, out var candidate)
                ? candidate.Id : TitleBackgroundCharacterSelectOverrideCandidateRegistry.DefaultCandidateId);
            return;
        }

        _configuration.TitleBackgroundOverrideEnabled = false;
        _configuration.TitleBackgroundCharaSelectPlacementEnabled = false;
        _configuration.Save();
        ReloadNativeIntegration();
        RecordDevEvent("background-off");
    }

    public string GetStatusText()
    {
        if (TryGetSelectedCandidate(out var candidate) && !TryResolveLayer(candidate, out _))
            return "エルピスの花畑で背景を選ぶと地形を読み込めます";
        return $"フック {_hookStatus}";
    }

    internal IEnumerable<(string Key, string Value)> GetDevState()
    {
        yield return ("TitleBackground.Selected", TryGetSelectedCandidate(out var candidate) ? candidate.Id : "off");
        yield return ("TitleBackground.Hooks", _hookStatus);
        var summary = _scene is { } scene ? SummarizeScene(scene) : _lastSession;
        yield return ("TitleBackground.Generation", (summary?.Generation ?? 0).ToString());
        yield return ("TitleBackground.ViewSaved", _configuration.TitleBackgroundCharaSelectViewEnabled.ToString());
        yield return ("TitleBackground.PlacementConfirmed", (summary?.PlacementConfirmed ?? false).ToString());
        yield return ("TitleBackground.FruSuppression", summary?.FruSuppression ?? "pending");
        yield return ("TitleBackground.LoginBackdropSuppressed", (summary?.BackdropSuppressed ?? false).ToString());
    }

    private (int Generation, bool PlacementConfirmed, string FruSuppression, bool BackdropSuppressed)
        SummarizeScene(TitleBackgroundScene scene)
        => (scene.Generation, _placement.Confirmed, _charaSelectSceneObjectSuppression.StopReason ?? "pending",
            _loginWaitBackdrop.SuppressionObserved);

    private void RecordDevEvent(string message)
    {
        if (_devDiagnostics.IsEnabled)
            _devDiagnostics.Record("TitleBackground", message);
    }

    private void RecordError(Exception exception, string operation)
    {
        try
        {
            _log.Warning(exception, "[XMU BG] Failed to run {Operation}.", operation);
            if (_devDiagnostics.IsEnabled)
                _devDiagnostics.Record("TitleBackground", $"{operation}: {exception.GetType().Name}");
        }
        catch (Exception)
        {
            // Reporting an error must not interrupt a detour or cleanup.
        }
    }

    public void ReloadNativeIntegration()
    {
        if (_disposed)
            return;

        if (_scene.HasValue && IsPreLogin() && TryReadCurrentLobbyMap(out var map)
            && map == GameLobbyType.CharaSelect)
            WriteCurrentLobbyMapNone();

        StopNativeSession();
        if (!TryGetSelectedCandidate(out _))
            return;

        if (IsPreLogin())
            StartNativeSession();
        else
            WaitForPreLogin();
    }

    private void StartNativeSession()
    {
        if (_hooksReady || !TryGetSelectedCandidate(out var candidate))
        {
            _waitingForPreLogin = false;
            return;
        }

        _waitingForPreLogin = true;
        _nextNativeSessionAttemptAt = Environment.TickCount64 + 1000;
        try
        {
            if (HasNativeHooks)
            {
                DisposeHooks();
                if (HasNativeHooks)
                {
                    _hookStatus = "フックの解除待ち";
                    return;
                }
            }

            if (!_dataManager.FileExists(TitleBackgroundPathHelper.BuildLvbPath(candidate.TerritoryPath)))
            {
                _hookStatus = "背景データが見つかりません";
                RecordDevEvent("scene-file-missing");
                return;
            }
            InitializeHooks();
            if (_hooksReady)
                _charaSelectService.SetTitleBackgroundTerritoryResolver(ResolveCharacterTerritory);
            _reloadRequested = _hooksReady;
            _waitingForPreLogin = !_hooksReady;
        }
        catch (Exception ex)
        {
            StopNativeSession();
            _waitingForPreLogin = true;
            _hookStatus = "初期化失敗";
            RecordError(ex, "native-session-start");
        }
    }

    private void StopNativeSession()
    {
        _hooksReady = false;
        _charaSelectService.SetTitleBackgroundTerritoryResolver(null);
        ResetScene();
        StopSceneHooks();
        DisposeHooks();
        _reloadRequested = false;
        _waitingForPreLogin = false;
        _hookStatus = "停止";
    }

    private void WaitForPreLogin()
    {
        if (TitleBackgroundSessionLifecycle.ShouldWait(TryGetSelectedCandidate(out _), _hooksReady))
        {
            _waitingForPreLogin = true;
            _nextNativeSessionAttemptAt = 0;
            _hookStatus = "キャラ選択待ち";
        }
    }

    private void OnLogin()
    {
        if (_disposed)
            return;
        StopNativeSession();
        WaitForPreLogin();
        RecordDevEvent("login-session-ended");
    }

    private void OnLogout(int type, int code)
    {
        if (!_disposed && !_hooksReady)
            WaitForPreLogin();
    }

    private bool CanWriteScene(TitleBackgroundScene scene)
    {
        var preLogin = IsPreLogin();
        if (!preLogin || !_hooksReady || !TryReadCurrentLobbyMap(out var map)
            || map != GameLobbyType.CharaSelect || _scene is not { } active
            || active.Generation != scene.Generation || !_transition.IsCurrent(scene.Generation)
            || !TryGetSelectedCandidate(out var selected)
            || selected.Id != scene.Candidate.Id)
            return false;

        return TitleBackgroundWriteGate.CanWrite(preLogin, _hooksReady, map, active.Generation,
            scene.Generation, selected.Id == scene.Candidate.Id, IsActiveLayout(scene));
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (_disposed || (!_hooksReady && !_waitingForPreLogin))
            return;

        try
        {
            switch (TitleBackgroundSessionLifecycle.OnFrame(GetLobbyPresence(), _hooksReady, _waitingForPreLogin))
            {
                case TitleBackgroundSessionAction.Pause:
                    return;
                case TitleBackgroundSessionAction.Stop:
                    OnLogin();
                    return;
                case TitleBackgroundSessionAction.Start:
                    if (Environment.TickCount64 < _nextNativeSessionAttemptAt)
                        return;
                    StartNativeSession();
                    break;
            }

            _frameworkFrame++;
            if (_scene is not { } scene || !CanWriteScene(scene))
                return;
            if (_configuration.TitleBackgroundEnvironmentNoonEnabled)
                TitleBackgroundEnvironmentNoonWriter.TryApplyDayTimeSeconds(
                    TitleBackgroundEnvironmentTimePolicy.ResolveDayTimeSeconds(scene.Candidate.Id));
            if (_configuration.TitleBackgroundEnvironmentClearSkyEnabled)
            {
                if (TitleBackgroundEnvironmentWeatherPolicy.ResolveRequestedWeatherId(scene.Candidate.Id)
                    == TitleBackgroundEnvironmentClearSkyWriter.FairSkiesWeatherId)
                    TitleBackgroundEnvironmentClearSkyWriter.TryApplyFairSky();
                else
                    TitleBackgroundEnvironmentClearSkyWriter.TryApplyClearSky();
            }
            MaintainPlacement(scene);
            MaintainFruSceneObjectSuppression(scene);
        }
        catch (Exception ex)
        {
            ResetScene();
            StopSceneHooks();
            RecordError(ex, "frame-update");
        }
    }

    private void ResetScene(bool preserveTransition = false)
    {
        _transition.Reset(preserveTransition);
        if (_devDiagnostics.IsEnabled && _scene is { } scene)
            _lastSession = SummarizeScene(scene);
        _charaSelectService.SelectedCharacterChanged -= OnCharaSelectSelectionChanged;
        _scene = null;
        _placement.Reset();
        _fruFocus.Stop();
        ResetCamera();
        _charaSelectSceneObjectSuppression.Reset();
        Interlocked.Exchange(ref _selectionChanged, 0);
        Interlocked.Exchange(ref _fruSuppressionSelectionChangePending, 0);
        _loginWaitBackdrop.Reset();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        try
        {
            if (_scene.HasValue && IsPreLogin() && TryReadCurrentLobbyMap(out var map)
                && map == GameLobbyType.CharaSelect)
                WriteCurrentLobbyMapNone();
        }
        catch (Exception ex)
        {
            RecordError(ex, "dispose-map-reset");
        }
        finally
        {
            _disposed = true;
            Unsubscribe(() => _framework.Update -= OnFrameworkUpdate, "dispose-framework-update");
            Unsubscribe(() => _clientState.Login -= OnLogin, "dispose-login");
            Unsubscribe(() => _clientState.Logout -= OnLogout, "dispose-logout");
            StopNativeSession();
        }
    }

    private void Unsubscribe(Action unsubscribe, string operation)
    {
        try
        {
            unsubscribe();
        }
        catch (Exception ex)
        {
            RecordError(ex, operation);
        }
    }
}
