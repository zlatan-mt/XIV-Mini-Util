using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace XivMiniUtil.Services.TitleBackground;

internal readonly record struct TitleBackgroundCameraPose(float Yaw, float Pitch, float Distance, float FovY)
{
    public bool IsUsable => float.IsFinite(Yaw) && float.IsFinite(Pitch)
        && float.IsFinite(Distance) && Distance is > 0f and <= 1000f
        && float.IsFinite(FovY) && FovY is >= 0.01f and <= 180f;
}

public sealed unsafe partial class TitleScreenBackgroundService
{
    private TitleBackgroundCameraPose? _sceneCameraPose;
    private bool _replayingSavedView;
    private int _cameraAttempts;
    private int _cameraSettleFrames;
    private int _lastCameraApplyFrame;
    private int _lastCameraAttemptFrame;
    private int _frameworkFrame;

    private void ResetCamera()
    {
        _sceneCameraPose = null;
        _replayingSavedView = false;
        _cameraAttempts = _cameraSettleFrames = 0;
        _lastCameraApplyFrame = _lastCameraAttemptFrame = -1;
    }

    private void ArmCamera(TitleBackgroundScene scene)
    {
        _replayingSavedView = TryGetSavedCameraPose(scene.Candidate.Id, out var pose);
        if (_replayingSavedView)
            _sceneCameraPose = pose;
        else if (!scene.Candidate.ApprovedStaticAnchor.HasValue
            && !(scene.Candidate.RequiresSourceBackedLayout && HasSavedPlacement(scene.Candidate)))
            _sceneCameraPose = new TitleBackgroundCameraPose(0f, 0.15f, 2.6f,
                TitleBackgroundCameraMath.ClampFovY(_configuration.TitleBackgroundFovY));

        _cameraAttempts = 5;
        _cameraSettleFrames = 8;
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
            ResetCamera();
            RecordError(ex, "camera-replay");
        }
    }

    private void MaintainCamera(TitleBackgroundScene scene, nint self = 0)
    {
        if (_sceneCameraPose is not { IsUsable: true } pose || _cameraAttempts == 0
            || _cameraSettleFrames == 0 || _lastCameraApplyFrame == _frameworkFrame || !CanWriteScene(scene))
            return;

        var manager = CameraManager.Instance();
        var camera = manager == null ? null : manager->LobbyCamera;
        if (camera == null)
        {
            if (_lastCameraAttemptFrame != _frameworkFrame)
            {
                _lastCameraAttemptFrame = _frameworkFrame;
                _cameraAttempts--;
            }
            return;
        }
        if (self != 0 && self != (nint)camera)
            return;

        _lastCameraApplyFrame = _frameworkFrame;
        _cameraSettleFrames--;
        camera->DirH = pose.Yaw;
        camera->DirV = pose.Pitch;
        camera->Distance = pose.Distance;
        camera->InterpDistance = pose.Distance;
        camera->FoV = pose.FovY;
        if (_replayingSavedView && !scene.Candidate.ApprovedStaticAnchor.HasValue
            && _configuration.TitleBackgroundCharaSelectFacingCalibrationCaptured
            && _configuration.TitleBackgroundCharaSelectFacingCalibrationCandidateId == scene.Candidate.Id
            && _charaSelectService.TryResolveCurrentCharaSelectActor(out var actor) && actor.Valid)
        {
            var yaw = TitleBackgroundCameraMath.NormalizeRadians(pose.Yaw
                + _configuration.TitleBackgroundCharaSelectFacingCalibrationOffset);
            if (float.IsFinite(yaw))
                ((Character*)actor.CharacterAddress)->SetRotation(yaw);
        }
        if (_cameraSettleFrames == 7)
            RecordDevEvent(_replayingSavedView ? "saved-view-replayed" : "default-framing-applied");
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
