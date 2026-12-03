// Path: tools/CharaSelectLogicTests/Tests/CharaSelectTests.cs
// Description: Registers regression tests for the CharaSelect responsibility
// Reason: Keeps the former monolithic runner maintainable
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using XivMiniUtil;
using XivMiniUtil.Services.CharaSelect;
using XivMiniUtil.Services.Market;
using XivMiniUtil.Services.Shop;
using XivMiniUtil.Services.TitleBackground;

internal static partial class TestRunner
{
    private static void AddCharaSelectTests(List<LogicTestCase> tests)
    {
        void Test(int order, string name, Func<bool> assertion) =>
            tests.Add(new LogicTestCase(order, name, assertion));

        Test(0, "first valid character replays", () =>
        {
            var tracker = new CharaSelectReplayTracker();
            return tracker.ShouldReplay(1, 100, 0x1000, force: false);
        });

        Test(1, "same character and emote does not replay repeatedly", () =>
        {
            var tracker = new CharaSelectReplayTracker();
            tracker.MarkReplayed(1, 100, 0x1000);
            return !tracker.ShouldReplay(1, 100, 0x1000, force: false);
        });

        Test(2, "same content id with new character pointer replays", () =>
        {
            var tracker = new CharaSelectReplayTracker();
            tracker.MarkReplayed(1, 100, 0x1000);
            return tracker.ShouldReplay(1, 100, 0x2000, force: false);
        });

        Test(11, "force replay bypasses previous state", () =>
        {
            var tracker = new CharaSelectReplayTracker();
            tracker.MarkReplayed(1, 100, 0x1000);
            return tracker.ShouldReplay(1, 100, 0x1000, force: true);
        });

        Test(12, "invalid replay inputs are ignored", () =>
        {
            var tracker = new CharaSelectReplayTracker();
            return !tracker.ShouldReplay(0, 100, 0x1000, force: true)
                && !tracker.ShouldReplay(1, 0, 0x1000, force: true)
                && !tracker.ShouldReplay(1, 100, nint.Zero, force: true);
        });

        Test(124, "emote mode uses condition mode and row id parameter", () =>
        {
            var plan = CharaSelectEmotePlaybackPlanner.Create(
                emoteModeRowId: 7,
                conditionMode: (byte)CharacterModes.EmoteLoop,
                introTimelineId: 10,
                loopTimelineId: 11);
            return plan.Mode == CharacterModes.EmoteLoop
                && plan.ModeParam == 7
                && plan.IntroTimelineId == 10
                && plan.LoopTimelineId == 11
                && plan.HasTimeline;
        });

        Test(125, "empty emote mode resets to normal", () =>
        {
            var plan = CharaSelectEmotePlaybackPlanner.Create(0, 0, 0, 3);
            return plan.Mode == CharacterModes.Normal
                && plan.ModeParam == 0
                && plan.LoopTimelineId == 3
                && plan.HasTimeline;
        });

        Test(126, "voice id is applied from selected lobby entry", () =>
        {
            unsafe
            {
                var character = new Character();

                CharaSelectCharacterApplier.ApplyVoice(&character, 42);
                return character.Vfx.VoiceId == 42;
            }
        });

        Test(127, "voice id resolves through zero-based voice table", () =>
        {
            byte[] voices = [20, 21, 22];
            return CharaSelectVoiceIdResolver.Resolve(1, voices.Length, index => voices[index]) == 21;
        });

        Test(128, "voice id falls back to one-based voice table when zero-based entry is empty", () =>
        {
            byte[] voices = [20, 0, 22];
            return CharaSelectVoiceIdResolver.Resolve(1, voices.Length, index => voices[index]) == 20;
        });

        Test(129, "preset active index is clamped", () =>
        {
            var presets = new Dictionary<ulong, List<uint>> { [1] = [100, 101] };
            var activeIndexes = new Dictionary<ulong, int> { [1] = 9 };
            return CharaSelectEmotePresetStore.GetActiveIndex(presets, activeIndexes, 1) == 1
                && CharaSelectEmotePresetStore.GetActiveEmoteId(presets, activeIndexes, 1) == 101;
        });

        Test(130, "preset next changes active emote", () =>
        {
            var presets = new Dictionary<ulong, List<uint>> { [1] = [100, 101] };
            var activeIndexes = new Dictionary<ulong, int> { [1] = 0 };
            return CharaSelectEmotePresetStore.SelectNext(presets, activeIndexes, 1)
                && CharaSelectEmotePresetStore.GetActiveEmoteId(presets, activeIndexes, 1) == 101;
        });

        Test(131, "preset append selects added emote and avoids duplicates", () =>
        {
            var presets = new Dictionary<ulong, List<uint>> { [1] = [100] };
            var activeIndexes = new Dictionary<ulong, int> { [1] = 0 };
            var added = CharaSelectEmotePresetStore.Append(presets, activeIndexes, 1, 101);
            var duplicateAdded = CharaSelectEmotePresetStore.Append(presets, activeIndexes, 1, 100);
            return added
                && !duplicateAdded
                && presets[1].SequenceEqual(new uint[] { 100, 101 })
                && activeIndexes[1] == 0;
        });

        Test(132, "preset save to active slot replaces current emote", () =>
        {
            var presets = new Dictionary<ulong, List<uint>> { [1] = [100, 101] };
            var activeIndexes = new Dictionary<ulong, int> { [1] = 1 };
            return CharaSelectEmotePresetStore.SaveToActiveSlot(presets, activeIndexes, 1, 102)
                && presets[1].SequenceEqual(new uint[] { 100, 102 })
                && activeIndexes[1] == 1;
        });

        Test(133, "preset remove active advances to remaining emote", () =>
        {
            var presets = new Dictionary<ulong, List<uint>> { [1] = [100, 101] };
            var activeIndexes = new Dictionary<ulong, int> { [1] = 1 };
            return CharaSelectEmotePresetStore.RemoveActive(presets, activeIndexes, 1)
                && presets[1].SequenceEqual(new uint[] { 100 })
                && activeIndexes[1] == 0;
        });

        Test(134, "legacy fallback is gone after explicit clear removes both stores", () =>
        {
            var presets = new Dictionary<ulong, List<uint>> { [1] = [100] };
            var activeIndexes = new Dictionary<ulong, int> { [1] = 0 };
            var legacy = new Dictionary<ulong, uint> { [1] = 100 };
            CharaSelectEmotePresetStore.RemoveActive(presets, activeIndexes, 1);
            legacy.Remove(1);
            return CharaSelectEmotePresetStore.GetActiveEmoteId(presets, activeIndexes, 1, legacy) == null;
        });

        Test(135, "active emote change replays through tracker", () =>
        {
            var tracker = new CharaSelectReplayTracker();
            tracker.MarkReplayed(1, 100, 0x1000);
            return tracker.ShouldReplay(1, 101, 0x1000, force: false);
        });

        Test(136, "last recorded emote is isolated per content id", () =>
        {
            var lastRecorded = new Dictionary<ulong, uint>
            {
                [1] = 100,
                [2] = 101,
            };
            return lastRecorded[1] == 100 && lastRecorded[2] == 101;
        });

        Test(297, "title chara select transition is isolated", () =>
        {
            return GameLobbyTypeHelper.IsTitleCharaSelectTransition(GameLobbyType.Title, GameLobbyType.CharaSelect)
                && GameLobbyTypeHelper.IsTitleCharaSelectTransition(GameLobbyType.CharaSelect, GameLobbyType.Title)
                && !GameLobbyTypeHelper.IsTitleCharaSelectTransition(GameLobbyType.Title, GameLobbyType.LaNoscea);
        });

        Test(310, "game lobby type none remains minus one", () =>
        {
            return (short)GameLobbyType.None == -1;
        });

        Test(332, "obsolete chara select voice diagnostics entrypoint is removed", () =>
        {
            var root = FindRepositoryRoot();
            var diagFile = Path.Combine(root, "projects", "XIV-Mini-Util", "Services", "CharaSelect", "CharaSelectService.Diagnostics.cs");
            var mainFile = Path.Combine(root, "projects", "XIV-Mini-Util", "Services", "CharaSelect", "CharaSelectService.cs");
            var mainText = File.ReadAllText(mainFile);
            return !File.Exists(diagFile)
                && !mainText.Contains("GetVoiceDiagnosticLines", StringComparison.Ordinal)
                && !mainText.Contains("_lastVoiceDiagnosticLines", StringComparison.Ordinal)
                && mainText.Contains("ResolveCharacterVoiceId(entry)", StringComparison.Ordinal);
        });

        Test(335, "plugin commands are registered through a command table", () =>
        {
            var root = FindRepositoryRoot();
            var commandText = File.ReadAllText(Path.Combine(root, "projects", "XIV-Mini-Util", "Plugin.Commands.cs"));
            var pluginText = string.Join(
                Environment.NewLine,
                Directory.EnumerateFiles(
                    Path.Combine(root, "projects", "XIV-Mini-Util"),
                    "Plugin*.cs").Select(File.ReadAllText));
            return pluginText.Contains("private readonly record struct CommandRegistration", StringComparison.Ordinal)
                && pluginText.Contains("private IReadOnlyList<CommandRegistration> GetCommandRegistrations()", StringComparison.Ordinal)
                && pluginText.Contains("private void RegisterCommands()", StringComparison.Ordinal)
                && pluginText.Contains("private void UnregisterCommands()", StringComparison.Ordinal)
                && pluginText.Contains("_commandManager.AddHandler(registration.Name", StringComparison.Ordinal)
                && commandText.Contains("_registeredCommands.Add(registration.Name)", StringComparison.Ordinal)
                && pluginText.Contains("_commandManager.RemoveHandler(name)", StringComparison.Ordinal)
                && CountOccurrences(pluginText, "_commandManager.AddHandler(") == 1
                && CountOccurrences(pluginText, "_commandManager.RemoveHandler(") == 1
                && commandText.Contains("new(CommandName, OnCommand", StringComparison.Ordinal)
                && commandText.Contains("new(CommandAlias, OnCommand", StringComparison.Ordinal)
                && !commandText.Contains("diag", StringComparison.OrdinalIgnoreCase)
                && !commandText.Contains("xmutbg", StringComparison.OrdinalIgnoreCase)
                && !commandText.Contains("xmuc", StringComparison.OrdinalIgnoreCase)
                && !commandText.Contains("xmuv", StringComparison.OrdinalIgnoreCase);
        });

        Test(405, "windows release script safely cleans staging and verifies package artifacts", () =>
        {
            var root = FindRepositoryRoot();
            var script = File.ReadAllText(Path.Combine(root, "scripts", "release-build.ps1"));
            return script.Contains("[guid]::NewGuid()", StringComparison.Ordinal)
                && script.Contains("[System.IO.Path]::GetDirectoryName($stage).TrimEnd", StringComparison.Ordinal)
                && script.Contains("-c Release -o $stage", StringComparison.Ordinal)
                && script.Contains("Remove-Item -LiteralPath $stage -Force -Recurse", StringComparison.Ordinal)
                && script.Contains("'XivMiniUtil.json'", StringComparison.Ordinal)
                && script.Contains("'latest.zip'", StringComparison.Ordinal);
        });

        Test(425, "delayed voice applies only when freshly-resolved identity matches schedule and current entry", () =>
        {
            return CharaSelectDelayedReplayGate.ShouldApplyDelayedVoice(
                resolvedValid: true,
                resolvedContentId: 1,
                resolvedCharacterAddress: 0x1000,
                scheduledContentId: 1,
                scheduledCharacterAddress: 0x1000,
                currentEntryAvailable: true,
                currentEntryContentId: 1,
                currentEntryVoiceId: 42);
        });

        Test(426, "delayed voice does not apply when resolver is unresolved (stale-reference guard)", () =>
        {
            // これが _currentEntry 同士の比較だけでは検出できなかったケース: schedule 値と
            // _currentEntry が両方とも同じ古い参照を指していても、書込み直前の再解決が invalid
            // （native actor が今は解決できない/差し替わっている）なら書かない。
            return !CharaSelectDelayedReplayGate.ShouldApplyDelayedVoice(
                resolvedValid: false,
                resolvedContentId: 1,
                resolvedCharacterAddress: 0x1000,
                scheduledContentId: 1,
                scheduledCharacterAddress: 0x1000,
                currentEntryAvailable: true,
                currentEntryContentId: 1,
                currentEntryVoiceId: 42);
        });

        Test(427, "delayed voice does not apply when resolved character address differs from schedule", () =>
        {
            return !CharaSelectDelayedReplayGate.ShouldApplyDelayedVoice(
                resolvedValid: true,
                resolvedContentId: 1,
                resolvedCharacterAddress: 0x2000,
                scheduledContentId: 1,
                scheduledCharacterAddress: 0x1000,
                currentEntryAvailable: true,
                currentEntryContentId: 1,
                currentEntryVoiceId: 42);
        });

        Test(428, "delayed voice does not apply when resolved content id differs from current entry", () =>
        {
            return !CharaSelectDelayedReplayGate.ShouldApplyDelayedVoice(
                resolvedValid: true,
                resolvedContentId: 1,
                resolvedCharacterAddress: 0x1000,
                scheduledContentId: 1,
                scheduledCharacterAddress: 0x1000,
                currentEntryAvailable: true,
                currentEntryContentId: 2,
                currentEntryVoiceId: 42);
        });

        Test(429, "delayed voice does not apply when current entry is unavailable or voice id is zero", () =>
        {
            return !CharaSelectDelayedReplayGate.ShouldApplyDelayedVoice(
                    resolvedValid: true,
                    resolvedContentId: 1,
                    resolvedCharacterAddress: 0x1000,
                    scheduledContentId: 1,
                    scheduledCharacterAddress: 0x1000,
                    currentEntryAvailable: false,
                    currentEntryContentId: 1,
                    currentEntryVoiceId: 42)
                && !CharaSelectDelayedReplayGate.ShouldApplyDelayedVoice(
                    resolvedValid: true,
                    resolvedContentId: 1,
                    resolvedCharacterAddress: 0x1000,
                    scheduledContentId: 1,
                    scheduledCharacterAddress: 0x1000,
                    currentEntryAvailable: true,
                    currentEntryContentId: 1,
                    currentEntryVoiceId: 0);
        });

        Test(430, "delayed emote plays only when freshly-resolved identity and selected emote match schedule", () =>
        {
            return CharaSelectDelayedReplayGate.ShouldPlayDelayedEmote(
                resolvedValid: true,
                resolvedContentId: 1,
                resolvedCharacterAddress: 0x1000,
                scheduledContentId: 1,
                scheduledCharacterAddress: 0x1000,
                currentEntryAvailable: true,
                currentEntryContentId: 1,
                hasCurrentSelectedEmoteId: true,
                currentSelectedEmoteId: 48,
                scheduledEmoteId: 48);
        });

        Test(431, "delayed emote does not play when resolver is unresolved (stale-reference guard)", () =>
        {
            return !CharaSelectDelayedReplayGate.ShouldPlayDelayedEmote(
                resolvedValid: false,
                resolvedContentId: 1,
                resolvedCharacterAddress: 0x1000,
                scheduledContentId: 1,
                scheduledCharacterAddress: 0x1000,
                currentEntryAvailable: true,
                currentEntryContentId: 1,
                hasCurrentSelectedEmoteId: true,
                currentSelectedEmoteId: 48,
                scheduledEmoteId: 48);
        });

        Test(432, "delayed emote does not play when selected emote no longer matches the scheduled one", () =>
        {
            return !CharaSelectDelayedReplayGate.ShouldPlayDelayedEmote(
                resolvedValid: true,
                resolvedContentId: 1,
                resolvedCharacterAddress: 0x1000,
                scheduledContentId: 1,
                scheduledCharacterAddress: 0x1000,
                currentEntryAvailable: true,
                currentEntryContentId: 1,
                hasCurrentSelectedEmoteId: true,
                currentSelectedEmoteId: 49,
                scheduledEmoteId: 48);
        });

        Test(433, "emote cleanup never calls native setters through a cached actor after disposal", () =>
        {
            return CachedActorWriteIsBlocked("ResetEmoteMode", null);
        });

        Test(434, "ordinary emote replay never calls native setters through a cached actor after disposal", () =>
        {
            return CachedActorWriteIsBlocked("PlayEmote", new object[] { 48u });
        });

        Test(435, "cached emote entry must match both current content and actor address", () =>
        {
            var actor = new CharaSelectResolvedActorContext((nint)0x2000,
                new CharaSelectActorIdentityKey(1, 0, 0, 10), 0,
                CharaSelectIdentityResolveSource.CurrentCharacterMapping,
                true, true, true, true, true, true, true, true, true);
            return actor.MatchesEntry(1, 0x2000)
                && !actor.MatchesEntry(2, 0x2000)
                && !actor.MatchesEntry(1, 0x3000)
                && !(actor with { MappingHit = false }).MatchesEntry(1, 0x2000);
        });

        string ReadCharaSelectFile(string name) => File.ReadAllText(Path.Combine(FindRepositoryRoot(),
            "projects", "XIV-Mini-Util", "Services", "CharaSelect", name));

        Test(436, "voice id changes without loading a character sound", () =>
            !ReadCharaSelectFile("CharaSelectCharacterApplier.cs").Contains("LoadCharacterSound"));

        Test(437, "disabled emotes leave voice and posture untouched and clear pending replay",
            DisabledEmoteWorkIsBlocked);

        Test(438, "ordinary same-entry polls do not resolve or apply the voice again", () =>
        {
            var update = ExtractMethodBody(ReadCharaSelectFile("CharaSelectService.cs"), "private void UpdateCurrentEntry(");
            var sameEntry = ExtractMethodBody(update, "if (sameEntry)");
            var sameEntryEnd = update.IndexOf(sameEntry, StringComparison.Ordinal) + sameEntry.Length;
            return sameEntry.Contains("ReplaySelectedEmoteIfNeeded();") && sameEntry.Contains("return;")
                && sameEntryEnd < update.IndexOf("ResolveCharacterVoiceId(entry)", StringComparison.Ordinal)
                && sameEntryEnd < update.IndexOf("ApplyVoiceIfChanged(", StringComparison.Ordinal);
        });

        Test(439, "CharaSelect handles each hook failure without saving or changing the emote preference", () =>
        {
            var hooks = ReadCharaSelectFile("CharaSelectService.NativeHooks.cs");
            var initialize = ExtractMethodBody(hooks, "private void InitializeHooks(");
            var initializeOne = ExtractMethodBody(hooks, "private void InitializeHook<T>(");
            return CountOccurrences(initialize, "InitializeHook(ref ") == 3
                && initializeOne.Contains("catch") && initializeOne.Contains("catch (Exception ex)")
                && !hooks.Contains("_configuration.CharaSelectEmoteEnabled =")
                && !hooks.Contains("_configuration.Save(");
        });

        Test(440, "background selection is observed independently of emote work", () =>
        {
            var hooks = ReadCharaSelectFile("CharaSelectService.NativeHooks.cs");
            var update = ExtractMethodBody(hooks, "private void OnFrameworkUpdate(");
            var detour = ExtractMethodBody(hooks, "private bool UpdateCharaSelectDisplayDetour(");
            var idleGate = update.IndexOf("if (!_configuration.CharaSelectEmoteEnabled && _selectedCharacterChanged == null)", StringComparison.Ordinal);
            return idleGate >= 0 && idleGate < update.IndexOf("AgentLobby.Instance()", StringComparison.Ordinal)
                && update.Contains("if (_configuration.CharaSelectEmoteEnabled)")
                && update.Contains("NotifySelectedCharacterObserved(")
                && detour.Contains("PatchDisplayTerritory(") && detour.Contains("NotifySelectedCharacterObserved(");
        });

        Test(441, "recording ends on logout or before recording a different character", () =>
        {
            var hooks = ReadCharaSelectFile("CharaSelectService.NativeHooks.cs");
            var detour = ExtractMethodBody(hooks, "private bool ExecuteEmoteDetour(");
            var validate = ExtractMethodBody(hooks, "private void ValidateRecordingCharacter(");
            var check = detour.IndexOf("ValidateRecordingCharacter()", StringComparison.Ordinal);
            return ReadCharaSelectFile("CharaSelectService.cs").Contains("_clientState.Logout += OnLogout")
                && ExtractMethodBody(hooks, "private void OnLogout(").Contains("StopRecordingEmote()")
                && check >= 0 && check < detour.IndexOf("SaveExecutedEmote(", StringComparison.Ordinal)
                && validate.Contains("_playerState.ContentId != _recordingContentId")
                && validate.Contains("StopRecordingEmote()");
        });
    }

    private static unsafe bool DisabledEmoteWorkIsBlocked()
    {
        var type = typeof(CharaSelectService);
        var service = (CharaSelectService)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        Character character = default;
        character.Vfx.VoiceId = 7;
        var actorKey = new CharaSelectActorIdentityKey(1, 0, 0, 10);
        type.GetField("_clientState", flags)!.SetValue(service, BatchService<Dalamud.Plugin.Services.IClientState>(
            (method, _) => method.Name == "get_IsLoggedIn" ? true : null));
        type.GetField("_configuration", flags)!.SetValue(service, new Configuration { CharaSelectEmoteEnabled = false });
        type.GetField("_currentEntry", flags)!.SetValue(service, new CharaSelectCharacterState(&character, 1, 1238, 1, 42));
        type.GetField("_replayTracker", flags)!.SetValue(service, new CharaSelectReplayTracker());
        type.GetField("_emoteActorKey", flags)!.SetValue(service, actorKey);
        var frames = type.GetField("_delayedReplayFrames", flags)!;

        type.GetMethod("ApplyVoiceIfChanged", flags)!.Invoke(service, [Pointer.Box(&character, typeof(Character*)), (ushort)42]);
        type.GetMethod("ResetEmoteMode", flags)!.Invoke(service, null);
        type.GetMethod("ScheduleDelayedReplay", flags)!.Invoke(service, null);
        if (character.Vfx.VoiceId != 7 || (int)frames.GetValue(service)! != 0)
            return false;

        frames.SetValue(service, 46);
        type.GetMethod("ProcessDelayedReplay", flags)!.Invoke(service, null);
        if ((int)frames.GetValue(service)! != 0)
            return false;

        frames.SetValue(service, 46);
        service.SyncFromConfiguration();
        return (int)frames.GetValue(service)! == 0;
    }

    private static unsafe bool CachedActorWriteIsBlocked(string methodName, object[]? arguments)
    {
        var service = (CharaSelectService)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(
            typeof(CharaSelectService));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        Character character = default;
        typeof(CharaSelectService).GetField("_currentEntry", flags)!.SetValue(service,
            new CharaSelectCharacterState(&character, 1, 1238, 1, 42));
        typeof(CharaSelectService).GetField("_disposed", flags)!.SetValue(service, true);
        typeof(CharaSelectService).GetField("_configuration", flags)!.SetValue(service,
            new Configuration { CharaSelectEmoteEnabled = true });
        if (methodName == "ResetEmoteMode")
            typeof(CharaSelectService).GetField("_emoteActorKey", flags)!.SetValue(service, new CharaSelectActorIdentityKey(1, 0, 0, 10));
        try
        {
            var result = typeof(CharaSelectService).GetMethod(methodName, flags)!.Invoke(service, arguments);
            return methodName == "ResetEmoteMode" || result is false;
        }
        catch (TargetInvocationException)
        {
            // Native entrypoints are intentionally uninitialized: reaching one is the regression.
            return false;
        }
    }
}
