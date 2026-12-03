using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using XivMiniUtil.Services.CharaSelect;

namespace XivMiniUtil.Services.TitleBackground;

public sealed unsafe partial class TitleScreenBackgroundService
{
    private readonly TitleBackgroundCharaSelectPlacementRuntimeState _placement = new();
    private int _selectionChanged;

    private void OnCharaSelectSelectionChanged()
    {
        Interlocked.Exchange(ref _selectionChanged, 1);
        Interlocked.Exchange(ref _fruSuppressionSelectionChangePending, 1);
    }

    private TitleBackgroundPlacementPose ReadSavedPlacement()
        => new(new Vector3(_configuration.TitleBackgroundCharaSelectPlacementPositionX,
            _configuration.TitleBackgroundCharaSelectPlacementPositionY,
            _configuration.TitleBackgroundCharaSelectPlacementPositionZ),
            _configuration.TitleBackgroundCharaSelectPlacementRotation);

    private void MaintainPlacement(TitleBackgroundScene scene)
    {
        if (!_configuration.TitleBackgroundCharaSelectPlacementEnabled
            || _configuration.TitleBackgroundCharaSelectActivePlacementCandidateId != scene.Candidate.Id
            || (!scene.Candidate.ApprovedStaticAnchor.HasValue && !HasSavedPlacement(scene.Candidate)))
            return;

        if (Interlocked.Exchange(ref _selectionChanged, 0) != 0)
        {
            _placement.Reset();
            _fruFocus.Stop();
        }

        if (!_charaSelectService.TryResolveCurrentCharaSelectActor(out var actor) || !actor.Valid)
        {
            _placement.Observe(null);
            return;
        }

        if (!_placement.Matches(scene.Generation, actor.IdentityKey, actor.Source))
        {
            _placement.Begin(scene.Generation, actor.IdentityKey, actor.Source);
            _fruFocus.Stop();
        }

        if (_placement.Confirmed)
            return;

        var character = (Character*)actor.CharacterAddress;
        var naturalPose = new TitleBackgroundPlacementPose(character->Position, character->Rotation);
        if (!_placement.Observe(naturalPose))
            return;

        var isFru = TitleBackgroundCharaSelectStaticAnchorLogic.TryAuthorize(scene, out var anchor);
        if (!isFru && !HasSavedPlacement(scene.Candidate))
            return;

        var pose = isFru
            ? new TitleBackgroundPlacementPose(anchor, _configuration.TitleBackgroundCharaSelectPlacementCandidateId == scene.Candidate.Id
                ? _configuration.TitleBackgroundCharaSelectPlacementRotation : 0f)
            : ReadSavedPlacement();
        if (!pose.IsWithinWriteBounds || Volatile.Read(ref _selectionChanged) != 0 || !CanWriteScene(scene)
            || !_placement.TryConsumeWrite(scene.Generation, actor.IdentityKey, actor.Source))
            return;

        character->SetPosition(pose.Position.X, pose.Position.Y, pose.Position.Z);
        if (!TitleBackgroundCharaSelectPlacementLogic.IsPositionReadbackWithinEpsilon(pose.Position, character->Position))
        {
            RecordDevEvent("placement-position-readback-mismatch");
            return;
        }

        character->SetRotation(pose.Rotation);
        if (!TitleBackgroundCharaSelectPlacementLogic.IsRotationReadbackWithinEpsilon(pose.Rotation, character->Rotation))
        {
            RecordDevEvent("placement-rotation-readback-mismatch");
            return;
        }

        _placement.Confirm(pose);
        if (isFru)
            _fruFocus.Arm();
        RecordDevEvent(isFru ? "fru-placement-confirmed" : "elpis-placement-confirmed");
    }
}
