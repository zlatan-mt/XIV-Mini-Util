using System.Numerics;
using XivMiniUtil.Services.TitleBackground;

namespace XivMiniUtil;

public sealed partial class Configuration
{
    // v0.4.4 used the same configuration version, so the old key identifies the legacy mode.
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LegacyTitleBackgroundRuntimeMode? TitleBackgroundRuntimeMode { get; set; }

    public bool TitleBackgroundOverrideEnabled { get; set; } = false;
    public string TitleBackgroundCharacterSelectOverrideCandidateId { get; set; } = string.Empty;
    public bool TitleBackgroundEnvironmentNoonEnabled { get; set; } = true;
    public bool TitleBackgroundEnvironmentClearSkyEnabled { get; set; } = true;
    public bool TitleBackgroundCharaSelectPlacementEnabled { get; set; } = false;
    public string TitleBackgroundCharaSelectPlacementCandidateId { get; set; } = string.Empty;
    public string TitleBackgroundCharaSelectActivePlacementCandidateId { get; set; } = string.Empty;
    public bool TitleBackgroundCharaSelectPlacementPositionCaptured { get; set; } = false;
    public float TitleBackgroundCharaSelectPlacementPositionX { get; set; } = 0f;
    public float TitleBackgroundCharaSelectPlacementPositionY { get; set; } = 0f;
    public float TitleBackgroundCharaSelectPlacementPositionZ { get; set; } = 0f;
    public float TitleBackgroundCharaSelectPlacementRotation { get; set; } = 0f;
    public bool TitleBackgroundElpisLayoutVerified { get; set; }
    public string TitleBackgroundTerritoryPath { get; set; } = string.Empty;
    public uint TitleBackgroundTerritoryTypeId { get; set; } = 0;
    public uint TitleBackgroundLayoutTerritoryTypeId { get; set; } = 0;
    public uint TitleBackgroundLayoutLayerFilterKey { get; set; } = 0;
    public float TitleBackgroundFovY { get; set; } = TitleBackgroundCameraMath.DefaultFovY;
    public bool TitleBackgroundCharaSelectViewEnabled { get; set; } = false;
    public string TitleBackgroundCharaSelectViewCandidateId { get; set; } = string.Empty;
    public float TitleBackgroundCharaSelectViewCameraX { get; set; } = 0f;
    public float TitleBackgroundCharaSelectViewCameraY { get; set; } = 0f;
    public float TitleBackgroundCharaSelectViewCameraZ { get; set; } = 0f;
    public float TitleBackgroundCharaSelectViewFocusX { get; set; } = 0f;
    public float TitleBackgroundCharaSelectViewFocusY { get; set; } = 0f;
    public float TitleBackgroundCharaSelectViewFocusZ { get; set; } = 0f;
    public float TitleBackgroundCharaSelectViewFovY { get; set; } = TitleBackgroundCameraMath.DefaultFovY;
    public bool TitleBackgroundCharaSelectViewPoseCaptured { get; set; } = false;
    public float TitleBackgroundCharaSelectViewDirH { get; set; } = 0f;
    public float TitleBackgroundCharaSelectViewDirV { get; set; } = 0f;
    public float TitleBackgroundCharaSelectViewDistance { get; set; } = 0f;
    public bool TitleBackgroundCharaSelectFacingCalibrationCaptured { get; set; } = false;
    public string TitleBackgroundCharaSelectFacingCalibrationCandidateId { get; set; } = string.Empty;
    public float TitleBackgroundCharaSelectFacingCalibrationOffset { get; set; } = 0f;
    public string TitleBackgroundCreateSceneSignature { get; set; } = TitleBackgroundKnownSignatures.CreateScene;
    public string TitleBackgroundLobbyUpdateSignature { get; set; } = TitleBackgroundKnownSignatures.LobbyUpdate;
    public string TitleBackgroundLoadLobbySceneSignature { get; set; } = TitleBackgroundKnownSignatures.LoadLobbyScene;
    public string TitleBackgroundLobbyCurrentMapSignature { get; set; } = TitleBackgroundKnownSignatures.LobbyCurrentMap;
    public string TitleBackgroundSetCameraCurveMidPointSignature { get; set; } = TitleBackgroundKnownSignatures.SetCameraCurveMidPoint;
    public string TitleBackgroundCalculateCameraCurveLowAndHighPointSignature { get; set; } = TitleBackgroundKnownSignatures.CalculateCameraCurveLowAndHighPoint;

    internal void ResetSavedCharaSelectView()
    {
        TitleBackgroundCharaSelectViewEnabled = false;
        TitleBackgroundCharaSelectViewPoseCaptured = false;
        TitleBackgroundCharaSelectViewCandidateId = string.Empty;
        TitleBackgroundCharaSelectViewDirH = 0;
        TitleBackgroundCharaSelectViewDirV = 0;
        TitleBackgroundCharaSelectViewDistance = 0;
        TitleBackgroundCharaSelectViewFovY = TitleBackgroundCameraMath.DefaultFovY;
        TitleBackgroundCharaSelectViewCameraX = 0;
        TitleBackgroundCharaSelectViewCameraY = 0;
        TitleBackgroundCharaSelectViewCameraZ = 0;
        TitleBackgroundCharaSelectViewFocusX = 0;
        TitleBackgroundCharaSelectViewFocusY = 0;
        TitleBackgroundCharaSelectViewFocusZ = 0;
        TitleBackgroundCharaSelectFacingCalibrationCaptured = false;
        TitleBackgroundCharaSelectFacingCalibrationCandidateId = string.Empty;
        TitleBackgroundCharaSelectFacingCalibrationOffset = 0;
    }

    internal void RestoreTitleBackground(Action<Configuration> restore)
    {
        var staged = (Configuration)MemberwiseClone();
        restore(staged);
        ApplyTitleBackgroundFrom(staged);
    }

    private void ApplyTitleBackgroundFrom(Configuration source)
    {
        TitleBackgroundRuntimeMode = source.TitleBackgroundRuntimeMode;
        TitleBackgroundOverrideEnabled = source.TitleBackgroundOverrideEnabled;
        TitleBackgroundCharacterSelectOverrideCandidateId = source.TitleBackgroundCharacterSelectOverrideCandidateId;
        TitleBackgroundEnvironmentNoonEnabled = source.TitleBackgroundEnvironmentNoonEnabled;
        TitleBackgroundEnvironmentClearSkyEnabled = source.TitleBackgroundEnvironmentClearSkyEnabled;
        TitleBackgroundCharaSelectPlacementEnabled = source.TitleBackgroundCharaSelectPlacementEnabled;
        TitleBackgroundCharaSelectPlacementCandidateId = source.TitleBackgroundCharaSelectPlacementCandidateId;
        TitleBackgroundCharaSelectActivePlacementCandidateId = source.TitleBackgroundCharaSelectActivePlacementCandidateId;
        TitleBackgroundCharaSelectPlacementPositionCaptured = source.TitleBackgroundCharaSelectPlacementPositionCaptured;
        TitleBackgroundCharaSelectPlacementPositionX = source.TitleBackgroundCharaSelectPlacementPositionX;
        TitleBackgroundCharaSelectPlacementPositionY = source.TitleBackgroundCharaSelectPlacementPositionY;
        TitleBackgroundCharaSelectPlacementPositionZ = source.TitleBackgroundCharaSelectPlacementPositionZ;
        TitleBackgroundCharaSelectPlacementRotation = source.TitleBackgroundCharaSelectPlacementRotation;
        TitleBackgroundElpisLayoutVerified = source.TitleBackgroundElpisLayoutVerified;
        TitleBackgroundTerritoryPath = source.TitleBackgroundTerritoryPath;
        TitleBackgroundTerritoryTypeId = source.TitleBackgroundTerritoryTypeId;
        TitleBackgroundLayoutTerritoryTypeId = source.TitleBackgroundLayoutTerritoryTypeId;
        TitleBackgroundLayoutLayerFilterKey = source.TitleBackgroundLayoutLayerFilterKey;
        TitleBackgroundFovY = source.TitleBackgroundFovY;
        TitleBackgroundCharaSelectViewEnabled = source.TitleBackgroundCharaSelectViewEnabled;
        TitleBackgroundCharaSelectViewCandidateId = source.TitleBackgroundCharaSelectViewCandidateId;
        TitleBackgroundCharaSelectViewCameraX = source.TitleBackgroundCharaSelectViewCameraX;
        TitleBackgroundCharaSelectViewCameraY = source.TitleBackgroundCharaSelectViewCameraY;
        TitleBackgroundCharaSelectViewCameraZ = source.TitleBackgroundCharaSelectViewCameraZ;
        TitleBackgroundCharaSelectViewFocusX = source.TitleBackgroundCharaSelectViewFocusX;
        TitleBackgroundCharaSelectViewFocusY = source.TitleBackgroundCharaSelectViewFocusY;
        TitleBackgroundCharaSelectViewFocusZ = source.TitleBackgroundCharaSelectViewFocusZ;
        TitleBackgroundCharaSelectViewFovY = source.TitleBackgroundCharaSelectViewFovY;
        TitleBackgroundCharaSelectViewPoseCaptured = source.TitleBackgroundCharaSelectViewPoseCaptured;
        TitleBackgroundCharaSelectViewDirH = source.TitleBackgroundCharaSelectViewDirH;
        TitleBackgroundCharaSelectViewDirV = source.TitleBackgroundCharaSelectViewDirV;
        TitleBackgroundCharaSelectViewDistance = source.TitleBackgroundCharaSelectViewDistance;
        TitleBackgroundCharaSelectFacingCalibrationCaptured = source.TitleBackgroundCharaSelectFacingCalibrationCaptured;
        TitleBackgroundCharaSelectFacingCalibrationCandidateId = source.TitleBackgroundCharaSelectFacingCalibrationCandidateId;
        TitleBackgroundCharaSelectFacingCalibrationOffset = source.TitleBackgroundCharaSelectFacingCalibrationOffset;
    }

    private bool NormalizeTitleBackgroundSettings()
    {
        var changed = false;
        if (TitleBackgroundRuntimeMode is { } legacyMode)
        {
            if (legacyMode is not (LegacyTitleBackgroundRuntimeMode.CharaSelectOnly
                or LegacyTitleBackgroundRuntimeMode.TitleAndCharaSelect))
            {
                TitleBackgroundOverrideEnabled = false;
                TitleBackgroundCharaSelectPlacementEnabled = false;
            }
            TitleBackgroundRuntimeMode = null;
            changed = true;
        }

        var candidateId = TitleBackgroundCharacterSelectOverrideCandidateRegistry.NormalizeId(
            TitleBackgroundCharacterSelectOverrideCandidateId);
        if (TitleBackgroundCharacterSelectOverrideCandidateId != candidateId)
        {
            TitleBackgroundCharacterSelectOverrideCandidateId = candidateId;
            changed = true;
        }

        // Old FRU configurations may predate the separate placement candidate key.
        var placementId = TitleBackgroundCharacterSelectOverrideCandidateRegistry.NormalizeId(
            TitleBackgroundCharaSelectPlacementCandidateId);
        if (placementId.Length == 0 && TitleBackgroundCharaSelectPlacementEnabled
            && candidateId == TitleBackgroundCharacterSelectOverrideCandidateRegistry.FruCandidateId)
            placementId = candidateId;
        if (TitleBackgroundCharaSelectPlacementCandidateId != placementId)
        {
            TitleBackgroundCharaSelectPlacementCandidateId = placementId;
            changed = true;
        }

        var activePlacementId = TitleBackgroundCharacterSelectOverrideCandidateRegistry.NormalizeId(
            TitleBackgroundCharaSelectActivePlacementCandidateId);
        if (activePlacementId.Length == 0 && TitleBackgroundCharaSelectPlacementEnabled)
            activePlacementId = placementId;
        if (TitleBackgroundCharaSelectActivePlacementCandidateId != activePlacementId)
        {
            TitleBackgroundCharaSelectActivePlacementCandidateId = activePlacementId;
            changed = true;
        }

        var viewId = TitleBackgroundCharacterSelectOverrideCandidateRegistry.NormalizeId(
            TitleBackgroundCharaSelectViewCandidateId);
        if (TitleBackgroundCharaSelectViewCandidateId != viewId)
        {
            TitleBackgroundCharaSelectViewCandidateId = viewId;
            changed = true;
        }

        var facingId = TitleBackgroundCharacterSelectOverrideCandidateRegistry.NormalizeId(
            TitleBackgroundCharaSelectFacingCalibrationCandidateId);
        if (TitleBackgroundCharaSelectFacingCalibrationCandidateId != facingId)
        {
            TitleBackgroundCharaSelectFacingCalibrationCandidateId = facingId;
            changed = true;
        }

        var position = new Vector3(TitleBackgroundCharaSelectPlacementPositionX,
            TitleBackgroundCharaSelectPlacementPositionY, TitleBackgroundCharaSelectPlacementPositionZ);
        if (!new TitleBackgroundPlacementPose(position, TitleBackgroundCharaSelectPlacementRotation).IsWithinWriteBounds)
        {
            TitleBackgroundCharaSelectPlacementPositionCaptured = false;
            TitleBackgroundCharaSelectPlacementPositionX = 0f;
            TitleBackgroundCharaSelectPlacementPositionY = 0f;
            TitleBackgroundCharaSelectPlacementPositionZ = 0f;
            TitleBackgroundCharaSelectPlacementRotation = 0f;
            changed = true;
        }

        var camera = new Vector3(TitleBackgroundCharaSelectViewCameraX, TitleBackgroundCharaSelectViewCameraY,
            TitleBackgroundCharaSelectViewCameraZ);
        var focus = new Vector3(TitleBackgroundCharaSelectViewFocusX, TitleBackgroundCharaSelectViewFocusY,
            TitleBackgroundCharaSelectViewFocusZ);
        if (!TitleBackgroundCameraMath.IsFiniteVector(camera) || !TitleBackgroundCameraMath.IsFiniteVector(focus))
        {
            TitleBackgroundCharaSelectViewCameraX = TitleBackgroundCharaSelectViewCameraY = TitleBackgroundCharaSelectViewCameraZ = 0f;
            TitleBackgroundCharaSelectViewFocusX = TitleBackgroundCharaSelectViewFocusY = TitleBackgroundCharaSelectViewFocusZ = 0f;
            changed = true;
        }

        var pose = new TitleBackgroundCameraPose(TitleBackgroundCharaSelectViewDirH,
            TitleBackgroundCharaSelectViewDirV, TitleBackgroundCharaSelectViewDistance, TitleBackgroundCharaSelectViewFovY);
        if (!pose.IsUsable && (TitleBackgroundCharaSelectViewPoseCaptured || pose.Distance != 0
            || pose.Yaw != 0 || pose.Pitch != 0 || !float.IsFinite(pose.FovY)))
        {
            TitleBackgroundCharaSelectViewPoseCaptured = false;
            TitleBackgroundCharaSelectViewDirH = TitleBackgroundCharaSelectViewDirV = TitleBackgroundCharaSelectViewDistance = 0f;
            TitleBackgroundCharaSelectViewFovY = TitleBackgroundCameraMath.DefaultFovY;
            changed = true;
        }

        if (!float.IsFinite(TitleBackgroundCharaSelectFacingCalibrationOffset))
        {
            TitleBackgroundCharaSelectFacingCalibrationCaptured = false;
            TitleBackgroundCharaSelectFacingCalibrationOffset = 0f;
            changed = true;
        }

        changed |= NormalizeSignature(TitleBackgroundCreateSceneSignature, TitleBackgroundKnownSignatures.CreateScene,
            value => TitleBackgroundCreateSceneSignature = value);
        changed |= NormalizeSignature(TitleBackgroundLobbyUpdateSignature, TitleBackgroundKnownSignatures.LobbyUpdate,
            value => TitleBackgroundLobbyUpdateSignature = value);
        changed |= NormalizeSignature(TitleBackgroundLoadLobbySceneSignature, TitleBackgroundKnownSignatures.LoadLobbyScene,
            value => TitleBackgroundLoadLobbySceneSignature = value);
        changed |= NormalizeSignature(TitleBackgroundLobbyCurrentMapSignature, TitleBackgroundKnownSignatures.LobbyCurrentMap,
            value => TitleBackgroundLobbyCurrentMapSignature = value);
        changed |= NormalizeSignature(TitleBackgroundSetCameraCurveMidPointSignature, TitleBackgroundKnownSignatures.SetCameraCurveMidPoint,
            value => TitleBackgroundSetCameraCurveMidPointSignature = value);
        changed |= NormalizeSignature(TitleBackgroundCalculateCameraCurveLowAndHighPointSignature,
            TitleBackgroundKnownSignatures.CalculateCameraCurveLowAndHighPoint, value => TitleBackgroundCalculateCameraCurveLowAndHighPointSignature = value);
        var fov = TitleBackgroundCameraMath.ClampFovY(TitleBackgroundFovY);
        if (TitleBackgroundFovY != fov)
        {
            TitleBackgroundFovY = fov;
            changed = true;
        }
        return changed;
    }

    private static bool NormalizeSignature(string? value, string known, Action<string> assign)
    {
        if (value == known)
            return false;

        assign(known);
        return true;
    }
}

[System.Text.Json.Serialization.JsonConverter(
    typeof(System.Text.Json.Serialization.JsonStringEnumConverter<LegacyTitleBackgroundRuntimeMode>))]
public enum LegacyTitleBackgroundRuntimeMode
{
    Disabled = 0,
    ResolveOnly = 1,
    CharaSelectOnly = 2,
    TitleAndCharaSelect = 3,
    HookProbe = 4,
}
