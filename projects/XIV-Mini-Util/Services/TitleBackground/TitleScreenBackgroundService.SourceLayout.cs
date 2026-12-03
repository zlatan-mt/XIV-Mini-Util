using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Lumina.Excel.Sheets;

namespace XivMiniUtil.Services.TitleBackground;

public sealed unsafe partial class TitleScreenBackgroundService
{
    private void CaptureElpisLayout(TitleBackgroundCharacterSelectOverrideCandidate candidate)
    {
        if (!candidate.RequiresSourceBackedLayout || !_clientState.IsLoggedIn
            || _clientState.TerritoryType != candidate.TerritoryId)
            return;

        try
        {
            var row = _dataManager.GetExcelSheet<TerritoryType>().GetRow(candidate.TerritoryId);
            var world = LayoutWorld.Instance();
            var layout = world == null ? null : world->ActiveLayout;
            if (layout == null || layout->InitState != 7 || layout->TerritoryTypeId != candidate.TerritoryId
                || !string.Equals(TitleBackgroundPathHelper.NormalizeTerritoryPathInput(row.Bg.ToString()),
                    candidate.TerritoryPath, StringComparison.OrdinalIgnoreCase))
                return;

            _configuration.TitleBackgroundTerritoryPath = candidate.TerritoryPath;
            _configuration.TitleBackgroundTerritoryTypeId = candidate.TerritoryId;
            _configuration.TitleBackgroundLayoutTerritoryTypeId = layout->TerritoryTypeId;
            _configuration.TitleBackgroundLayoutLayerFilterKey = layout->LayerFilterKey;
            _configuration.TitleBackgroundElpisLayoutVerified = true;
            RecordDevEvent("elpis-layout-captured");
        }
        catch (Exception ex)
        {
            RecordError(ex, "elpis-layout");
        }
    }

    private bool TryResolveLayer(TitleBackgroundCharacterSelectOverrideCandidate candidate, out uint layer)
    {
        layer = candidate.LayerFilterKey;
        if (!candidate.RequiresSourceBackedLayout)
            return true;
        if (HasSavedSourceLayout(candidate)
            && (_configuration.TitleBackgroundElpisLayoutVerified
                || _configuration.TitleBackgroundCharaSelectPlacementEnabled && HasSavedPlacement(candidate)))
        {
            layer = _configuration.TitleBackgroundLayoutLayerFilterKey;
            return true;
        }
        return false;
    }

    private bool HasSavedSourceLayout(TitleBackgroundCharacterSelectOverrideCandidate candidate)
        => candidate.RequiresSourceBackedLayout
            && _configuration.TitleBackgroundTerritoryTypeId == candidate.TerritoryId
            && _configuration.TitleBackgroundLayoutTerritoryTypeId == candidate.TerritoryId
            && string.Equals(TitleBackgroundPathHelper.NormalizeTerritoryPathInput(_configuration.TitleBackgroundTerritoryPath),
                candidate.TerritoryPath, StringComparison.OrdinalIgnoreCase);

    private bool HasSavedPlacement(TitleBackgroundCharacterSelectOverrideCandidate candidate)
        => HasSavedSourceLayout(candidate)
            && _configuration.TitleBackgroundCharaSelectPlacementCandidateId == candidate.Id
            && _configuration.TitleBackgroundCharaSelectPlacementPositionCaptured
            && ReadSavedPlacement().IsWithinWriteBounds;

    private static bool IsActiveLayout(TitleBackgroundScene scene)
    {
        var world = LayoutWorld.Instance();
        var layout = world == null ? null : world->ActiveLayout;
        return layout != null && TitleBackgroundWriteGate.LayoutMatches(
            scene, layout->InitState, layout->TerritoryTypeId, layout->LayerFilterKey);
    }
}
