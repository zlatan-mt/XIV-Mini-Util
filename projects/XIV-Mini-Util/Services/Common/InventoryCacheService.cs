// Path: projects/XIV-Mini-Util/Services/Common/InventoryCacheService.cs
// Description: ホームタブ用のインベントリ集計キャッシュ
// Reason: UI描画時の毎フレーム再計算を避けるため
using Dalamud.Plugin.Services;
using XivMiniUtil;
using XivMiniUtil.Models.Common;
using XivMiniUtil.Models.Desynth;

namespace XivMiniUtil.Services.Common;

public sealed class InventoryCacheService
{
    private readonly InventoryService _inventoryService;
    private readonly IPluginLog _pluginLog;

    private InventoryPreviewSnapshot _snapshot = InventoryPreviewSnapshot.Empty;
    private DesynthPreviewRequest? _lastRequest;
    private volatile bool _dirty = true;
    private bool _wasLoggedIn;
    private long _refreshAfter;
    private bool _lastMateria;
    private bool _lastDesynth;

    public InventoryCacheService(InventoryService inventoryService, IPluginLog pluginLog)
    {
        _inventoryService = inventoryService;
        _pluginLog = pluginLog;
    }

    public InventoryPreviewSnapshot GetSnapshot(DesynthPreviewRequest request, bool materia, bool desynth, bool forceRefresh = false)
    {
        var loggedIn = _inventoryService.IsPlayerLoggedIn;
        var now = Environment.TickCount64;
        if (forceRefresh || _dirty || _wasLoggedIn != loggedIn || _lastRequest?.Equals(request) != true
            || materia != _lastMateria || desynth != _lastDesynth
            || (loggedIn && (materia || desynth) && now >= _refreshAfter))
        {
            _dirty = false;
            _wasLoggedIn = loggedIn;
            _refreshAfter = now + 1_000;
            _lastMateria = materia;
            _lastDesynth = desynth;
            Refresh(request, materia, desynth);
        }

        return _snapshot;
    }

    public void MarkDirty()
    {
        _dirty = true;
    }

    private void Refresh(DesynthPreviewRequest request, bool materia, bool desynth)
    {
        _lastRequest = request;
        try
        {
            _snapshot = _inventoryService.ScanPreview(request, materia, desynth);
        }
        catch (Exception ex)
        {
            _pluginLog.Error(ex, "インベントリ集計の更新に失敗しました。");
            _snapshot = InventoryPreviewSnapshot.Empty;
        }
    }
}
