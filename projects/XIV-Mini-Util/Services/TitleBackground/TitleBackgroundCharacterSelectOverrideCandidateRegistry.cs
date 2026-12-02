using System.Numerics;

namespace XivMiniUtil.Services.TitleBackground;

internal readonly record struct TitleBackgroundCharacterSelectOverrideCandidate(
    string Id, string DisplayName, string TerritoryPath, uint TerritoryId, uint LayerFilterKey,
    bool RequiresSourceBackedLayout = false, Vector3? ApprovedStaticAnchor = null,
    bool LayerFilterKeyExplicit = false);

internal static class TitleBackgroundCharacterSelectOverrideCandidateRegistry
{
    public const string DefaultCandidateId = "custom:n4f4";
    public const string ElpisCandidateId = "custom:elpis-flower-field";
    public const string FruCandidateId = "custom:fru-clear-stage";

    public static IReadOnlyList<TitleBackgroundCharacterSelectOverrideCandidate> All { get; } =
    [
        new(DefaultCandidateId, "イル・メグ", "ex3/01_nvt_n4/fld/n4f4/level/n4f4", 816, 51),
        new(ElpisCandidateId, "エルピスの花畑", "ex4/04_uvs_u5/fld/u5f2/level/u5f2", 960, 0,
            RequiresSourceBackedLayout: true),
        new(FruCandidateId, "FRU クリア後ステージ", "ex3/01_nvt_n4/goe/n4gw/level/n4gw", 1238, 0,
            ApprovedStaticAnchor: new Vector3(100f, 0f, 100f), LayerFilterKeyExplicit: true),
    ];

    public static string NormalizeId(string? id)
    {
        var normalized = id?.Trim().ToLowerInvariant() ?? string.Empty;
        return normalized == "custom:ultima-thule-elpis" ? ElpisCandidateId : normalized;
    }

    public static bool TryGet(string? id, out TitleBackgroundCharacterSelectOverrideCandidate candidate)
    {
        var normalized = NormalizeId(id);
        foreach (var item in All)
        {
            if (item.Id == normalized)
            {
                candidate = item;
                return true;
            }
        }

        candidate = default;
        return false;
    }
}
