using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using XivMiniUtil;
using XivMiniUtil.Services.CharaSelect;

internal static partial class TestRunner
{
    private static unsafe bool DisplayDetourErrors()
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        native.Select(1);
        native.Entry->ClientSelectData.TerritoryType = 100;
        env.Chara.SetTitleBackgroundTerritoryResolver(() => 200);
        var calls = 0;
        var sawPatched = false;
        Action duringOriginal = () => { };
        BatchSet(env.Chara, "_updateCharaSelectDisplayHook", new BatchHookState(
            (AgentLobby.Delegates.UpdateCharaSelectDisplay)((_, _, _) =>
            {
                calls++;
                sawPatched = native.Entry->ClientSelectData.TerritoryType == 200;
                duringOriginal();
                return true;
            })).Create<AgentLobby.Delegates.UpdateCharaSelectDisplay>());
        var detour = BatchDetour<AgentLobby.Delegates.UpdateCharaSelectDisplay>(env.Chara, "UpdateCharaSelectDisplayDetour");
        if (!detour(native.Lobby, 0, false) || calls != 1 || !sawPatched || native.Entry->ClientSelectData.TerritoryType != 100)
            return false;

        duringOriginal = () => native.CurrentLobby = null;
        if (!detour(native.Lobby, 0, false) || calls != 2 || !sawPatched || native.Entry->ClientSelectData.TerritoryType != 200)
            return false;
        native.CurrentLobby = native.Lobby;
        native.Entry->ClientSelectData.TerritoryType = 100;
        duringOriginal = () => native.Entry->ClientSelectData.TerritoryType = 300;
        if (!detour(native.Lobby, 0, false) || calls != 3 || !sawPatched || native.Entry->ClientSelectData.TerritoryType != 300)
            return false;

        native.Entry->ClientSelectData.TerritoryType = 100;
        duringOriginal = () => native.Lobby->WorldIndex++;
        if (!detour(native.Lobby, 0, false) || calls != 4 || !sawPatched || native.Entry->ClientSelectData.TerritoryType != 200)
            return false;
        native.Entry->ClientSelectData.TerritoryType = 100;
        duringOriginal = () => native.Entry->ContentId++;
        if (!detour(native.Lobby, 0, false) || calls != 5 || !sawPatched || native.Entry->ClientSelectData.TerritoryType != 200)
            return false;

        env.Chara.SetTitleBackgroundTerritoryResolver(() => throw new InvalidOperationException("pre failed"));
        duringOriginal = () => env.ReadLogin = () => throw new InvalidOperationException("post failed");
        if (!detour(native.Lobby, 0, false) || calls != 6
            || !env.Warnings.Any(w => w.Contains("before the game update"))
            || !env.Warnings.Any(w => w.Contains("after the game update")))
            return false;

        env.ReadLogin = null;
        native.Entry->ClientSelectData.TerritoryType = 100;
        env.Chara.SetTitleBackgroundTerritoryResolver(() => 200);
        return detour(native.Lobby, 0, false) && calls == 7 && sawPatched
            && env.Warnings.Any(w => w.Contains("restore the CharaSelect display territory"));
    }

    private static unsafe bool StalePresetSelection()
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        native.Select(1);
        env.Config.CharaSelectEmoteEnabled = true;
        env.Config.CharaSelectVoiceIds[1] = 1;
        env.Chara.SyncFromConfiguration();
        env.Config.CharaSelectEmotePresets[1] = [2];
        if (BatchGet<CharaSelectCharacterState?>(env.Chara, "_currentEntry") == null)
            return false;
        native.CurrentLobby = null;
        env.Chara.ClearSelectedEmote();
        BatchInvoke(env.Chara, "OnFrameworkUpdate", env.Framework);
        if (!env.Config.CharaSelectEmotePresets.ContainsKey(1)
            || BatchGet<CharaSelectCharacterState?>(env.Chara, "_currentEntry") != null)
            return false;
        native.CurrentLobby = native.Lobby;
        env.Chara.SyncFromConfiguration();
        native.Lobby->DisplayedCharacterIndex = -1;
        env.Chara.ClearSelectedEmote();
        BatchInvoke(env.Chara, "OnFrameworkUpdate", env.Framework);
        return env.Config.CharaSelectEmotePresets.ContainsKey(1)
            && BatchGet<CharaSelectCharacterState?>(env.Chara, "_currentEntry") == null;
    }

    private static unsafe bool RefreshEmoteDuringSelection()
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        native.Select(1);
        env.Config.CharaSelectEmoteEnabled = true;
        env.Config.CharaSelectVoiceIds[1] = 7;
        env.Chara.SyncFromConfiguration();
        if (!env.Chara.TryResolveCurrentCharaSelectActor(out var actor) || native.Actor->Vfx.VoiceId != 7) return false;
        BatchSet(env.Chara, "_emoteActorKey", actor.IdentityKey);
        BatchSet(env.Chara, "_loopingEmote", true);
        var imported = new Configuration { CharaSelectEmoteEnabled = true, CharaSelectVoiceIds = new() { [1] = 13 } };
        env.Config.ApplyFrom(imported);
        env.Chara.SyncFromConfiguration();
        if (native.ModeChanges != 1 || native.TimelineCalls != 1 || native.Actor->Vfx.VoiceId != 13
            || BatchGet<bool>(env.Chara, "_loopingEmote"))
            return false;
        BatchSet(env.Chara, "_emoteActorKey", actor.IdentityKey);
        BatchSet(env.Chara, "_loopingEmote", true);
        env.Chara.SetEmoteEnabled(false);
        if (native.ModeChanges != 2 || BatchGet<CharaSelectCharacterState?>(env.Chara, "_currentEntry") != null)
            return false;

        env.Chara.SetEmoteEnabled(true);
        BatchSet(env.Chara, "_emoteActorKey", actor.IdentityKey);
        BatchSet(env.Chara, "_loopingEmote", true);
        native.Select(2);
        env.Chara.SetEmoteEnabled(false);
        return native.ModeChanges == 2 && native.TimelineCalls == 2;
    }

    private static unsafe bool OnDemandCharaHooks()
    {
        using var env = new BatchEnvironment();
        env.LoggedIn = true;
        var display = new BatchHookState((AgentLobby.Delegates.UpdateCharaSelectDisplay)((_, _, _) => true));
        var execute = new BatchHookState((EmoteManager.Delegates.ExecuteEmote)((_, _, _) => true));
        BatchSet(env.Chara, "_updateCharaSelectDisplayHook", display.Create<AgentLobby.Delegates.UpdateCharaSelectDisplay>());
        BatchSet(env.Chara, "_executeEmoteHook", execute.Create<EmoteManager.Delegates.ExecuteEmote>());
        env.Chara.SyncFromConfiguration();
        if (display.Enabled || execute.Enabled) return false;
        env.Chara.SetTitleBackgroundTerritoryResolver(() => 1);
        if (!display.Enabled || execute.Enabled) return false;
        Action changed = () => { };
        env.Chara.SelectedCharacterChanged += changed;
        env.Chara.SetTitleBackgroundTerritoryResolver(null);
        if (!display.Enabled) return false;
        env.Chara.SelectedCharacterChanged -= changed;
        if (display.Enabled) return false;
        env.Chara.SetEmoteEnabled(true);
        if (!display.Enabled || execute.Enabled) return false;
        env.Chara.StartRecordingEmote();
        if (!execute.Enabled) return false;
        env.Chara.StopRecordingEmote();
        if (!display.Enabled || execute.Enabled) return false;
        env.Chara.StartRecordingEmote();
        BatchInvoke(env.Chara, "OnLogout", 0, 0);
        if (!display.Enabled || execute.Enabled) return false;
        env.Chara.StartRecordingEmote();
        env.Chara.Dispose();
        return !display.Enabled && !execute.Enabled && display.DisposalCalls == 1 && execute.DisposalCalls == 1;
    }

    private static unsafe bool DisposedCharaDetours()
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        var emoteCalls = 0;
        var dialogCalls = 0;
        var execute = new BatchHookState((EmoteManager.Delegates.ExecuteEmote)((_, _, _) =>
        {
            emoteCalls++;
            return true;
        })) { FailDispose = true };
        var dialog = new BatchHookState((AgentLobby.Delegates.OpenLoginWaitDialog)((_, _) => dialogCalls++));
        var executeHook = execute.Create<EmoteManager.Delegates.ExecuteEmote>();
        var dialogHook = dialog.Create<AgentLobby.Delegates.OpenLoginWaitDialog>();
        BatchSet(env.Chara, "_executeEmoteHook", executeHook);
        BatchSet(env.Chara, "_openLoginWaitDialogHook", dialogHook);
        env.Chara.Dispose();
        BatchSet(env.Chara, "_isRecordingEmote", true);
        BatchSet(env.Chara, "_loginWaitDialogObserver", (Action<uint>)(_ => throw new InvalidOperationException("observer called")));
        var runEmote = BatchDetour<EmoteManager.Delegates.ExecuteEmote>(env.Chara, "ExecuteEmoteDetour");
        var open = BatchDetour<AgentLobby.Delegates.OpenLoginWaitDialog>(env.Chara, "OpenLoginWaitDialogDetour");
        if (!runEmote(null, 1, null) || emoteCalls != 1 || executeHook.IsDisposed
            || !ReferenceEquals(BatchGet<Hook<EmoteManager.Delegates.ExecuteEmote>>(env.Chara, "_executeEmoteHook"), executeHook)
            || BatchGet<Hook<AgentLobby.Delegates.OpenLoginWaitDialog>?>(env.Chara, "_openLoginWaitDialogHook") != null)
            return false;
        open(native.Lobby, 1);
        BatchSet(env.Chara, "_openLoginWaitDialogHook", dialogHook);
        open(native.Lobby, 1);
        execute.FailDispose = false;
        executeHook.Dispose();
        var safe = !runEmote(null, 1, null);
        BatchSet(env.Chara, "_executeEmoteHook", null);
        return safe && !runEmote(null, 1, null) && dialogCalls == 0;
    }

    private static unsafe bool MissingEmotePolling()
    {
        using var native = new BatchNative();
        using var env = new BatchEnvironment();
        env.Config.CharaSelectEmoteEnabled = true;
        env.Config.CharaSelectVoiceIds[1] = env.Config.CharaSelectVoiceIds[2] = 1;
        env.Config.CharaSelectEmotePresets[1] = [4000, 4001];
        env.Config.CharaSelectEmotePresets[2] = [4001];
        native.Select(1);
        env.Chara.SyncFromConfiguration();

        void Poll()
        {
            for (var frame = 0; frame < 100; frame++)
                BatchInvoke(env.Chara, "OnFrameworkUpdate", env.Framework);
        }

        Poll();
        if (env.Data.SheetReads != 1)
            return false;
        env.Chara.SelectNextEmote();
        Poll();
        if (env.Data.SheetReads != 2)
            return false;
        native.Select(2);
        Poll();
        return env.Data.SheetReads == 3;
    }
}
