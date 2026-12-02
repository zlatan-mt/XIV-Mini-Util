using System.Numerics;

namespace XivMiniUtil.Services.TitleBackground;

internal static class TitleBackgroundCharaSelectStaticAnchorLogic
{
    public static bool TryAuthorize(TitleBackgroundScene scene, out Vector3 anchor)
    {
        var candidate = scene.Candidate;
        anchor = candidate.ApprovedStaticAnchor.GetValueOrDefault();
        return scene.Generation > 0
            && candidate.Id == TitleBackgroundCharacterSelectOverrideCandidateRegistry.FruCandidateId
            && candidate.TerritoryPath == "ex3/01_nvt_n4/goe/n4gw/level/n4gw"
            && candidate.TerritoryId == 1238 && candidate.LayerFilterKeyExplicit
            && scene.Layer == 0 && candidate.LayerFilterKey == 0
            && candidate.ApprovedStaticAnchor.HasValue && anchor == new Vector3(100f, 0f, 100f);
    }
}
