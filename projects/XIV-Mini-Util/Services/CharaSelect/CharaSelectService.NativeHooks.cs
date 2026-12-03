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
            nameof(UpdateCharaSelectDisplayDetour));
        InitializeHook(ref _executeEmoteHook, () =>
            _gameInteropProvider.HookFromAddress<EmoteManager.Delegates.ExecuteEmote>(
                EmoteManager.MemberFunctionPointers.ExecuteEmote, ExecuteEmoteDetour),
            nameof(ExecuteEmoteDetour));
        InitializeHook(ref _openLoginWaitDialogHook, () =>
            _gameInteropProvider.HookFromAddress<AgentLobby.Delegates.OpenLoginWaitDialog>(
                AgentLobby.MemberFunctionPointers.OpenLoginWaitDialog, OpenLoginWaitDialogDetour),
            nameof(OpenLoginWaitDialogDetour));
        SyncHookState();
    }

    private void InitializeHook<T>(ref Hook<T>? hook, Func<Hook<T>> createHook, string name) where T : Delegate
    {
        try
        {
            hook = createHook();
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Failed to initialize CharaSelect hook {Hook}.", name);
            RecordDevEvent($"hook-initialization-error {name}");
        }
    }

    internal static bool NeedsDisplayHook(bool disposed, bool emotes, bool territoryResolver, bool listeners)
        => !disposed && (emotes || territoryResolver || listeners);

    private bool NeedsDisplayHook()
        => NeedsDisplayHook(_disposed, _configuration.CharaSelectEmoteEnabled,
            _titleBackgroundTerritory != null, _selectedCharacterChanged != null);

    private void SyncHookState()
    {
        SyncHook(_updateCharaSelectDisplayHook, NeedsDisplayHook());
        SyncHook(_executeEmoteHook, !_disposed && _isRecordingEmote);
    }

    private bool SyncHook<T>(Hook<T>? hook, bool enabled) where T : Delegate
    {
        try
        {
            SetHookEnabled(hook, enabled);
            return true;
        }
        catch (Exception ex)
        {
            ReportHookError(ex, $"Failed to toggle CharaSelect hook {typeof(T).Name}.", $"hook-toggle-error {typeof(T).Name}");
            return false;
        }
    }

    private static void SetHookEnabled<T>(Hook<T>? hook, bool enabled) where T : Delegate
    {
        if (hook == null || hook.IsDisposed || hook.IsEnabled == enabled)
            return;
        if (enabled)
            hook.Enable();
        else
            hook.Disable();
    }

    private bool UpdateCharaSelectDisplayDetour(AgentLobby* agent, sbyte index, bool a2)
    {
        var hook = _updateCharaSelectDisplayHook;
        if (hook == null)
            return false;

        var observeSelection = false;
        Character* actorBeforeOriginal = null;
        (short World, int Index, ulong ContentId, ushort Territory, ushort PatchedTerritory)? patchedEntry = null;
        try
        {
            observeSelection = NeedsDisplayHook() && !_clientState.IsLoggedIn && agent != null && !agent->IsLoggedIn;
            if (observeSelection)
            {
                if (_selectedCharacterChanged != null)
                    actorBeforeOriginal = CharaSelectCharacterList.GetCurrentCharacter();
                patchedEntry = PatchDisplayTerritory(agent, index);
            }
        }
        catch (Exception ex)
        {
            ReportHookError(ex, "Failed to observe CharaSelect display before the game update.", "display-territory-error");
        }

        bool result;
        try
        {
            result = hook.OriginalDisposeSafe(agent, index, a2);
        }
        catch (Exception ex)
        {
            ReportHookError(ex, "Failed to call the CharaSelect display original.");
            return false;
        }
        finally
        {
            try
            {
                if (patchedEntry is { } previous && !_clientState.IsLoggedIn)
                {
                    var currentAgent = AgentLobby.Instance();
                    if (currentAgent != null && currentAgent == agent && !currentAgent->IsLoggedIn
                        && currentAgent->WorldIndex == previous.World)
                    {
                        var entry = currentAgent->LobbyData.GetCharacterEntryByIndex(0, previous.World, previous.Index);
                        if (entry != null && CanRestoreTerritory(previous.ContentId, entry->ContentId,
                                previous.PatchedTerritory, entry->ClientSelectData.TerritoryType))
                            entry->ClientSelectData.TerritoryType = previous.Territory;
                    }
                }
            }
            catch (Exception ex)
            {
                ReportHookError(ex, "Failed to restore the CharaSelect display territory.", "display-territory-restore-error");
            }
        }

        try
        {
            if (!_disposed && observeSelection)
            {
                var currentAgent = _clientState.IsLoggedIn ? null : AgentLobby.Instance();
                if (currentAgent == null || currentAgent != agent || currentAgent->IsLoggedIn || NormalizeDisplayIndex(index) < 0)
                    ClearCharaSelectPointers();
                else
                {
                    if (_configuration.CharaSelectEmoteEnabled)
                        UpdateCurrentEntry(currentAgent, index);
                    if (_selectedCharacterChanged != null)
                    {
                        var actorAfterOriginal = CharaSelectCharacterList.GetCurrentCharacter();
                        NotifySelectedCharacterObserved(
                            actorRecreated: actorAfterOriginal != null && actorBeforeOriginal != actorAfterOriginal);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            ReportHookError(ex, "Failed to observe CharaSelect display after the game update.", "character-switch-error");
        }

        return result;
    }

    internal static bool CanRestoreTerritory(ulong previousContentId, ulong contentId, ushort patched, ushort current)
        => previousContentId == contentId && current == patched;

    internal static int NormalizeDisplayIndex(sbyte index)
        => CharaSelectSelectedCharacterIdentityLogic.NormalizeSelectedIndex(unchecked((byte)index));

    private (short World, int Index, ulong ContentId, ushort Territory, ushort PatchedTerritory)? PatchDisplayTerritory(
        AgentLobby* agent, sbyte index)
    {
        var normalizedIndex = NormalizeDisplayIndex(index);
        if (normalizedIndex < 0 || agent->IsLoggedIn || _clientState.IsLoggedIn)
            return null;
        var territoryTypeId = _titleBackgroundTerritory?.Invoke() ?? 0;
        if (territoryTypeId == 0)
            return null;

        var worldIndex = agent->WorldIndex;
        var entry = agent->LobbyData.GetCharacterEntryByIndex(0, worldIndex, normalizedIndex);
        if (entry == null || entry->ContentId == 0 || entry->ClientSelectData.TerritoryType == territoryTypeId)
            return null;

        var previous = (worldIndex, normalizedIndex, entry->ContentId, entry->ClientSelectData.TerritoryType, territoryTypeId);
        entry->ClientSelectData.TerritoryType = territoryTypeId;
        return previous;
    }

    private bool ExecuteEmoteDetour(EmoteManager* manager, ushort emoteId, EmoteController.PlayEmoteOption* playEmoteOption)
    {
        var hook = _executeEmoteHook;
        if (hook == null)
            return false;

        var result = false;
        try
        {
            result = hook.OriginalDisposeSafe(manager, emoteId, playEmoteOption);
            if (!_disposed && _isRecordingEmote)
            {
                ValidateRecordingCharacter();
                if (result && _isRecordingEmote)
                {
                    SaveLoggedInVoiceId();
                    SaveExecutedEmote(emoteId);
                }
            }
        }
        catch (Exception ex)
        {
            ReportHookError(ex, "Failed to observe CharaSelect emote execution.", "emote-record-error");
        }

        return result;
    }

    private void OpenLoginWaitDialogDetour(AgentLobby* agent, int position)
    {
        var hook = _openLoginWaitDialogHook;
        if (hook == null)
            return;

        try
        {
            hook.OriginalDisposeSafe(agent, position);
            if (!_disposed && _loginWaitDialogObserver != null && !_clientState.IsLoggedIn
                && agent != null && AgentLobby.Instance() == agent && !agent->IsLoggedIn)
                _loginWaitDialogObserver(agent->DialogAddonId);
        }
        catch (Exception ex)
        {
            ReportHookError(ex, "Failed to observe CharaSelect login wait dialog.");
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

        if (!_configuration.CharaSelectEmoteEnabled && _selectedCharacterChanged == null)
            return;

        try
        {
            var agent = AgentLobby.Instance();
            if (agent == null || agent->IsLoggedIn || NormalizeDisplayIndex(agent->DisplayedCharacterIndex) < 0)
            {
                ClearCharaSelectPointers();
                return;
            }

            if (_delayedReplayFrames > 0)
                ProcessDelayedReplay();

            _frameworkPollFrame = (_frameworkPollFrame + 1) % 10;
            if (_frameworkPollFrame != 0)
                return;

            if (_configuration.CharaSelectEmoteEnabled)
                UpdateCurrentEntry(agent, agent->DisplayedCharacterIndex, scheduleDelayedReplay: true);
            NotifySelectedCharacterObserved();
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Failed to poll CharaSelect character state.");
            RecordDevEvent("character-poll-error");
        }
    }

    private void OnLogout(int type, int code)
    {
        if (_disposed)
            return;
        ClearCharaSelectPointers();
        StopRecordingEmote();
    }

    private void ValidateRecordingCharacter()
    {
        if (_isRecordingEmote && (!_configuration.CharaSelectEmoteEnabled
            || !_clientState.IsLoggedIn || _playerState.ContentId != _recordingContentId))
            StopRecordingEmote();
    }

    private void ReportHookError(Exception exception, string message, string? diagnostic = null)
    {
        try
        {
            _log.Warning(exception, message);
            if (diagnostic != null)
                RecordDevEvent(diagnostic);
        }
        catch (Exception)
        {
            // Logging failures must not interrupt callbacks or hook cleanup.
        }
    }

    private void DisposeHook<T>(ref Hook<T>? hook)
        where T : Delegate
    {
        try
        {
            hook?.Dispose();
            hook = null;
        }
        catch (Exception ex)
        {
            ReportHookError(ex, "Failed to dispose CharaSelect hook.");
        }
    }
}

