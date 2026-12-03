using System.Text;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;

namespace XivMiniUtil.Services.TitleBackground;

public sealed unsafe partial class TitleScreenBackgroundService
{
    private Hook<CreateSceneDelegate>? _createSceneHook;
    private Hook<LobbyUpdateDelegate>? _updateLobbyHook;
    private Hook<LoadLobbySceneDelegate>? _loadSceneHook;
    private Hook<LobbySceneLoadedDelegate>? _sceneReadyHook;
    private Hook<SetCameraCurveMidPointDelegate>? _midPointHook;
    private Hook<CalculateCameraCurveLowAndHighPointDelegate>? _curveHook;
    private bool _creatingScene;

    private bool HasNativeHooks => _createSceneHook != null || _updateLobbyHook != null || _loadSceneHook != null
        || _sceneReadyHook != null || _midPointHook != null || _curveHook != null;

    private void InitializeHooks()
    {
        if (HasNativeHooks)
        {
            _hookStatus = "フックの解除待ち";
            return;
        }

        try
        {
            if (!_addressResolver.Resolve(_sigScanner))
            {
                _hookStatus = "接続できません";
                if (_devDiagnostics.IsEnabled)
                    _devDiagnostics.Record("TitleBackground", _addressResolver.LastError);
                return;
            }

            _createSceneHook = _gameInteropProvider.HookFromAddress<CreateSceneDelegate>(
                _addressResolver.CreateScene, CreateSceneDetour);
            _updateLobbyHook = _gameInteropProvider.HookFromAddress<LobbyUpdateDelegate>(
                _addressResolver.LobbyUpdate, LobbyUpdateDetour);
            _loadSceneHook = _gameInteropProvider.HookFromAddress<LoadLobbySceneDelegate>(
                _addressResolver.LoadLobbyScene, LoadLobbySceneDetour);
            if (_addressResolver.UpdateLobbyUIStage != 0)
                _sceneReadyHook = _gameInteropProvider.HookFromAddress<LobbySceneLoadedDelegate>(
                    _addressResolver.UpdateLobbyUIStage, LobbySceneLoadedDetour);
            if (_addressResolver.SetCameraCurveMidPoint != 0)
                _midPointHook = _gameInteropProvider.HookFromAddress<SetCameraCurveMidPointDelegate>(
                    _addressResolver.SetCameraCurveMidPoint, SetCameraCurveMidPointDetour);
            if (_addressResolver.CalculateCameraCurveLowAndHighPoint != 0)
                _curveHook = _gameInteropProvider.HookFromAddress<CalculateCameraCurveLowAndHighPointDelegate>(
                    _addressResolver.CalculateCameraCurveLowAndHighPoint, CalculateCameraCurveLowAndHighPointDetour);

            _createSceneHook.Enable();
            _updateLobbyHook.Enable();
            _loadSceneHook.Enable();
            _hooksReady = true;
            _hookStatus = _midPointHook != null ? "有効" : "有効（FRU カメラ同期なし）";
            RecordDevEvent("hooks-ready");
        }
        catch (Exception ex)
        {
            DisposeHooks();
            _hookStatus = "初期化失敗";
            RecordError(ex, "hook-initialization");
        }
    }

    private void LoadLobbySceneDetour(GameLobbyType map)
    {
        var hook = _loadSceneHook;
        var beganLoad = false;
        try
        {
            if (_hooksReady && !_disposed)
            {
                _transition.BeginLoad(map);
                beganLoad = true;
                ResetScene(preserveTransition: true);
                StopSceneHooks();
            }
        }
        catch (Exception ex)
        {
            RecordError(ex, "load-lobby-scene");
        }

        try
        {
            hook?.OriginalDisposeSafe(map);
        }
        catch (Exception ex)
        {
            RecordError(ex, "load-lobby-scene-original");
        }
        finally
        {
            if (beganLoad)
                _transition.EndLoad();
        }
    }

    private void LobbySceneLoadedDetour(nint self)
    {
        var hook = _sceneReadyHook;
        if (hook == null)
            return;

        try
        {
            hook.OriginalDisposeSafe(self);
            if (_scene is { } scene)
                TryMaintainCameraFromHook(scene);
        }
        catch (Exception ex)
        {
            RecordError(ex, "lobby-scene-loaded");
        }
    }

    private int CreateSceneDetour(byte* territoryPath, uint territoryId, nint p3, uint layerFilterKey,
        nint festivals, int p6, uint contentFinderConditionId)
    {
        var hook = _createSceneHook;
        if (hook == null)
            return 0;

        var selected = default(TitleBackgroundCharacterSelectOverrideCandidate);
        var layer = 0u;
        int? generation = null;
        byte[]? path = null;
        try
        {
            if (!_creatingScene && _hooksReady && IsPreLogin())
            {
                var map = ResolveTargetMap();
                if (TitleBackgroundWriteGate.CanReplaceScene(true, _hooksReady, map)
                    && TryGetSelectedCandidate(out selected) && TryResolveLayer(selected, out layer))
                {
                    ResetScene(preserveTransition: true);
                    StopSceneHooks();
                    _transition.SetTarget(map);
                    generation = _transition.Generation;
                    LayoutWorld.UnloadPrefetchLayout();
                    if (layer == 0 && !selected.LayerFilterKeyExplicit && !selected.RequiresSourceBackedLayout)
                        layer = layerFilterKey;
                    path = Encoding.UTF8.GetBytes(selected.TerritoryPath + '\0');
                }
                else
                {
                    generation = _transition.Generation;
                }
            }
        }
        catch (Exception ex)
        {
            RecordError(ex, "create-scene-prepare");
        }

        var wasCreating = _creatingScene;
        _creatingScene = true;
        int result;
        try
        {
            fixed (byte* overridePath = path)
                result = path == null
                    ? hook.OriginalDisposeSafe(territoryPath, territoryId, p3, layerFilterKey, festivals, p6, contentFinderConditionId)
                    : hook.OriginalDisposeSafe(overridePath, selected.TerritoryId, p3, layer, festivals, p6, contentFinderConditionId);
        }
        catch (Exception ex)
        {
            RecordError(ex, "create-scene-original");
            return 0;
        }
        finally
        {
            _creatingScene = wasCreating;
            if (generation is { } consumed)
                _transition.Consume(consumed);
        }

        if (path != null && generation is { } created)
            TryRegisterScene(new TitleBackgroundScene(created, selected, layer));
        return result;
    }

    private void TryRegisterScene(TitleBackgroundScene scene)
    {
        try
        {
            if (!_transition.IsCurrent(scene.Generation) || !_hooksReady || !IsPreLogin()
                || !TryGetSelectedCandidate(out var current) || current.Id != scene.Candidate.Id)
                return;

            if (!StartSceneHooks())
            {
                RollBackSceneRegistration(scene);
                return;
            }
            if (!_transition.IsCurrent(scene.Generation))
                return;

            ArmCamera(scene);
            _charaSelectService.SelectedCharacterChanged += OnCharaSelectSelectionChanged;
            _scene = scene;
            _reloadRequested = false;
            RecordDevEvent($"scene-loaded {scene.Candidate.Id} #{scene.Generation}");
        }
        catch (Exception ex)
        {
            RollBackSceneRegistration(scene);
            RecordError(ex, "create-scene-register");
        }
    }

    private void RollBackSceneRegistration(TitleBackgroundScene scene)
    {
        if (_transition.IsCurrent(scene.Generation))
        {
            ResetScene();
            StopSceneHooks();
        }
    }

    private byte LobbyUpdateDetour(GameLobbyType map, int time)
    {
        var hook = _updateLobbyHook;
        try
        {
            if (_hooksReady && !_transition.LoadInProgress && IsPreLogin() && TryReadCurrentLobbyMap(out var current))
            {
                if ((map != GameLobbyType.None && current != map && _transition.Resolve(current) != map)
                    || (_scene.HasValue && !_transition.HasTarget && map != GameLobbyType.CharaSelect))
                {
                    ResetScene();
                    StopSceneHooks();
                    _transition.SetTarget(map);
                }

                if (GameLobbyTypeHelper.IsTitleCharaSelectTransition(current, map)
                    || (_reloadRequested && current == GameLobbyType.CharaSelect && map == current))
                {
                    if (!_transition.HasTarget)
                        _transition.SetTarget(map);
                    WriteCurrentLobbyMapNone();
                    _reloadRequested = false;
                }
            }
        }
        catch (Exception ex)
        {
            RecordError(ex, "lobby-update-prepare");
        }

        try
        {
            return hook?.OriginalDisposeSafe(map, time) ?? 0;
        }
        catch (Exception ex)
        {
            RecordError(ex, "lobby-update-original");
            return 0;
        }
    }

    private void SetCameraCurveMidPointDetour(nint self, float value)
    {
        var hook = _midPointHook;
        if (hook == null)
            return;

        try
        {
            hook.OriginalDisposeSafe(self, value);
            if (_scene is { } scene)
            {
                TryMaintainCameraFromHook(scene, self);
                TrySynchronizeFruFocusAfterCurveOriginal(scene, self);
            }
        }
        catch (Exception ex)
        {
            _fruFocus.Stop();
            RecordError(ex, "camera-midpoint");
        }
    }

    private void CalculateCameraCurveLowAndHighPointDetour(nint self, float value)
    {
        var hook = _curveHook;
        if (hook == null)
            return;

        try
        {
            hook.OriginalDisposeSafe(self, value);
            if (_scene is { } scene)
                TryMaintainCameraFromHook(scene, self);
        }
        catch (Exception ex)
        {
            RecordError(ex, "camera-low-high");
        }
    }

    private bool TryReadCurrentLobbyMap(out GameLobbyType map)
    {
        map = GameLobbyType.None;
        if (_addressResolver.LobbyCurrentMap == 0)
            return false;
        var value = *(short*)_addressResolver.LobbyCurrentMap;
        if (value is < (short)GameLobbyType.None or > (short)GameLobbyType.Residence)
            return false;

        map = (GameLobbyType)value;
        return true;
    }

    private void WriteCurrentLobbyMapNone()
    {
        if (_hooksReady && IsPreLogin() && _addressResolver.LobbyCurrentMap != 0)
            *(short*)_addressResolver.LobbyCurrentMap = (short)GameLobbyType.None;
    }

    private void DisposeHooks()
    {
        _hooksReady = false;
        DisposeHook(ref _curveHook);
        DisposeHook(ref _midPointHook);
        DisposeHook(ref _sceneReadyHook);
        DisposeHook(ref _loadSceneHook);
        DisposeHook(ref _updateLobbyHook);
        DisposeHook(ref _createSceneHook);
    }

    private bool StartSceneHooks()
    {
        _sceneReadyHook?.Enable();
        _midPointHook?.Enable();
        _curveHook?.Enable();
        return RegisterLoginWaitBackdrop();
    }

    private void StopSceneHooks()
    {
        DisableHook(_curveHook);
        DisableHook(_midPointHook);
        DisableHook(_sceneReadyHook);
        try
        {
            DisposeLoginWaitBackdrop();
        }
        catch (Exception ex)
        {
            RecordError(ex, "backdrop-unregister");
        }
    }

    private void DisableHook<T>(Hook<T>? hook) where T : Delegate
    {
        try
        {
            if (hook is { IsEnabled: true })
                hook.Disable();
        }
        catch (Exception ex)
        {
            RecordError(ex, "hook-disable");
        }
    }

    private void DisposeHook<T>(ref Hook<T>? hook) where T : Delegate
    {
        try
        {
            hook?.Dispose();
            hook = null;
        }
        catch (Exception ex)
        {
            RecordError(ex, "hook-dispose");
        }
    }
}
