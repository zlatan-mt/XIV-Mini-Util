using System.Text.Json;
using Dalamud.Plugin.Services;

namespace XivMiniUtil.Services.TitleBackground;

internal static class TitleBackgroundLegacyRecovery
{
    internal const string FileName = "title-background-auto-check-recovery.json";

    internal static void Initialize(string directory, Configuration configuration, Action<bool> initialize,
        IPluginLog log)
    {
        configuration.EnsureSupportedVersion();
        var path = Path.Combine(directory, FileName);
        var recovered = false;
        try
        {
            using var journal = JsonDocument.Parse(File.ReadAllText(path));
            if (journal.RootElement.GetProperty("SchemaVersion").GetInt32() != 1)
                throw new JsonException("Unsupported title background recovery journal.");
            var settings = journal.RootElement.GetProperty("OriginalSettings");
            configuration.RestoreTitleBackground(staged => Restore(staged, settings));
            recovered = true;
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            initialize(false);
            return;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException
            or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            DisableOverride(configuration);
            log.Warning("Title background recovery could not be read ({0}).", ex.GetType().Name);
        }

        // Keep the journal available for retry until the restored configuration has been saved.
        try
        {
            initialize(recovered);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DisableOverride(configuration);
            log.Warning("Title background recovery could not be saved ({0}).", ex.GetType().Name);
            return;
        }

        if (!recovered)
            return;

        try
        {
            File.Move(path, path + $".migrated-{Guid.NewGuid():N}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warning("Title background recovery could not be archived ({0}).", ex.GetType().Name);
        }
    }

    private static void DisableOverride(Configuration configuration)
    {
        configuration.TitleBackgroundOverrideEnabled = false;
        configuration.TitleBackgroundCharaSelectPlacementEnabled = false;
    }

    private static void Restore(Configuration configuration, JsonElement settings)
    {
        configuration.TitleBackgroundOverrideEnabled = settings.GetProperty("OverrideEnabled").Deserialize<bool>();
        configuration.TitleBackgroundCharacterSelectOverrideCandidateId = settings.GetProperty("CandidateId").Deserialize<string>() ?? string.Empty;
        configuration.TitleBackgroundRuntimeMode = settings.GetProperty("RuntimeMode").Deserialize<LegacyTitleBackgroundRuntimeMode>();
        if (!Enum.IsDefined(configuration.TitleBackgroundRuntimeMode.Value))
            throw new JsonException("Invalid title background runtime mode.");
        configuration.TitleBackgroundTerritoryPath = Read<string>(settings, "TerritoryPath") ?? string.Empty;
        configuration.TitleBackgroundTerritoryTypeId = Read<uint>(settings, "TerritoryTypeId");
        configuration.TitleBackgroundLayoutTerritoryTypeId = Read<uint>(settings, "LayoutTerritoryTypeId");
        configuration.TitleBackgroundLayoutLayerFilterKey = Read<uint>(settings, "LayoutLayerFilterKey");
        configuration.TitleBackgroundCharaSelectPlacementEnabled = Read<bool>(settings, "CharaSelectPlacementEnabled");
        configuration.TitleBackgroundCharaSelectPlacementCandidateId = Read<string>(settings, "CharaSelectPlacementCandidateId") ?? string.Empty;
        configuration.TitleBackgroundCharaSelectPlacementPositionCaptured = Read<bool>(settings, "CharaSelectPlacementPositionCaptured");
        configuration.TitleBackgroundCharaSelectPlacementPositionX = Read<float>(settings, "CharaSelectPlacementPositionX");
        configuration.TitleBackgroundCharaSelectPlacementPositionY = Read<float>(settings, "CharaSelectPlacementPositionY");
        configuration.TitleBackgroundCharaSelectPlacementPositionZ = Read<float>(settings, "CharaSelectPlacementPositionZ");
        configuration.TitleBackgroundCharaSelectPlacementRotation = Read<float>(settings, "CharaSelectPlacementRotation");
        configuration.TitleBackgroundCharaSelectViewEnabled = Read<bool>(settings, "ViewEnabled");
        configuration.TitleBackgroundCharaSelectViewCandidateId = Read<string>(settings, "ViewCandidateId") ?? string.Empty;
        configuration.TitleBackgroundCharaSelectViewCameraX = Read<float>(settings, "ViewCameraX");
        configuration.TitleBackgroundCharaSelectViewCameraY = Read<float>(settings, "ViewCameraY");
        configuration.TitleBackgroundCharaSelectViewCameraZ = Read<float>(settings, "ViewCameraZ");
        configuration.TitleBackgroundCharaSelectViewFocusX = Read<float>(settings, "ViewFocusX");
        configuration.TitleBackgroundCharaSelectViewFocusY = Read<float>(settings, "ViewFocusY");
        configuration.TitleBackgroundCharaSelectViewFocusZ = Read<float>(settings, "ViewFocusZ");
        configuration.TitleBackgroundCharaSelectViewFovY = Read<float>(settings, "ViewFovY", TitleBackgroundCameraMath.DefaultFovY);
        configuration.TitleBackgroundCharaSelectViewPoseCaptured = Read<bool>(settings, "ViewPoseCaptured");
        configuration.TitleBackgroundCharaSelectViewDirH = Read<float>(settings, "ViewDirH");
        configuration.TitleBackgroundCharaSelectViewDirV = Read<float>(settings, "ViewDirV");
        configuration.TitleBackgroundCharaSelectViewDistance = Read<float>(settings, "ViewDistance");
        configuration.TitleBackgroundCharaSelectFacingCalibrationCaptured = Read<bool>(settings, "FacingCalibrationCaptured");
        configuration.TitleBackgroundCharaSelectFacingCalibrationCandidateId = Read<string>(settings, "FacingCalibrationCandidateId") ?? string.Empty;
        configuration.TitleBackgroundCharaSelectFacingCalibrationOffset = Read<float>(settings, "FacingCalibrationOffset");
        configuration.TitleBackgroundCharaSelectActivePlacementCandidateId = string.Empty;
        configuration.TitleBackgroundElpisLayoutVerified = false;
    }

    private static T? Read<T>(JsonElement settings, string key, T? fallback = default)
    {
        var value = settings.TryGetProperty(key, out var property) ? property.Deserialize<T>() : fallback;
        if (value is float number && !float.IsFinite(number))
            throw new JsonException("Invalid title background position or camera value.");
        return value;
    }
}
