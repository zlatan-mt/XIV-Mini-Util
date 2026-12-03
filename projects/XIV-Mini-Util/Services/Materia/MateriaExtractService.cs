// Path: projects/XIV-Mini-Util/Services/MateriaExtractService.cs
// Description: スピリットボンド100%のアイテムを検出して精製を自動実行する
// Reason: マテリア精製処理をUIから分離し、安全に状態管理するため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/InventoryService.cs, projects/XIV-Mini-Util/Services/GameUiService.cs, projects/XIV-Mini-Util/Windows/MainWindow.cs
using System.Threading;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using XivMiniUtil;
using XivMiniUtil.Models.Common;
using XivMiniUtil.Services.Common;

namespace XivMiniUtil.Services.Materia;

public sealed class MateriaExtractService : IDisposable
{
    private readonly IFramework _framework;
    private readonly ICondition _condition;
    private readonly IPluginLog _pluginLog;
    private readonly InventoryService _inventoryService;
    private readonly GameUiService _gameUiService;
    private readonly Configuration _configuration;
    private readonly AddonStateTracker _addonStateTracker;

    private const long _scanInterval = 2_000;
    private const long _cooldownInterval = 1_000;
    private const long _failureBackoffInterval = 10_000;
    private const long _dialogOpenTimeout = 4_000;
    private const int MaxConsecutiveUiFailures = 3;

    private long _nextActionAt;
    private long _dialogExpectedBy;
    private long _resultExpectedBy;
    private bool _waitingForResult;
    private ExtractState _state = ExtractState.Disabled;
    private InventoryItemInfo? _currentItem;
    private long _scanId;
    private long _currentScanId;
    private int _consecutiveUiFailures;
    private bool _waitingForMaterializeDialog;
    private bool _isPausedForRetrieval;
    private int _dialogCloseVersion;

    public MateriaExtractService(
        IFramework framework,
        ICondition condition,
        IPluginLog pluginLog,
        InventoryService inventoryService,
        GameUiService gameUiService,
        Configuration configuration,
        AddonStateTracker addonStateTracker)
    {
        _framework = framework;
        _condition = condition;
        _pluginLog = pluginLog;
        _inventoryService = inventoryService;
        _gameUiService = gameUiService;
        _configuration = configuration;
        _addonStateTracker = addonStateTracker;

        _framework.Update += OnFrameworkUpdate;

        SyncFromConfiguration();
    }

    public bool IsEnabled => _state != ExtractState.Disabled;
    public bool IsProcessing => _state is ExtractState.Scanning or ExtractState.Extracting or ExtractState.Waiting;
    public bool HasPendingMaterializeDialog => _waitingForMaterializeDialog || _waitingForResult;
    public bool IsPausedForRetrieval => _isPausedForRetrieval;

    public bool TryPauseForRetrieval(out IDisposable? pauseLease)
    {
        pauseLease = null;
        if (_isPausedForRetrieval || HasPendingMaterializeDialog)
        {
            return false;
        }

        _isPausedForRetrieval = true;
        pauseLease = new RetrievalPauseLease(this);
        return true;
    }

    public void Enable()
    {
        _configuration.MateriaExtractEnabled = true;
        SyncFromConfiguration();
        _configuration.Save();
    }

    public void Disable()
    {
        _configuration.MateriaExtractEnabled = false;
        SyncFromConfiguration();
        _configuration.Save();
    }

    public void SyncFromConfiguration()
    {
        var enabled = _configuration.MateriaFeatureEnabled && _configuration.MateriaExtractEnabled;
        if (enabled == IsEnabled)
        {
            return;
        }

        ClearPendingSelection();
        _consecutiveUiFailures = 0;
        _state = enabled ? ExtractState.Scanning : ExtractState.Disabled;
        _nextActionAt = Environment.TickCount64;
    }

    public void Dispose()
    {
        _framework.Update -= OnFrameworkUpdate;
        ClearPendingSelection();
        _isPausedForRetrieval = false;
        _state = ExtractState.Disabled;
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        SyncFromConfiguration();
        if (_state == ExtractState.Disabled || _isPausedForRetrieval)
        {
            return;
        }

        if (!_inventoryService.IsPlayerLoggedIn || _condition[ConditionFlag.BetweenAreas])
        {
            ClearPendingSelection();
            _state = ExtractState.Scanning;
            return;
        }

        var now = Environment.TickCount64;
        if (_waitingForResult)
        {
            ProcessPendingResult(now);
            return;
        }

        if (_waitingForMaterializeDialog)
        {
            ProcessPendingConfirmation(now);
            return;
        }

        if (now < _nextActionAt)
        {
            return;
        }

        var isMaterializeOpen =
            _gameUiService.IsAddonVisible(GameUiConstants.MaterializeDialogAddonName)
            || _gameUiService.IsAddonVisible(GameUiConstants.MaterializeAddonName);
        var blockedReason = _gameUiService.IsAddonVisible(GameUiConstants.MaterializeDialogAddonName)
            ? "UnownedMaterializeDialog"
            : GetBlockedReason(isMaterializeOpen);

        switch (_state)
        {
            case ExtractState.Scanning:
                ScanForItem(now, blockedReason, isMaterializeOpen);
                break;
            case ExtractState.Extracting:
                if (blockedReason != "None")
                {
                    LogBlocked(blockedReason, isMaterializeOpen, GetActiveScanId());
                    _state = ExtractState.Waiting;
                    _nextActionAt = now + _cooldownInterval;
                    break;
                }

                SelectFirstItem(now);
                break;
            case ExtractState.Waiting:
                _state = ExtractState.Scanning;
                break;
            case ExtractState.Idle:
                _state = ExtractState.Scanning;
                break;
        }
    }

    private void ScanForItem(long now, string blockedReason, bool isMaterializeOpen)
    {
        _currentScanId = Interlocked.Increment(ref _scanId);
        var snapshot = _inventoryService.GetMateriaScanSnapshot();
        _currentItem = snapshot.EligibleItems.FirstOrDefault();
        LogScan(snapshot, blockedReason, isMaterializeOpen, _currentScanId);

        if (_currentItem == null)
        {
            _state = ExtractState.Idle;
            _nextActionAt = now + _scanInterval;
            _consecutiveUiFailures = 0;
            return;
        }

        if (blockedReason != "None")
        {
            _state = ExtractState.Waiting;
            _nextActionAt = now + _cooldownInterval;
            return;
        }

        _state = ExtractState.Extracting;
    }

    private void SelectFirstItem(long now)
    {
        if (!_gameUiService.IsAddonVisible(GameUiConstants.MaterializeAddonName))
        {
            ClearPendingSelection();
            _state = ExtractState.Waiting;
            _nextActionAt = now + _cooldownInterval;
            return;
        }

        // ゲーム側の並び順で先頭にある装備を、選択直前に所持品と照合する。
        SelectListEntry(now, _gameUiService.TryGetMaterializeFirstItem(_inventoryService, out var firstRow)
            ? firstRow : null);
    }

    private void SelectListEntry(long now, InventoryItemInfo? firstRow)
    {
        if (firstRow is not { Spiritbond: >= 10_000, CanExtractMateria: true })
        {
            ClearPendingSelection();
            _state = ExtractState.Waiting;
            _nextActionAt = now + _scanInterval;
            return;
        }

        _currentItem = firstRow;
        _dialogCloseVersion = _addonStateTracker.GetCloseVersion(GameUiConstants.MaterializeDialogAddonName);
        _waitingForMaterializeDialog = true;
        _dialogExpectedBy = now + _dialogOpenTimeout;
        _state = ExtractState.Waiting;
        if (!_gameUiService.TrySelectMaterializeFirstItem(_inventoryService, firstRow))
        {
            HandleUiFailure($"マテリア精製の選択に失敗: {firstRow.Name}");
        }
    }

    private void ProcessPendingConfirmation(long now)
    {
        if (_currentItem == null
            || !_inventoryService.IsSameInventoryItemAvailable(_currentItem, out var currentItem)
            || currentItem != _currentItem
            || _addonStateTracker.GetCloseVersion(GameUiConstants.MaterializeDialogAddonName) != _dialogCloseVersion)
        {
            ClearPendingSelection();
            _state = ExtractState.Waiting;
            _nextActionAt = now + _scanInterval;
            return;
        }

        if (now >= _dialogExpectedBy)
        {
            HandleUiFailure("マテリア精製の確認ダイアログが開きません。");
            return;
        }

        if (!_gameUiService.IsAddonVisible(GameUiConstants.MaterializeDialogAddonName))
        {
            return;
        }

        if (!_gameUiService.TryConfirmMaterializeDialog(currentItem))
        {
            HandleUiFailure($"マテリア精製の確認対象が一致しないか、確定できません: {currentItem.Name}");
            return;
        }

        _waitingForMaterializeDialog = false;
        _waitingForResult = true;
        _resultExpectedBy = now + _dialogOpenTimeout;
    }

    internal static bool ExtractionObserved(InventoryItemInfo before, InventoryItemInfo? after, bool slotEmpty) =>
        slotEmpty || (after != null && (after.Spiritbond < before.Spiritbond || !before.HasSameInstance(after)));

    private void ProcessPendingResult(long now)
    {
        var before = _currentItem!;
        _inventoryService.TryGetItem(before.Container, before.Slot, out var after);
        var slotEmpty = after == null && _inventoryService.IsSlotEmpty(before.Container, before.Slot);
        ApplyPendingResult(now, before, after, slotEmpty);
    }

    private void ApplyPendingResult(long now, InventoryItemInfo before, InventoryItemInfo? after, bool slotEmpty)
    {
        if (ExtractionObserved(before, after, slotEmpty))
        {
            _pluginLog.Information($"マテリア精製の結果を確認: {before.Name}");
            _consecutiveUiFailures = 0;
            ClearPendingSelection();
            _state = ExtractState.Waiting;
            _nextActionAt = now + _cooldownInterval;
            return;
        }

        if (now >= _resultExpectedBy)
        {
            _pluginLog.Warning($"マテリア精製の結果を確認できないため自動精製を停止: {before.Name}");
            Disable();
        }
    }

    private void ClearPendingSelection()
    {
        _waitingForMaterializeDialog = false;
        _waitingForResult = false;
        _currentItem = null;
        _dialogExpectedBy = 0;
    }

    private void HandleUiFailure(string message)
    {
        _consecutiveUiFailures++;
        ClearPendingSelection();
        _pluginLog.Warning($"{message} 連続失敗={_consecutiveUiFailures}/{MaxConsecutiveUiFailures}");

        if (_consecutiveUiFailures >= MaxConsecutiveUiFailures)
        {
            _pluginLog.Warning("マテリア精製UI操作が連続で失敗したため、自動精製を停止しました。");
            Disable();
            return;
        }

        _state = ExtractState.Waiting;
        _nextActionAt = Environment.TickCount64 + _failureBackoffInterval;
    }

    private void LogScan(MateriaScanSnapshot snapshot, string blockedReason, bool isMaterializeOpen, long scanId)
    {
        if (!_configuration.DevModeEnabled)
        {
            return;
        }

        var matState = _addonStateTracker.GetSnapshot(GameUiConstants.MaterializeAddonName);
        var dlgState = _addonStateTracker.GetSnapshot(GameUiConstants.MaterializeDialogAddonName);

        _gameUiService.TryGetAddonInfo(GameUiConstants.MaterializeAddonName, out var matPtr, out var matVisible);
        _gameUiService.TryGetAddonInfo(GameUiConstants.MaterializeDialogAddonName, out var dlgPtr, out var dlgVisible);

        var flags = string.Join(",", GetActiveConditionFlags());

        _pluginLog.Debug(
            "[Extract] scanId={0} total={1} sb100={2} slot>0={3} eligible={4} " +
            "addon(Materialize) loaded={5} visible={6} ptr=0x{7:X} guiVisible={8} " +
            "addon(MaterializeDialog) loaded={9} visible={10} ptr=0x{11:X} guiVisible={12} " +
            "blocked={13} uiOpen={14} flags={15}",
            scanId,
            snapshot.TotalItemCount,
            snapshot.SpiritbondReadyCount,
            snapshot.MateriaSlotCount,
            snapshot.EligibleItemCount,
            matState.Loaded,
            matState.Visible,
            matPtr.ToInt64(),
            matVisible,
            dlgState.Loaded,
            dlgState.Visible,
            dlgPtr.ToInt64(),
            dlgVisible,
            blockedReason,
            isMaterializeOpen,
            flags);
    }

    private void LogBlocked(string blockedReason, bool isMaterializeOpen, long scanId)
    {
        if (!_configuration.DevModeEnabled)
        {
            return;
        }

        var matState = _addonStateTracker.GetSnapshot(GameUiConstants.MaterializeAddonName);
        var dlgState = _addonStateTracker.GetSnapshot(GameUiConstants.MaterializeDialogAddonName);
        var flags = string.Join(",", GetActiveConditionFlags());

        _pluginLog.Debug(
            "[Extract] scanId={0} blocked={1} uiOpen={2} addon(Materialize) loaded={3} visible={4} " +
            "addon(MaterializeDialog) loaded={5} visible={6} flags={7}",
            scanId,
            blockedReason,
            isMaterializeOpen,
            matState.Loaded,
            matState.Visible,
            dlgState.Loaded,
            dlgState.Visible,
            flags);
    }

    private string GetBlockedReason(bool isMaterializeOpen)
    {
        if (_condition[ConditionFlag.BetweenAreas])
        {
            return "BetweenAreas";
        }

        if (_condition[ConditionFlag.Occupied] && !isMaterializeOpen)
        {
            return "Occupied";
        }

        return "None";
    }

    private long GetActiveScanId()
    {
        if (_currentScanId == 0)
        {
            _currentScanId = Interlocked.Increment(ref _scanId);
        }

        return _currentScanId;
    }

    private IEnumerable<string> GetActiveConditionFlags()
    {
        foreach (ConditionFlag flag in Enum.GetValues(typeof(ConditionFlag)))
        {
            if (_condition[flag])
            {
                yield return flag.ToString();
            }
        }
    }

    private void ReleaseRetrievalPause()
    {
        if (!_isPausedForRetrieval)
        {
            return;
        }

        _isPausedForRetrieval = false;
        SyncFromConfiguration();
        if (IsEnabled)
        {
            _state = ExtractState.Scanning;
            _nextActionAt = Environment.TickCount64 + _cooldownInterval;
        }
    }

    private sealed class RetrievalPauseLease : IDisposable
    {
        private MateriaExtractService? _owner;

        public RetrievalPauseLease(MateriaExtractService owner)
        {
            _owner = owner;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.ReleaseRetrievalPause();
        }
    }

    private enum ExtractState
    {
        Disabled,
        Idle,
        Scanning,
        Extracting,
        Waiting,
    }
}
