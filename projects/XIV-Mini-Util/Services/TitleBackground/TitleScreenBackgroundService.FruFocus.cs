using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using ClientVector3 = FFXIVClientStructs.FFXIV.Common.Math.Vector3;

namespace XivMiniUtil.Services.TitleBackground;

internal sealed class TitleBackgroundFruFocusState
{
    internal const int AttemptBudget = 120;
    private int _remaining;
    public bool Pending => _remaining > 0;

    public void Arm() => _remaining = AttemptBudget;
    public void Stop() => _remaining = 0;

    public bool TrySynchronize(ref ClientVector3 focus, Vector3? drawPosition, Vector3 placedPosition)
    {
        if (!Pending)
            return false;

        _remaining--;
        var epsilon = TitleBackgroundCharaSelectPlacementLogic.CapturePositionEpsilon;
        if (!TitleBackgroundCameraMath.IsFiniteVector(focus)
            || drawPosition is not { } draw
            || !TitleBackgroundCameraMath.IsFiniteVector(draw)
            || !TitleBackgroundCameraMath.IsFiniteVector(placedPosition)
            || MathF.Abs(placedPosition.X - draw.X) > epsilon
            || MathF.Abs(placedPosition.Z - draw.Z) > epsilon)
            return false;

        Stop();
        // FRU's native height curve still controls Y. Only the confirmed draw X/Z is synchronized.
        if (MathF.Abs(focus.X - draw.X) <= epsilon && MathF.Abs(focus.Z - draw.Z) <= epsilon)
            return false;
        focus.X = draw.X;
        focus.Z = draw.Z;
        return true;
    }
}

public sealed unsafe partial class TitleScreenBackgroundService
{
    private readonly TitleBackgroundFruFocusState _fruFocus = new();

    private void TrySynchronizeFruFocusAfterCurveOriginal(TitleBackgroundScene scene, nint self)
    {
        if (!_fruFocus.Pending || !_placement.Confirmed || Volatile.Read(ref _selectionChanged) != 0
            || !_configuration.TitleBackgroundCharaSelectPlacementEnabled
            || _configuration.TitleBackgroundCharaSelectActivePlacementCandidateId != scene.Candidate.Id
            || !CanWriteScene(scene)
            || !TitleBackgroundCharaSelectStaticAnchorLogic.TryAuthorize(scene, out _)
            || !_charaSelectService.TryResolveCurrentCharaSelectActor(out var actor) || !actor.Valid
            || !_placement.Matches(scene.Generation, actor.IdentityKey, actor.Source))
            return;

        var manager = CameraManager.Instance();
        if (manager == null || manager->LobbyCamera == null || (nint)manager->LobbyCamera != self)
            return;

        var character = (Character*)actor.CharacterAddress;
        Vector3? draw = actor.DrawReady && character->DrawObject != null && float.IsFinite(character->Rotation)
            ? (Vector3)character->DrawObject->Position : null;
        if (_fruFocus.TrySynchronize(ref manager->LobbyCamera->Camera.CameraBase.SceneCamera.LookAtVector,
                draw, _placement.LastPlacement.Position))
            RecordDevEvent("fru-focus-synchronized");
    }
}
