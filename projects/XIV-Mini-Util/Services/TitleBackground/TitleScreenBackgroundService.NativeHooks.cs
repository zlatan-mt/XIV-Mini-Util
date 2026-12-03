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

    private void InitializeHooks()
    {
        try
        {
            if (!_addressResolver.Resolve(_sigScanner, _configuration))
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
        var previous = _loadingMap;
        _loadingMap = IsPreLogin() ? map : GameLobbyType.None;
        ResetScene();
        StopSceneHooks();
        try
        {
            _loadSceneHook?.Original(map);
        }
        finally
        {
            _loadingMap = previous;
        }
    }

    private void LobbySceneLoadedDetour(nint self)
    {
        _sceneReadyHook?.Original(self);
        if (_scene is { } scene)
            TryMaintainCameraFromHook(scene);
    }

    private int CreateSceneDetour(byte* territoryPath, uint territoryId, nint p3, uint layerFilterKey,
        nint festivals, int p6, uint contentFinderConditionId)
    {
        var hook = _createSceneHook;
        if (hook == null)
            return 0;
        if (_creatingScene)
            return hook.Original(territoryPath, territoryId, p3, layerFilterKey, festivals, p6, contentFinderConditionId);

        var selected = default(TitleBackgroundCharacterSelectOverrideCandidate);
        var layer = 0u;
        byte[]? path = null;
        try
        {
            var map = _loadingMap != GameLobbyType.None ? _loadingMap : _updateMap;
            if (map == GameLobbyType.None)
                TryReadCurrentLobbyMap(out map);
            if (TitleBackgroundWriteGate.CanReplaceScene(IsPreLogin(), _hooksReady, map)
                && TryGetSelectedCandidate(out selected) && TryResolveLayer(selected, out layer))
            {
                ResetScene();
                LayoutWorld.UnloadPrefetchLayout();
                path = Encoding.UTF8.GetBytes(selected.TerritoryPath + '\0');
            }
        }
        catch (Exception ex)
        {
            RecordError(ex, "create-scene");
        }

        if (path == null)
            return hook.Original(territoryPath, territoryId, p3, layerFilterKey, festivals, p6, contentFinderConditionId);

        if (layer == 0 && !selected.LayerFilterKeyExplicit && !selected.RequiresSourceBackedLayout)
            layer = layerFilterKey;
        int result;
        _creatingScene = true;
        try
        {
            fixed (byte* overridePath = path)
                result = hook.Original(overridePath, selected.TerritoryId, p3, layer, festivals, p6, contentFinderConditionId);
        }
        finally
        {
            _creatingScene = false;
        }

        if (IsPreLogin() && _hooksReady && TryGetSelectedCandidate(out var current) && current.Id == selected.Id)
        {
            _scene = new TitleBackgroundScene(++_sceneGeneration, selected, layer);
            _charaSelectService.SelectedCharacterChanged += OnCharaSelectSelectionChanged;
            _reloadRequested = false;
            ArmCamera(_scene.Value);
            StartSceneHooks();
            if (_devDiagnostics.IsEnabled)
                _devDiagnostics.Record("TitleBackground", $"scene-loaded {selected.Id} #{_sceneGeneration}");
        }
        return result;
    }

    private byte LobbyUpdateDetour(GameLobbyType map, int time)
    {
        var previous = _updateMap;
        _updateMap = map;
        try
        {
            if (IsPreLogin() && _hooksReady && TryReadCurrentLobbyMap(out var current))
            {
                if (map != GameLobbyType.CharaSelect)
                {
                    ResetScene();
                    StopSceneHooks();
                }
                if (GameLobbyTypeHelper.IsTitleCharaSelectTransition(current, map)
                    || (_reloadRequested && current == GameLobbyType.CharaSelect && map == current))
                {
                    WriteCurrentLobbyMapNone();
                    _reloadRequested = false;
                }
            }

            return _updateLobbyHook?.Original(map, time) ?? 0;
        }
        finally
        {
            _updateMap = previous;
        }
    }

    private void SetCameraCurveMidPointDetour(nint self, float value)
    {
        _midPointHook?.Original(self, value);
        if (_scene is not { } scene)
            return;

        TryMaintainCameraFromHook(scene, self);
        try
        {
            TrySynchronizeFruFocusAfterCurveOriginal(scene, self);
        }
        catch (Exception ex)
        {
            _fruFocus.Stop();
            RecordError(ex, "fru-focus");
        }
    }

    private void CalculateCameraCurveLowAndHighPointDetour(nint self, float value)
    {
        _curveHook?.Original(self, value);
        if (_scene is { } scene)
            TryMaintainCameraFromHook(scene, self);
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
        if (IsPreLogin() && _addressResolver.LobbyCurrentMap != 0)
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

    private void StartSceneHooks()
    {
        try
        {
            _sceneReadyHook?.Enable();
            _midPointHook?.Enable();
            _curveHook?.Enable();
            if (!_backdropRegistered)
                RegisterLoginWaitBackdrop();
        }
        catch (Exception ex)
        {
            StopSceneHooks();
            RecordError(ex, "scene-hooks-start");
        }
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
        var previous = hook;
        hook = null;
        try
        {
            previous?.Dispose();
        }
        catch (Exception ex)
        {
            RecordError(ex, "hook-dispose");
        }
    }
}
