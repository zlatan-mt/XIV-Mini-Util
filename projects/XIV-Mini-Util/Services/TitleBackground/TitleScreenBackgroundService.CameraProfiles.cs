using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace XivMiniUtil.Services.TitleBackground;

internal readonly record struct TitleBackgroundCameraPose(float Yaw, float Pitch, float Distance, float FovY)
{
    public bool IsUsable => float.IsFinite(Yaw) && float.IsFinite(Pitch)
        && float.IsFinite(Distance) && Distance is > 0f and <= 1000f
        && float.IsFinite(FovY) && FovY is >= 0.01f and <= 180f;
}

internal sealed class TitleBackgroundCameraReplay
{
    private int _attempts;
    private int _settleFrames;
    private int _lastApplyFrame;
    private int _lastAttemptFrame;
    private bool _stopped;
    public bool SavedViewApplied { get; set; }

    public void Reset()
    {
        _attempts = 5;
        _settleFrames = 8;
        _lastApplyFrame = _lastAttemptFrame = -1;
        SavedViewApplied = _stopped = false;
    }

    public void Stop() => _stopped = true;

    public bool CanApply(bool savedView, bool afterCurveOriginal, int frame)
        => !_stopped && (savedView ? afterCurveOriginal
            : _attempts > 0 && _settleFrames > 0 && _lastApplyFrame != frame);

    public void RecordMissingCamera(int frame)
    {
        if (_lastAttemptFrame == frame)
            return;
        _lastAttemptFrame = frame;
        _attempts--;
    }

    public bool RecordDefaultApplied(int frame)
    {
        _lastApplyFrame = frame;
        return --_settleFrames == 7;
    }

    public static float ResolveFacingOffset(string candidate, bool captured, string calibratedCandidate, float offset)
        => captured && candidate == calibratedCandidate && float.IsFinite(offset) ? offset : 0f;
}

public sealed unsafe partial class TitleScreenBackgroundService
{
    private readonly TitleBackgroundCameraReplay _cameraReplay = new();
    private TitleBackgroundCameraPose? _defaultCameraPose;
    private int _frameworkFrame;

    private void ResetCamera()
    {
        _defaultCameraPose = null;
        _cameraReplay.Reset();
    }

    private void ArmCamera(TitleBackgroundScene scene)
    {
        if (!scene.Candidate.ApprovedStaticAnchor.HasValue
            && !(scene.Candidate.RequiresSourceBackedLayout && HasSavedPlacement(scene.Candidate)))
            _defaultCameraPose = new TitleBackgroundCameraPose(0f, 0.15f, 2.6f,
                TitleBackgroundCameraMath.ClampFovY(_configuration.TitleBackgroundFovY));
    }

    private bool TryGetSavedCameraPose(string candidateId, out TitleBackgroundCameraPose pose)
    {
        pose = new TitleBackgroundCameraPose(_configuration.TitleBackgroundCharaSelectViewDirH,
            _configuration.TitleBackgroundCharaSelectViewDirV, _configuration.TitleBackgroundCharaSelectViewDistance,
            _configuration.TitleBackgroundCharaSelectViewFovY);
        return _configuration.TitleBackgroundCharaSelectViewEnabled
            && _configuration.TitleBackgroundCharaSelectViewPoseCaptured
            && _configuration.TitleBackgroundCharaSelectViewCandidateId == candidateId && pose.IsUsable;
    }

    private void TryMaintainCameraFromHook(TitleBackgroundScene scene, nint self = 0)
    {
        try
        {
            MaintainCamera(scene, self);
        }
        catch (Exception ex)
        {
            _cameraReplay.Stop();
            RecordError(ex, "camera-replay");
        }
    }

    private void MaintainCamera(TitleBackgroundScene scene, nint self = 0)
    {
        var savedView = TryGetSavedCameraPose(scene.Candidate.Id, out var savedPose);
        var selectedPose = savedView ? savedPose : _defaultCameraPose;
        if (selectedPose is not { IsUsable: true } pose
            || !_cameraReplay.CanApply(savedView, self != 0, _frameworkFrame) || !CanWriteScene(scene))
            return;

        var manager = CameraManager.Instance();
        var camera = manager == null ? null : manager->LobbyCamera;
        if (camera == null)
        {
            if (!savedView)
                _cameraReplay.RecordMissingCamera(_frameworkFrame);
            return;
        }
        if (self != 0 && self != (nint)camera)
            return;

        camera->DirH = pose.Yaw;
        camera->DirV = pose.Pitch;
        camera->Distance = pose.Distance;
        camera->InterpDistance = pose.Distance;
        camera->FoV = pose.FovY;
        if (savedView)
        {
            if (!scene.Candidate.ApprovedStaticAnchor.HasValue
                && _charaSelectService.TryResolveCurrentCharaSelectActor(out var actor) && actor.Valid)
            {
                var offset = TitleBackgroundCameraReplay.ResolveFacingOffset(scene.Candidate.Id,
                    _configuration.TitleBackgroundCharaSelectFacingCalibrationCaptured,
                    _configuration.TitleBackgroundCharaSelectFacingCalibrationCandidateId,
                    _configuration.TitleBackgroundCharaSelectFacingCalibrationOffset);
                var yaw = TitleBackgroundCameraMath.NormalizeRadians(pose.Yaw + offset);
                if (float.IsFinite(yaw))
                    ((Character*)actor.CharacterAddress)->SetRotation(yaw);
            }

            if (!_cameraReplay.SavedViewApplied)
                RecordDevEvent("saved-view-replayed");
            _cameraReplay.SavedViewApplied = true;
        }
        else if (_cameraReplay.RecordDefaultApplied(_frameworkFrame))
        {
            RecordDevEvent("default-framing-applied");
        }
    }

    internal bool IsCharaSelectViewCaptureAvailable()
        => _scene is { } scene && CanWriteScene(scene);

    internal bool HasSavedCharaSelectView()
        => _configuration.TitleBackgroundCharaSelectViewEnabled
            || _configuration.TitleBackgroundCharaSelectViewPoseCaptured
            || _configuration.TitleBackgroundCharaSelectFacingCalibrationCaptured;

    internal void ResetSavedCharaSelectView()
    {
        _configuration.ResetSavedCharaSelectView();
        ResetCamera();
        if (_scene.HasValue)
            _reloadRequested = true;
        _configuration.Save();
        RecordDevEvent("view-reset");
    }

    public bool TryCaptureCharaSelectViewFromCurrentCamera(out string status)
    {
        if (_scene is not { } scene || !CanWriteScene(scene))
        {
            status = "背景が表示されているキャラ選択画面で保存してください。";
            return false;
        }

        try
        {
            var manager = CameraManager.Instance();
            var lobbyCamera = manager == null ? null : manager->LobbyCamera;
            var camera = manager == null ? null : manager->GetActiveCamera();
            if (lobbyCamera != null && camera == &lobbyCamera->Camera)
            {
                var pose = new TitleBackgroundCameraPose(camera->DirH, camera->DirV, camera->Distance, camera->FoV);
                var position = camera->CameraBase.SceneCamera.Position;
                var focus = camera->CameraBase.SceneCamera.LookAtVector;
                if (pose.IsUsable && TitleBackgroundCameraMath.IsFiniteVector(position)
                    && TitleBackgroundCameraMath.IsFiniteVector(focus))
                {
                    _configuration.TitleBackgroundCharaSelectViewCandidateId = scene.Candidate.Id;
                    _configuration.TitleBackgroundCharaSelectViewDirH = pose.Yaw;
                    _configuration.TitleBackgroundCharaSelectViewDirV = pose.Pitch;
                    _configuration.TitleBackgroundCharaSelectViewDistance = pose.Distance;
                    _configuration.TitleBackgroundCharaSelectViewFovY = pose.FovY;
                    _configuration.TitleBackgroundCharaSelectViewCameraX = position.X;
                    _configuration.TitleBackgroundCharaSelectViewCameraY = position.Y;
                    _configuration.TitleBackgroundCharaSelectViewCameraZ = position.Z;
                    _configuration.TitleBackgroundCharaSelectViewFocusX = focus.X;
                    _configuration.TitleBackgroundCharaSelectViewFocusY = focus.Y;
                    _configuration.TitleBackgroundCharaSelectViewFocusZ = focus.Z;
                    _configuration.TitleBackgroundCharaSelectViewPoseCaptured = true;
                    _configuration.TitleBackgroundCharaSelectViewEnabled = true;
                    _configuration.Save();
                    RecordDevEvent("view-saved");
                    status = "構図を保存しました。次回から自動で再現します。";
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            RecordError(ex, "view-save");
        }

        status = "カメラ情報を取得できませんでした。";
        return false;
    }
}
