using FFXIVClientStructs.FFXIV.Client.LayoutEngine;

namespace XivMiniUtil.Services.TitleBackground;

public sealed unsafe partial class TitleScreenBackgroundService
{
    private readonly TitleBackgroundCharaSelectSceneObjectSuppressionRuntimeState _charaSelectSceneObjectSuppression = new();
    private int _fruSuppressionSelectionChangePending;

    private void MaintainFruSceneObjectSuppression(TitleBackgroundScene scene)
    {
        if (!TitleBackgroundCharaSelectStaticAnchorLogic.TryAuthorize(scene, out _) || !CanWriteScene(scene))
            return;

        var rearm = Interlocked.Exchange(ref _fruSuppressionSelectionChangePending, 0) != 0;
        var state = _charaSelectSceneObjectSuppression;
        state.ArmForGeneration(scene.Generation, rearm);
        if (state.Completed)
            return;

        var world = LayoutWorld.Instance();
        var layout = world == null ? null : world->ActiveLayout;
        if (layout == null || !TitleBackgroundWriteGate.LayoutMatches(scene, layout->InitState,
                layout->TerritoryTypeId, layout->LayerFilterKey))
            return;

        state.BeginPass();
        SuppressSharedGroups(layout, state);
        state.EndPass();
        if (_devDiagnostics.IsEnabled && state.Completed)
            _devDiagnostics.Record("TitleBackground", $"fru-suppression {state.StopReason} writes={state.TotalWriteCalls}");
    }

    private static void SuppressSharedGroups(LayoutManager* activeLayout,
        TitleBackgroundCharaSelectSceneObjectSuppressionRuntimeState state)
    {
        if (!activeLayout->InstancesByType.TryGetValuePointer(InstanceType.SharedGroup, out var innerMap)
            || innerMap == null || innerMap->Value == null)
            return;

        foreach (var entry in *innerMap->Value)
        {
            var instance = entry.Item2.Value;
            if (instance == null)
                continue;

            try
            {
                var path = instance->GetPrimaryPath();
                if (!path.HasValue || !TitleBackgroundCharaSelectSceneObjectSuppressionLogic.ShouldSuppressSharedGroup(path.ToString()))
                    continue;

                state.ObserveMatch();
                // The next pass checks the realized state. A pass that writes cannot establish stability.
                if (instance->IsActive && state.TryConsumeWriteBudget(entry.Item1))
                    instance->SetActive(false);
            }
            catch (Exception)
            {
                state.MarkPassDirty();
            }
        }
    }
}
