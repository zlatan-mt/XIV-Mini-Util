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
    private string _hookStatus = "停止";
    private int _sceneGeneration;
    private TitleBackgroundScene? _scene;
    private GameLobbyType _loadingMap = GameLobbyType.None;
    private GameLobbyType _updateMap = GameLobbyType.None;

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
        LoadLoginConfirmationPrompts();
        _charaSelectService.SelectedCharacterChanged += OnCharaSelectSelectionChanged;
        _charaSelectService.SetTitleBackgroundTerritoryResolver(ResolveCharacterTerritory);
        _framework.Update += OnFrameworkUpdate;
        _clientState.Login += OnLogin;
        _clientState.Logout += OnLogout;
        ReloadNativeIntegration();
    }

    private bool IsPreLogin()
    {
        if (_disposed || _clientState.IsLoggedIn)
            return false;
        var agent = AgentLobby.Instance();
        return agent != null && !agent->IsLoggedIn;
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
        if (!IsPreLogin() || !_hooksReady || !TryGetSelectedCandidate(out var candidate)
            || !TryResolveLayer(candidate, out _)
            || (_loadingMap != GameLobbyType.CharaSelect && _updateMap != GameLobbyType.CharaSelect
                && (!TryReadCurrentLobbyMap(out var map) || map != GameLobbyType.CharaSelect)))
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

        var previousCandidate = _configuration.TitleBackgroundCharacterSelectOverrideCandidateId;
        _configuration.TitleBackgroundOverrideEnabled = true;
        _configuration.TitleBackgroundCharacterSelectOverrideCandidateId = candidate.Id;
        if (previousCandidate != candidate.Id
            || _configuration.TitleBackgroundCharaSelectPlacementCandidateId != candidate.Id
            || !candidate.ApprovedStaticAnchor.HasValue && !HasSavedPlacement(candidate))
        {
            ClearSavedPlacement();
            _configuration.TitleBackgroundCharaSelectPlacementCandidateId = candidate.Id;
        }
        _configuration.TitleBackgroundCharaSelectPlacementEnabled = candidate.ApprovedStaticAnchor.HasValue
            || HasSavedPlacement(candidate);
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

    internal void ResetSimpleTitleBackgroundSettings()
    {
        _configuration.TitleBackgroundCharacterSelectOverrideCandidateId = string.Empty;
        _configuration.TitleBackgroundEnvironmentNoonEnabled = true;
        _configuration.TitleBackgroundEnvironmentClearSkyEnabled = true;
        _configuration.TitleBackgroundCharaSelectViewEnabled = false;
        _configuration.TitleBackgroundCharaSelectViewPoseCaptured = false;
        _configuration.TitleBackgroundCharaSelectViewCandidateId = string.Empty;
        _configuration.TitleBackgroundCharaSelectViewDirH = 0;
        _configuration.TitleBackgroundCharaSelectViewDirV = 0;
        _configuration.TitleBackgroundCharaSelectViewDistance = 0;
        _configuration.TitleBackgroundCharaSelectViewFovY = TitleBackgroundCameraMath.DefaultFovY;
        _configuration.TitleBackgroundCharaSelectViewCameraX = 0;
        _configuration.TitleBackgroundCharaSelectViewCameraY = 0;
        _configuration.TitleBackgroundCharaSelectViewCameraZ = 0;
        _configuration.TitleBackgroundCharaSelectViewFocusX = 0;
        _configuration.TitleBackgroundCharaSelectViewFocusY = 0;
        _configuration.TitleBackgroundCharaSelectViewFocusZ = 0;
        _configuration.TitleBackgroundCharaSelectFacingCalibrationCaptured = false;
        _configuration.TitleBackgroundCharaSelectFacingCalibrationCandidateId = string.Empty;
        _configuration.TitleBackgroundCharaSelectFacingCalibrationOffset = 0;
        ClearSavedPlacement();
        _configuration.TitleBackgroundElpisLayoutVerified = false;
        _configuration.TitleBackgroundTerritoryPath = string.Empty;
        _configuration.TitleBackgroundTerritoryTypeId = 0;
        _configuration.TitleBackgroundLayoutTerritoryTypeId = 0;
        _configuration.TitleBackgroundLayoutLayerFilterKey = 0;
        SetEnabled(false);
    }

    private void ClearSavedPlacement()
    {
        _configuration.TitleBackgroundCharaSelectPlacementCandidateId = string.Empty;
        _configuration.TitleBackgroundCharaSelectPlacementPositionCaptured = false;
        _configuration.TitleBackgroundCharaSelectPlacementPositionX = 0;
        _configuration.TitleBackgroundCharaSelectPlacementPositionY = 0;
        _configuration.TitleBackgroundCharaSelectPlacementPositionZ = 0;
        _configuration.TitleBackgroundCharaSelectPlacementRotation = 0;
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
        yield return ("TitleBackground.Generation", (_scene?.Generation ?? 0).ToString());
        yield return ("TitleBackground.ViewSaved", _configuration.TitleBackgroundCharaSelectViewEnabled.ToString());
        yield return ("TitleBackground.PlacementConfirmed", _placement.Confirmed.ToString());
        yield return ("TitleBackground.FruSuppression", _charaSelectSceneObjectSuppression.StopReason ?? "pending");
        yield return ("TitleBackground.LoginBackdropSuppressed", _loginWaitBackdrop.SuppressionObserved.ToString());
    }

    private void RecordDevEvent(string message)
    {
        if (_devDiagnostics.IsEnabled)
            _devDiagnostics.Record("TitleBackground", message);
    }

    private void RecordError(Exception exception, string operation)
    {
        _log.Warning(exception, "[XMU BG] Failed to run {Operation}.", operation);
        if (_devDiagnostics.IsEnabled)
            _devDiagnostics.Record("TitleBackground", $"{operation}: {exception.GetType().Name}");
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
        _waitingForPreLogin = false;
        if (!TryGetSelectedCandidate(out var candidate))
            return;
        try
        {
            if (!_dataManager.FileExists(TitleBackgroundPathHelper.BuildLvbPath(candidate.TerritoryPath)))
            {
                _hookStatus = "背景データが見つかりません";
                RecordDevEvent("scene-file-missing");
                return;
            }
            InitializeHooks();
            _reloadRequested = _hooksReady;
        }
        catch (Exception ex)
        {
            StopNativeSession();
            _hookStatus = "初期化失敗";
            RecordError(ex, "native-session-start");
        }
    }

    private void StopNativeSession()
    {
        ResetScene();
        StopSceneHooks();
        DisposeHooks();
        _reloadRequested = false;
        _waitingForPreLogin = false;
        _hookStatus = "停止";
    }

    private void WaitForPreLogin()
    {
        if (TryGetSelectedCandidate(out _))
        {
            _waitingForPreLogin = true;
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
        if (!_disposed)
            WaitForPreLogin();
    }

    private bool CanWriteScene(TitleBackgroundScene scene)
    {
        var preLogin = IsPreLogin();
        if (!preLogin || !_hooksReady || !TryReadCurrentLobbyMap(out var map)
            || map != GameLobbyType.CharaSelect || _scene is not { } active
            || active.Generation != scene.Generation || !TryGetSelectedCandidate(out var selected)
            || selected.Id != scene.Candidate.Id)
            return false;

        return TitleBackgroundWriteGate.CanWrite(preLogin, _hooksReady, map, active.Generation,
            scene.Generation, selected.Id == scene.Candidate.Id, IsActiveLayout(scene));
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!IsPreLogin())
        {
            if (_hooksReady)
                OnLogin();
            return;
        }

        if (_waitingForPreLogin)
            StartNativeSession();

        _frameworkFrame++;
        if (_scene is not { } scene || !CanWriteScene(scene))
            return;

        try
        {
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
            MaintainCamera(scene);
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

    private void ResetScene()
    {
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

        if (_scene.HasValue && IsPreLogin() && TryReadCurrentLobbyMap(out var map)
            && map == GameLobbyType.CharaSelect)
            WriteCurrentLobbyMapNone();

        _disposed = true;
        _framework.Update -= OnFrameworkUpdate;
        _clientState.Login -= OnLogin;
        _clientState.Logout -= OnLogout;
        _charaSelectService.SelectedCharacterChanged -= OnCharaSelectSelectionChanged;
        _charaSelectService.SetTitleBackgroundTerritoryResolver(null);
        StopNativeSession();
    }
}
