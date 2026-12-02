// Path: tools/CharaSelectLogicTests/Tests/ConfigurationTests.cs
// Description: Registers regression tests for the Configuration responsibility
// Reason: Keeps the former monolithic runner maintainable
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using System.Numerics;
using System.Text;
using System.Text.Json;
using XivMiniUtil;
using XivMiniUtil.Services.CharaSelect;
using XivMiniUtil.Services.Common;
using XivMiniUtil.Services.Market;
using XivMiniUtil.Services.Shop;
using XivMiniUtil.Services.TitleBackground;

internal static partial class TestRunner
{
    private static void AddConfigurationTests(List<LogicTestCase> tests)
    {
        void Test(int order, string name, Func<bool> assertion) =>
            tests.Add(new LogicTestCase(order, name, assertion));

        Test(7, "configuration apply from preserves top-level feature settings and clamps unsafe values", () =>
        {
            var target = new Configuration();
            var source = new Configuration
            {
                Version = -1,
                ShopSearchEchoEnabled = false,
                ShopSearchWindowEnabled = false,
                ShopSearchAutoTeleportEnabled = true,
                ShopSearchAreaPriority = [132, 128],
                ShopDataVerboseLogging = true,
                DevModeEnabled = true,
                UniversalisShowTopThreeListings = true,
                UniversalisSearchRegionWide = true,
                DesynthMinLevel = 2000,
                DesynthMaxLevel = -5,
                DesynthWarningThreshold = 0,
                DesynthTargetCount = 1200,
                NotificationRateLimitRetryMax = 99,
                DutyReadySoundDurationSeconds = 99,
                // 旧バージョン由来の空文字列signature（trim後も空白のみ）を模擬。
                // 通常経路（ReloadNativeIntegration, useKnownSignaturesForMissing=false）でも
                // resolverが「not-configured」で失敗しないよう、既知既定値へ補完される契約を固定する。
                TitleBackgroundCreateSceneSignature = "   ",
                TitleBackgroundLobbyUpdateSignature = "   ",
                TitleBackgroundLoadLobbySceneSignature = string.Empty,
                TitleBackgroundLobbyCurrentMapSignature = "   ",
                // 非空のカスタム値はtrimのみで既知既定値へ上書きされないことも同じ契約内で確認する。
                TitleBackgroundSetCameraCurveMidPointSignature = " custom-set-camera-curve-mid-point-sig ",
                TitleBackgroundCalculateCameraCurveLowAndHighPointSignature = string.Empty,
            };

            target.ApplyFrom(source);

            return target.Version == Configuration.CurrentVersion
                && !target.ShopSearchEchoEnabled
                && !target.ShopSearchWindowEnabled
                && target.ShopSearchAutoTeleportEnabled
                && target.ShopSearchAreaPriority.SequenceEqual(new uint[] { 132, 128 })
                && target.ShopDataVerboseLogging
                && target.DevModeEnabled
                && target.UniversalisShowTopThreeListings
                && target.UniversalisSearchRegionWide
                && target.DesynthMinLevel == 1
                && target.DesynthMaxLevel == 999
                && target.DesynthWarningThreshold == 1
                && target.DesynthTargetCount == 999
                && target.NotificationRateLimitRetryMax == 10
                && target.DutyReadySoundDurationSeconds == 30
                && target.TitleBackgroundCreateSceneSignature == TitleBackgroundKnownSignatures.CreateScene
                && target.TitleBackgroundLobbyUpdateSignature == TitleBackgroundKnownSignatures.LobbyUpdate
                && target.TitleBackgroundLoadLobbySceneSignature == TitleBackgroundKnownSignatures.LoadLobbyScene
                && target.TitleBackgroundLobbyCurrentMapSignature == TitleBackgroundKnownSignatures.LobbyCurrentMap
                && target.TitleBackgroundSetCameraCurveMidPointSignature == "custom-set-camera-curve-mid-point-sig"
                && target.TitleBackgroundCalculateCameraCurveLowAndHighPointSignature == TitleBackgroundKnownSignatures.CalculateCameraCurveLowAndHighPoint;
        });

        Test(359, "configuration chara select view fields persist as top-level json", () =>
        {
            var configuration = new Configuration
            {
                TitleBackgroundCharaSelectViewEnabled = true,
                TitleBackgroundCharaSelectViewCandidateId = "custom:n4f4",
                TitleBackgroundCharaSelectViewCameraX = 1.5f,
                TitleBackgroundCharaSelectViewFocusZ = -2.5f,
                TitleBackgroundCharaSelectViewFovY = 0.9f,
            };
            var json = JsonSerializer.Serialize(configuration);
            var restored = JsonSerializer.Deserialize<Configuration>(json);
            return json.Contains("\"TitleBackgroundCharaSelectViewEnabled\"", StringComparison.Ordinal)
                && restored!.TitleBackgroundCharaSelectViewEnabled
                && restored.TitleBackgroundCharaSelectViewCandidateId == "custom:n4f4"
                && Math.Abs(restored.TitleBackgroundCharaSelectViewCameraX - 1.5f) < 0.0001f
                && Math.Abs(restored.TitleBackgroundCharaSelectViewFocusZ - (-2.5f)) < 0.0001f;
        });

        Test(439, "configuration environment noon override flag defaults true and persists as top-level json", () =>
        {
            var defaultConfiguration = new Configuration();
            var configuration = new Configuration
            {
                TitleBackgroundEnvironmentNoonEnabled = false,
            };

            var json = JsonSerializer.Serialize(configuration);
            var restored = JsonSerializer.Deserialize<Configuration>(json);

            return defaultConfiguration.TitleBackgroundEnvironmentNoonEnabled
                && json.Contains("\"TitleBackgroundEnvironmentNoonEnabled\"", StringComparison.Ordinal)
                && restored != null
                && !restored.TitleBackgroundEnvironmentNoonEnabled;
        });

        Test(443, "configuration environment clear-sky override flag defaults true and persists as top-level json", () =>
        {
            var defaultConfiguration = new Configuration();
            var configuration = new Configuration
            {
                TitleBackgroundEnvironmentClearSkyEnabled = false,
            };

            var json = JsonSerializer.Serialize(configuration);
            var restored = JsonSerializer.Deserialize<Configuration>(json);

            return defaultConfiguration.TitleBackgroundEnvironmentClearSkyEnabled
                && json.Contains("\"TitleBackgroundEnvironmentClearSkyEnabled\"", StringComparison.Ordinal)
                && restored != null
                && !restored.TitleBackgroundEnvironmentClearSkyEnabled;
        });

        Test(694, "configuration ignores legacy checklist settings", () =>
        {
            const string json = """
                {
                  "Version": 7,
                  "ShopSearchEchoEnabled": false,
                  "ChecklistFeatureEnabled": true,
                  "ChecklistDiscordNotificationEnabled": true,
                  "ChecklistWeeklyResetDay": 2,
                  "ChecklistItems": [{ "Title": "Daily" }],
                  "ChecklistDisabledItemIds": []
                }
                """;

            var restored = JsonSerializer.Deserialize<Configuration>(json);
            var dalamudConfig = Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>(json);

            return restored is { ShopSearchEchoEnabled: false, DevModeEnabled: false }
                && dalamudConfig is { ShopSearchEchoEnabled: false, DevModeEnabled: false }
                && !JsonSerializer.Serialize(restored).Contains("Checklist", StringComparison.Ordinal)
                && !Newtonsoft.Json.JsonConvert.SerializeObject(dalamudConfig).Contains("Checklist", StringComparison.Ordinal);
        });

        Test(695, "dev diagnostics defaults off and drops events while off", () =>
        {
            var config = new Configuration();
            var diagnostics = new DevDiagnosticsService(config);
            diagnostics.Record("Test", "disabled");
            return !config.DevModeEnabled
                && !diagnostics.IsEnabled
                && diagnostics.EventCount == 0
                && diagnostics.BuildSnapshotText("test build").Contains("DevMode: OFF", StringComparison.Ordinal);
        });

        Test(696, "dev diagnostics keeps the latest 200 events in recording order", () =>
        {
            var diagnostics = new DevDiagnosticsService(new Configuration { DevModeEnabled = true });
            for (var index = 0; index <= 200; index++)
            {
                diagnostics.Record("Test", $"event-{index:D3}");
            }

            var snapshot = diagnostics.BuildSnapshotText("test build");
            var first = snapshot.IndexOf("event-001", StringComparison.Ordinal);
            var last = snapshot.IndexOf("event-200", StringComparison.Ordinal);
            var correct = diagnostics.IsEnabled
                && diagnostics.EventCount == 200
                && !snapshot.Contains("event-000", StringComparison.Ordinal)
                && first >= 0 && last > first;

            diagnostics.Clear();
            return correct && diagnostics.EventCount == 0;
        });

        Test(697, "dev diagnostics masks webhook URLs and credentials in snapshots", () =>
        {
            const string webhook = "https://discord.com/api/webhooks/000/fake-webhook";
            var diagnostics = new DevDiagnosticsService(new Configuration { DevModeEnabled = true });
            diagnostics.Record("Test", $"endpoint={webhook} Authorization: Bearer fake-bearer");

            var snapshot = diagnostics.BuildSnapshotText("test build", [("Token", "fake-state-token")]);
            return snapshot.Contains("DevMode: ON", StringComparison.Ordinal)
                && snapshot.Contains("[redacted]", StringComparison.Ordinal)
                && !snapshot.Contains("discord.com/api/webhooks/", StringComparison.Ordinal)
                && !snapshot.Contains("fake-webhook", StringComparison.Ordinal)
                && !snapshot.Contains("fake-bearer", StringComparison.Ordinal)
                && !snapshot.Contains("fake-state-token", StringComparison.Ordinal);
        });

        Test(698, "dev diagnostics saves and replaces a single snapshot file", () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), $"xmu-diagnostics-test-{Guid.NewGuid():N}");
            try
            {
                var diagnostics = new DevDiagnosticsService(new Configuration { DevModeEnabled = true });
                diagnostics.Record("Test", "first event");
                diagnostics.SaveSnapshot(directory, "first build", null, out var firstPath);
                diagnostics.Clear();
                var text = diagnostics.SaveSnapshot(directory, "second build", [("State", "Ready")], out var latestPath);

                return firstPath == latestPath
                    && Path.GetFileName(latestPath) == "dev-diagnostics-latest.txt"
                    && Directory.GetFiles(directory).Length == 1
                    && File.ReadAllText(latestPath) == text
                    && text.Contains("second build", StringComparison.Ordinal)
                    && text.Contains("State: Ready", StringComparison.Ordinal)
                    && !text.Contains("first event", StringComparison.Ordinal);
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    foreach (var file in Directory.EnumerateFiles(directory))
                    {
                        File.Delete(file);
                    }
                    Directory.Delete(directory);
                }
            }
        });

        Test(722, "Dalamud loads old FRU, CharaSelect and submarine settings with retired keys mixed in", () =>
        {
            var settings = Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>(LegacyFruConfig)!;
            settings.Initialize(null!);
            var rewritten = Newtonsoft.Json.JsonConvert.SerializeObject(settings);
            return RestoredLegacySettings(settings)
                && !rewritten.Contains("TitleBackgroundPhase2MExperimentalApplyMode")
                && !rewritten.Contains("TitleBackgroundV2Enabled")
                && !rewritten.Contains("CharaSelectSceneCompositionEnabled")
                && !rewritten.Contains("TitleBackgroundFixOnFocusAnchorOverrideEnabled");
        });

        Test(723, "legacy base64 import restores the same FRU, emote and submarine settings", () =>
        {
            var json = "{\"Version\":1,\"Config\":" + LegacyFruConfig + "}";
            var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
            var target = new Configuration();
            if (!target.TryParseImport(payload, out var imported, out _))
                return false;
            target.ApplyFrom(imported);
            return RestoredLegacySettings(target);
        });

        Test(724, "unsafe saved pose and placement are cleared during initialization", () =>
        {
            var settings = new Configuration
            {
                TitleBackgroundCharaSelectViewEnabled = true,
                TitleBackgroundCharaSelectViewPoseCaptured = true,
                TitleBackgroundCharaSelectViewDirH = float.NaN,
                TitleBackgroundCharaSelectViewDistance = 3,
                TitleBackgroundCharaSelectPlacementPositionCaptured = true,
                TitleBackgroundCharaSelectPlacementRotation = float.PositiveInfinity,
            };
            settings.Initialize(null!);
            return !settings.TitleBackgroundCharaSelectViewPoseCaptured
                && !settings.TitleBackgroundCharaSelectPlacementPositionCaptured
                && settings.TitleBackgroundCharaSelectPlacementRotation == 0
                && JsonSerializer.Serialize(settings).Length > 0;
        });
    }

    private const string LegacyFruConfig = """
        {
          "Version": 7,
          "TitleBackgroundOverrideEnabled": true,
          "TitleBackgroundCharacterSelectOverrideCandidateId": "custom:fru-clear-stage",
          "TitleBackgroundCharaSelectPlacementEnabled": true,
          "TitleBackgroundEnvironmentNoonEnabled": true,
          "TitleBackgroundEnvironmentClearSkyEnabled": true,
          "TitleBackgroundCharaSelectViewEnabled": true,
          "TitleBackgroundCharaSelectViewCandidateId": "custom:fru-clear-stage",
          "TitleBackgroundCharaSelectViewPoseCaptured": true,
          "TitleBackgroundCharaSelectViewDirH": 0.5,
          "TitleBackgroundCharaSelectViewDirV": 0.25,
          "TitleBackgroundCharaSelectViewDistance": 3,
          "TitleBackgroundCharaSelectViewFovY": 0.8,
          "TitleBackgroundV2Enabled": true,
          "TitleBackgroundSelectedPresetId": "old preset",
          "TitleBackgroundPhase2MExperimentalApplyMode": 3,
          "TitleBackgroundFixOnFocusAnchorOverrideEnabled": true,
          "TitleBackgroundCharaSelectAnchorWorldExperimentalEnabled": true,
          "TitleBackgroundManualCandidateSlot1TerritoryTypeId": 999,
          "TitleBackgroundSettingsDisplayMode": "Developer",
          "CharaSelectSceneCompositionEnabled": true,
          "CharaSelectPrefetchEnabled": true,
          "CharaSelectEmoteEnabled": true,
          "CharaSelectSelectedEmotes": {"42": 77},
          "CharaSelectEmotePresets": {"42": [76, 77]},
          "CharaSelectActiveEmotePresetIndexes": {"42": 1},
          "CharaSelectLastRecordedEmotes": {"42": 78},
          "SubmarineTrackerEnabled": false,
          "SubmarineNotificationEnabled": true,
          "ShopSearchEchoEnabled": false
        }
        """;

    private static bool RestoredLegacySettings(Configuration settings)
        => settings.TitleBackgroundOverrideEnabled
            && settings.TitleBackgroundCharacterSelectOverrideCandidateId == "custom:fru-clear-stage"
            && settings.TitleBackgroundCharaSelectPlacementEnabled
            && settings.TitleBackgroundCharaSelectPlacementCandidateId == "custom:fru-clear-stage"
            && settings.TitleBackgroundEnvironmentNoonEnabled && settings.TitleBackgroundEnvironmentClearSkyEnabled
            && settings.TitleBackgroundCharaSelectViewEnabled && settings.TitleBackgroundCharaSelectViewPoseCaptured
            && settings.TitleBackgroundCharaSelectViewCandidateId == "custom:fru-clear-stage"
            && settings.TitleBackgroundCharaSelectViewDirH == 0.5f && settings.TitleBackgroundCharaSelectViewDistance == 3
            && settings.CharaSelectEmoteEnabled && settings.CharaSelectSelectedEmotes[42] == 77
            && settings.CharaSelectEmotePresets[42].SequenceEqual(new uint[] { 76, 77 })
            && settings.CharaSelectActiveEmotePresetIndexes[42] == 1 && settings.CharaSelectLastRecordedEmotes[42] == 78
            && !settings.SubmarineTrackerEnabled && settings.SubmarineNotificationEnabled && !settings.ShopSearchEchoEnabled;
}
