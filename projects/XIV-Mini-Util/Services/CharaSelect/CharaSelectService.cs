// Path: projects/XIV-Mini-Util/Services/CharaSelect/CharaSelectService.cs
// Description: キャラ選択画面のエモート再生と記録状態を管理する
// Reason: unsafe hookとUI設定をPlugin本体から分離するため
using Dalamud.Plugin.Services;
using Dalamud.Hooking;
using XivMiniUtil.Services.Common;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace XivMiniUtil.Services.CharaSelect;

public sealed unsafe partial class CharaSelectService : IDisposable
{
    private const ushort IdleTimelineId = 3;
    private const uint ChangePoseEmoteId = 90;
    private const int DelayedReplayFrameDelay = 60;
    private static readonly uint[] ChangePoseEmoteIds = [91, 92, 93, 107, 108, 218, 219];
    private static readonly HashSet<uint> AlwaysExcludedEmoteIds =
    [
        50, // 座る
        52, // 居眠り
        88, // グループポーズ
    ];

    private readonly IGameInteropProvider _gameInteropProvider;
    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly IObjectTable _objectTable;
    private readonly IPlayerState _playerState;
    private readonly IDataManager _dataManager;
    private readonly IPluginLog _log;
    private readonly Configuration _configuration;
    private readonly DevDiagnosticsService _devDiagnostics;
    private Func<ushort>? _titleBackgroundTerritory;

    private Hook<AgentLobby.Delegates.UpdateCharaSelectDisplay>? _updateCharaSelectDisplayHook;
    private Hook<EmoteManager.Delegates.ExecuteEmote>? _executeEmoteHook;
    private Hook<AgentLobby.Delegates.OpenLoginWaitDialog>? _openLoginWaitDialogHook;
    private CharaSelectCharacterState? _currentEntry;
    private readonly CharaSelectReplayTracker _replayTracker = new();
    private CharaSelectActorIdentityKey _emoteActorKey;
    private bool _loopingEmote;
    private bool _disposed;
    private bool _isRecordingEmote;
    private ulong _recordingContentId;
    private int _frameworkPollFrame;
    private int _delayedReplayFrames;
    private ulong _delayedReplayContentId;
    private uint _delayedReplayEmoteId;
    private nint _delayedReplayCharacterAddress;
    private int _dataCenterNamePollFrame;
    private Action<uint>? _loginWaitDialogObserver;

    public CharaSelectService(
        IGameInteropProvider gameInteropProvider,
        IFramework framework,
        IClientState clientState,
        IObjectTable objectTable,
        IPlayerState playerState,
        IDataManager dataManager,
        IPluginLog log,
        Configuration configuration,
        DevDiagnosticsService devDiagnostics)
    {
        _gameInteropProvider = gameInteropProvider;
        _framework = framework;
        _clientState = clientState;
        _objectTable = objectTable;
        _playerState = playerState;
        _dataManager = dataManager;
        _log = log;
        _configuration = configuration;
        _devDiagnostics = devDiagnostics;

        InitializeHooks();
        _framework.Update += OnFrameworkUpdate;
        _clientState.Logout += OnLogout;
    }

    public bool IsRecordingEmote => _isRecordingEmote;
    public ulong ActiveContentId => _clientState.IsLoggedIn
        ? _playerState.ContentId
        : _currentEntry?.ContentId ?? 0;

    public uint? CurrentSelectedEmoteId
    {
        get
        {
            var contentId = ActiveContentId;
            return CharaSelectEmotePresetStore.GetActiveEmoteId(
                _configuration.CharaSelectEmotePresets,
                _configuration.CharaSelectActiveEmotePresetIndexes,
                contentId,
                _configuration.CharaSelectSelectedEmotes);
        }
    }

    public void SetEmoteEnabled(bool enabled)
    {
        _configuration.CharaSelectEmoteEnabled = enabled;
        SyncFromConfiguration();
        _configuration.Save();
    }

    public void SyncFromConfiguration()
    {
        try
        {
            if (_loopingEmote)
                ResetEmoteMode();
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Failed to reset the active CharaSelect emote.");
        }
        finally
        {
            ClearCharaSelectPointers();
            ValidateRecordingCharacter();
            SyncHookState();
        }

        if (!_configuration.CharaSelectEmoteEnabled || _clientState.IsLoggedIn)
            return;

        try
        {
            var agent = AgentLobby.Instance();
            if (agent != null && !agent->IsLoggedIn)
                UpdateCurrentEntry(agent, agent->DisplayedCharacterIndex, refreshConfiguration: true);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Failed to refresh CharaSelect after a configuration change.");
            RecordDevEvent("configuration-refresh-error");
        }
    }

    internal bool SetLoginWaitDialogObserver(Action<uint>? observer)
    {
        if (observer == null)
            _loginWaitDialogObserver = null;
        if (!SyncHook(_openLoginWaitDialogHook, !_disposed && observer != null))
            return false;
        if (!_disposed)
            _loginWaitDialogObserver = observer;
        return true;
    }

    internal void SetTitleBackgroundTerritoryResolver(Func<ushort>? resolveTerritory)
    {
        _titleBackgroundTerritory = resolveTerritory;
        ClearSelectedCharacterIdentityState();
        SyncHookState();
    }

    internal IEnumerable<(string Key, string Value)> GetDevState()
    {
        yield return ("CharaSelect.EmoteEnabled", _configuration.CharaSelectEmoteEnabled.ToString());
        yield return ("CharaSelect.DisplayHook", (_updateCharaSelectDisplayHook != null).ToString());
        yield return ("CharaSelect.EmoteHook", (_executeEmoteHook != null).ToString());
        yield return ("CharaSelect.LoginWaitHook", (_openLoginWaitDialogHook != null).ToString());
        yield return ("CharaSelect.Recording", _isRecordingEmote.ToString());
        yield return ("CharaSelect.SelectedEmote", CurrentSelectedEmoteId?.ToString() ?? "none");
        yield return ("CharaSelect.ReplayPending", (_delayedReplayFrames > 0).ToString());
    }

    private void RecordDevEvent(string message)
    {
        if (_devDiagnostics.IsEnabled)
            _devDiagnostics.Record("CharaSelect", message);
    }

    public void StartRecordingEmote()
    {
        if (_disposed || !_configuration.CharaSelectEmoteEnabled || !_clientState.IsLoggedIn)
            return;

        _recordingContentId = _playerState.ContentId;
        _isRecordingEmote = _recordingContentId != 0;
        SyncHookState();
    }

    public void StopRecordingEmote()
    {
        _isRecordingEmote = false;
        _recordingContentId = 0;
        SyncHookState();
    }

    private ulong ResolveActivePresetContentId()
    {
        if (_disposed)
            return 0;
        if (_clientState.IsLoggedIn)
            return _playerState.ContentId;

        try
        {
            var agent = AgentLobby.Instance();
            if (agent == null || agent->IsLoggedIn
                || !TryGetEntryContentId(agent, NormalizeDisplayIndex(agent->DisplayedCharacterIndex), out var selected)
                || _currentEntry?.ContentId != selected || !TryResolveCurrentEntryActor(_currentEntry, out _))
                return 0;

            return selected;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Failed to verify the active CharaSelect preset owner.");
            return 0;
        }
    }

    public void ClearSelectedEmote()
    {
        var contentId = ResolveActivePresetContentId();
        if (contentId == 0)
        {
            return;
        }

        var removedPreset = CharaSelectEmotePresetStore.RemoveActive(
            _configuration.CharaSelectEmotePresets,
            _configuration.CharaSelectActiveEmotePresetIndexes,
            contentId);
        var removedLegacy = _configuration.CharaSelectSelectedEmotes.Remove(contentId);
        if (removedPreset || removedLegacy)
        {
            _configuration.Save();
        }

        if (_configuration.CharaSelectEmoteEnabled)
            ResetEmoteMode();
        ClearReplayState();
    }

    public void ReplaySelectedEmote()
    {
        if (_clientState.IsLoggedIn || !_configuration.CharaSelectEmoteEnabled || CurrentSelectedEmoteId is not { } emoteId)
        {
            return;
        }

        PlayEmote(emoteId);
    }

    public void SelectPreviousEmote()
    {
        SelectPreset(CharaSelectEmotePresetStore.SelectPrevious);
    }

    public void SelectNextEmote()
    {
        SelectPreset(CharaSelectEmotePresetStore.SelectNext);
    }

    public void SaveLastRecordedEmoteToActiveSlot()
    {
        var contentId = ResolveActivePresetContentId();
        if (!TryGetLastRecordedEmote(contentId, out var emoteId))
        {
            return;
        }

        if (!IsRecordableEmote(emoteId))
        {
            _configuration.CharaSelectLastRecordedEmotes.Remove(contentId);
            _configuration.Save();
            return;
        }

        CharaSelectEmotePresetStore.SaveToActiveSlot(
            _configuration.CharaSelectEmotePresets,
            _configuration.CharaSelectActiveEmotePresetIndexes,
            contentId,
            emoteId);
        _configuration.Save();
        ReplayAfterActivePresetChanged();
    }

    public void AppendLastRecordedEmotePreset()
    {
        var contentId = ResolveActivePresetContentId();
        if (!TryGetLastRecordedEmote(contentId, out var emoteId))
        {
            return;
        }

        if (!IsRecordableEmote(emoteId))
        {
            _configuration.CharaSelectLastRecordedEmotes.Remove(contentId);
            _configuration.Save();
            return;
        }

        CharaSelectEmotePresetStore.Append(
            _configuration.CharaSelectEmotePresets,
            _configuration.CharaSelectActiveEmotePresetIndexes,
            contentId,
            emoteId);
        _configuration.Save();
        ReplayAfterActivePresetChanged();
    }

    public string GetCurrentSelectedEmoteDisplayName()
    {
        var contentId = ActiveContentId;
        if (contentId == 0)
        {
            return "キャラクター未選択";
        }

        if (CurrentSelectedEmoteId is not { } emoteId)
        {
            return "なし";
        }

        var emotes = CharaSelectEmotePresetStore.GetEmotes(_configuration.CharaSelectEmotePresets, contentId);
        var prefix = emotes.Count > 0
            ? $"{CharaSelectEmotePresetStore.GetActiveIndex(_configuration.CharaSelectEmotePresets, _configuration.CharaSelectActiveEmotePresetIndexes, contentId) + 1}/{emotes.Count} "
            : string.Empty;
        return prefix + GetEmoteDisplayName(emoteId);
    }

    public string GetLastRecordedEmoteDisplayName()
    {
        return TryGetLastRecordedEmote(ActiveContentId, out var emoteId)
            ? GetEmoteDisplayName(emoteId)
            : "なし";
    }

    public void SetShowLastDataCenterNameEnabled(bool enabled)
    {
        _configuration.CharaSelectShowLastDataCenterNameEnabled = enabled;
        _dataCenterNamePollFrame = enabled ? 299 : 0;
        _configuration.Save();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _selectedCharacterChanged = null;
        _titleBackgroundTerritory = null;
        _loginWaitDialogObserver = null;
        try
        {
            ResetEmoteMode();
        }
        finally
        {
            _disposed = true;
            StopRecordingEmote();
            ClearCharaSelectPointers();
            _framework.Update -= OnFrameworkUpdate;
            _clientState.Logout -= OnLogout;
            SyncHook(_openLoginWaitDialogHook, false);
            DisposeHook(ref _openLoginWaitDialogHook);
            DisposeHook(ref _executeEmoteHook);
            DisposeHook(ref _updateCharaSelectDisplayHook);
        }
    }

    private void UpdateCurrentEntry(AgentLobby* agent, sbyte index, bool scheduleDelayedReplay = false,
        bool refreshConfiguration = false)
    {
        if (!_configuration.CharaSelectEmoteEnabled)
            return;

        var normalizedIndex = NormalizeDisplayIndex(index);
        if (agent == null || agent->IsLoggedIn || normalizedIndex < 0)
        {
            CleanupCharaSelect();
            return;
        }

        var entry = agent->LobbyData.GetCharacterEntryByIndex(0, agent->WorldIndex, normalizedIndex);
        var character = CharaSelectCharacterList.GetCurrentCharacter();

        if (entry == null || character == null || entry->ContentId == 0)
        {
            CleanupCharaSelect();
            return;
        }

        var isFirstEntry = _currentEntry == null;
        var sameEntry = _currentEntry?.ContentId == entry->ContentId
            && _currentEntry.Character == character;
        if (sameEntry)
        {
            if (IsDelayedReplayPending(entry->ContentId, character))
            {
                return;
            }

            ReplaySelectedEmoteIfNeeded();
            return;
        }

        ClearReplayState();
        _emoteActorKey = default;
        _loopingEmote = false;
        var voiceId = ResolveCharacterVoiceId(entry);
        _currentEntry = new CharaSelectCharacterState(
            character,
            entry->ContentId,
            entry->ClientSelectData.TerritoryType,
            entry->ClientSelectData.CurrentClass,
            voiceId);

        if (TryResolveCurrentEntryActor(_currentEntry, out var actor))
            ApplyVoiceIfChanged((Character*)actor.CharacterAddress, voiceId);

        if (!refreshConfiguration && (scheduleDelayedReplay || isFirstEntry))
        {
            ScheduleDelayedReplay();
            return;
        }

        ReplaySelectedEmoteIfNeeded(force: true);
    }

    private void ClearCharaSelectPointers()
    {
        ClearReplayState();
        _currentEntry = null;
        _emoteActorKey = default;
        _loopingEmote = false;
        ClearSelectedCharacterIdentityState();
    }

    private void TryUpdateLastDataCenterName()
    {
        _dataCenterNamePollFrame = (_dataCenterNamePollFrame + 1) % 300;
        if (_dataCenterNamePollFrame != 0)
        {
            return;
        }

        try
        {
            var world = _objectTable.LocalPlayer?.CurrentWorld.Value;
            var dataCenterName = world?.DataCenter.Value.Name.ToString();
            if (string.IsNullOrWhiteSpace(dataCenterName)
                || string.Equals(_configuration.CharaSelectLastDataCenterName, dataCenterName, StringComparison.Ordinal))
            {
                return;
            }

            _configuration.CharaSelectLastDataCenterName = dataCenterName;
            _configuration.Save();
        }
        catch (Exception ex)
        {
            _log.Debug(ex, "Failed to update CharaSelect last data center name.");
        }
    }

}
