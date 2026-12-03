// Path: projects/XIV-Mini-Util/Services/CharaSelect/CharaSelectService.NativeHooks.cs
// Description: CharaSelect の native hook と detour を管理する
// Reason: unsafe hook lifecycle を本体状態管理から分離するため
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace XivMiniUtil.Services.CharaSelect;

public sealed unsafe partial class CharaSelectService
{
    private void InitializeHooks()
    {
        InitializeHook(ref _updateCharaSelectDisplayHook, () =>
            _gameInteropProvider.HookFromAddress<AgentLobby.Delegates.UpdateCharaSelectDisplay>(
                AgentLobby.MemberFunctionPointers.UpdateCharaSelectDisplay, UpdateCharaSelectDisplayDetour),
            nameof(UpdateCharaSelectDisplayDetour), enable: true);
        InitializeHook(ref _executeEmoteHook, () =>
            _gameInteropProvider.HookFromAddress<EmoteManager.Delegates.ExecuteEmote>(
                EmoteManager.MemberFunctionPointers.ExecuteEmote, ExecuteEmoteDetour),
            nameof(ExecuteEmoteDetour), enable: true);
        InitializeHook(ref _openLoginWaitDialogHook, () =>
            _gameInteropProvider.HookFromAddress<AgentLobby.Delegates.OpenLoginWaitDialog>(
                AgentLobby.MemberFunctionPointers.OpenLoginWaitDialog, OpenLoginWaitDialogDetour),
            nameof(OpenLoginWaitDialogDetour), enable: false);
    }

    private void InitializeHook<T>(ref Hook<T>? hook, Func<Hook<T>> createHook, string name, bool enable)
        where T : Delegate
    {
        try
        {
            hook = createHook();
            if (enable)
                hook.Enable();
        }
        catch (Exception ex)
        {
            DisposeHook(hook);
            hook = null;
            _log.Error(ex, "Failed to initialize CharaSelect hook {Hook}.", name);
            RecordDevEvent($"hook-initialization-error {name}");
        }
    }

    private bool UpdateCharaSelectDisplayDetour(AgentLobby* agent, sbyte index, bool a2)
    {
        if (_disposed || (!_configuration.CharaSelectEmoteEnabled
                && _titleBackgroundTerritory == null && SelectedCharacterChanged == null)
            || _clientState.IsLoggedIn || agent == null || agent->IsLoggedIn)
            return _updateCharaSelectDisplayHook?.Original(agent, index, a2) ?? false;

        var result = false;
        // TitleEdit と同じく Original 前後の pointer 変化だけをこの bounded detour 内で比較する。
        // pointer 自体は runtime state へ保存しない。
        var observeSelection = SelectedCharacterChanged != null;
        var actorBeforeOriginal = observeSelection ? CharaSelectCharacterList.GetCurrentCharacter() : null;
        (short World, int Index, ulong ContentId, ushort Territory)? patchedEntry = null;
        try
        {
            patchedEntry = PatchDisplayTerritory(agent, index);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Failed to set the CharaSelect display territory.");
            RecordDevEvent("display-territory-error");
        }

        try
        {
            result = _updateCharaSelectDisplayHook?.Original(agent, index, a2) ?? false;
        }
        finally
        {
            if (patchedEntry is { } previous)
            {
                var entry = agent->LobbyData.GetCharacterEntryByIndex(0, previous.World, previous.Index);
                if (entry != null && entry->ContentId == previous.ContentId)
                    entry->ClientSelectData.TerritoryType = previous.Territory;
            }
        }

        try
        {
            if (_configuration.CharaSelectEmoteEnabled)
                UpdateCurrentEntry(agent, index);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Failed to update CharaSelect character state.");
            RecordDevEvent("character-switch-error");
        }

        // 既存 detour を selected-character-change イベントとして再利用する（新 hook を足さない）。
        // Original 実行後・_currentEntry 更新後に評価する。
        if (SelectedCharacterChanged != null)
        {
            var actorAfterOriginal = CharaSelectCharacterList.GetCurrentCharacter();
            NotifySelectedCharacterObserved(
                index,
                actorRecreated: actorAfterOriginal != null && actorBeforeOriginal != actorAfterOriginal);
        }

        return result;
    }

    private (short World, int Index, ulong ContentId, ushort Territory)? PatchDisplayTerritory(
        AgentLobby* agent, sbyte index)
    {
        var normalizedIndex = CharaSelectSelectedCharacterIdentityLogic.NormalizeSelectedIndex(index);
        if (normalizedIndex < 0 || agent->IsLoggedIn || _clientState.IsLoggedIn)
            return null;
        var territoryTypeId = _titleBackgroundTerritory?.Invoke() ?? 0;
        if (territoryTypeId == 0)
            return null;

        var worldIndex = agent->WorldIndex;
        var entry = agent->LobbyData.GetCharacterEntryByIndex(0, worldIndex, normalizedIndex);
        if (entry == null || entry->ContentId == 0 || entry->ClientSelectData.TerritoryType == territoryTypeId)
            return null;

        var previous = (worldIndex, normalizedIndex, entry->ContentId, entry->ClientSelectData.TerritoryType);
        entry->ClientSelectData.TerritoryType = territoryTypeId;
        return previous;
    }

    private bool ExecuteEmoteDetour(EmoteManager* manager, ushort emoteId, EmoteController.PlayEmoteOption* playEmoteOption)
    {
        var result = _executeEmoteHook?.Original(manager, emoteId, playEmoteOption) ?? false;

        try
        {
            ValidateRecordingCharacter();
            if (result && _isRecordingEmote)
            {
                SaveLoggedInVoiceId();
                SaveExecutedEmote(emoteId);
            }
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Failed to record CharaSelect emote.");
            RecordDevEvent("emote-record-error");
        }

        return result;
    }

    private void OpenLoginWaitDialogDetour(AgentLobby* agent, int position)
    {
        _openLoginWaitDialogHook?.Original(agent, position);

        try
        {
            if (!_clientState.IsLoggedIn && agent != null && !agent->IsLoggedIn)
                _loginWaitDialogObserver?.Invoke(agent->DialogAddonId);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Failed to observe CharaSelect login wait dialog.");
        }
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        if (_disposed)
        {
            return;
        }

        ValidateRecordingCharacter();
        if (_clientState.IsLoggedIn)
        {
            ClearCharaSelectPointers();
            if (_configuration.CharaSelectShowLastDataCenterNameEnabled)
                TryUpdateLastDataCenterName();
            return;
        }

        if (_delayedReplayFrames > 0)
            ProcessDelayedReplay();

        if (!_configuration.CharaSelectEmoteEnabled && SelectedCharacterChanged == null)
            return;

        _frameworkPollFrame = (_frameworkPollFrame + 1) % 10;
        if (_frameworkPollFrame != 0)
        {
            return;
        }

        try
        {
            var agent = AgentLobby.Instance();
            if (agent == null || agent->IsLoggedIn)
            {
                return;
            }

            // DisplayedCharacterIndex is signed, but its legacy byte values include
            // 0xFF (no selection) and 100+N (world changes). Normalize the live
            // value before feeding the existing entry observer; the detour is
            // only a change trigger, never the resolver's source of truth.
            var index = unchecked((byte)agent->DisplayedCharacterIndex);
            var normalizedIndex = CharaSelectSelectedCharacterIdentityLogic.NormalizeSelectedIndex(index);
            if (normalizedIndex >= 0)
            {
                if (_configuration.CharaSelectEmoteEnabled)
                    UpdateCurrentEntry(agent, (sbyte)normalizedIndex, scheduleDelayedReplay: true);
                if (SelectedCharacterChanged != null)
                    NotifySelectedCharacterObserved((sbyte)normalizedIndex);
            }
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Failed to poll CharaSelect character state.");
            RecordDevEvent("character-poll-error");
        }
    }

    private void OnLogout(int type, int code) => StopRecordingEmote();

    private void ValidateRecordingCharacter()
    {
        if (_isRecordingEmote && (!_configuration.CharaSelectEmoteEnabled
            || !_clientState.IsLoggedIn || _playerState.ContentId != _recordingContentId))
            StopRecordingEmote();
    }

    private void DisposeHook<T>(Hook<T>? hook)
        where T : Delegate
    {
        try
        {
            hook?.Dispose();
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Failed to dispose CharaSelect hook.");
        }
    }
}

