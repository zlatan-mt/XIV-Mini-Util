// Path: projects/XIV-Mini-Util/Services/DesynthService.cs
// Description: 分解対象アイテムを順次処理する
// Reason: 分解の安全性とジョブ条件をサービス層で担保するため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/InventoryService.cs, projects/XIV-Mini-Util/Services/JobService.cs, projects/XIV-Mini-Util/Windows/MainWindow.cs
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using XivMiniUtil.Services.Common;

namespace XivMiniUtil.Services.Desynth;

public sealed class DesynthService : IDisposable
{
    private const long ActionTimeout = 5_000;
    private const long ResultTimeout = 10_000;
    private const long ActionInterval = 1_000;

    private readonly IFramework _framework;
    private readonly ICondition _condition;
    private readonly IClientState _clientState;
    private readonly IPluginLog _pluginLog;
    private readonly InventoryService _inventoryService;
    private readonly JobService _jobService;
    private readonly GameUiService _gameUiService;
    private readonly Configuration _configuration;
    private readonly AddonStateTracker _addonStateTracker;
    private readonly Queue<DesynthTarget> _pendingItems = new();
    private readonly List<string> _errors = new();

    private TaskCompletionSource<DesynthResult>? _completionSource;
    private InventoryItemInfo? _currentItem;
    private int _currentItemRemaining;
    private int _dialogCloseVersion;
    private int _processedCount;
    private long _plannedQuantity;
    private int _resultOpenVersion;
    private int _autoResultOpenVersion;
    private bool _disposed;
    private long _nextActionAt;
    private long _deadline;
    private DesynthState _state;

    public DesynthService(
        IFramework framework,
        ICondition condition,
        IClientState clientState,
        IPluginLog pluginLog,
        InventoryService inventoryService,
        JobService jobService,
        GameUiService gameUiService,
        Configuration configuration,
        AddonStateTracker addonStateTracker)
    {
        _framework = framework;
        _condition = condition;
        _clientState = clientState;
        _pluginLog = pluginLog;
        _inventoryService = inventoryService;
        _jobService = jobService;
        _gameUiService = gameUiService;
        _configuration = configuration;
        _addonStateTracker = addonStateTracker;
        _addonStateTracker.Register(GameUiConstants.SalvageDialogAddonName);
        _addonStateTracker.Register(GameUiConstants.SalvageResultAddonName);
        _addonStateTracker.Register(GameUiConstants.SalvageAutoDialogAddonName);

        _framework.Update += OnFrameworkUpdate;
        _clientState.Logout += OnLogout;
    }

    public bool IsProcessing => _completionSource != null;

    internal int PreviewVersion { get; private set; }

    private bool CanOperate => !_disposed && _configuration.DesynthFeatureEnabled
        && Enum.IsDefined(_configuration.DesynthTargetMode) && _inventoryService.IsPlayerLoggedIn && !_condition[ConditionFlag.BetweenAreas];

    public Task<DesynthResult> StartDesynthAsync(DesynthOptions options)
    {
        if (IsProcessing)
        {
            return Task.FromResult(new DesynthResult(0, 0, ["既に分解処理中です。"]));
        }

        if (!CanOperate || options.PreviewVersion != PreviewVersion)
        {
            return Task.FromResult(new DesynthResult(0, 0, ["現在の状態では分解を開始できません。"]));
        }

        if (!_jobService.CheckJobCondition(_configuration.DesynthJobCondition))
        {
            return Task.FromResult(new DesynthResult(0, 0, ["ジョブ条件を満たしていません。"]));
        }

        if (options.Targets.Count == 0)
        {
            return Task.FromResult(new DesynthResult(0, 0, ["分解対象がありません。"]));
        }

        var plannedQuantity = options.Targets.Sum(target => (long)target.Quantity);
        if (options.Targets.Any(target => target.Quantity <= 0 || target.Quantity > target.Item.Quantity)
            || ExceedsCurrentCount(plannedQuantity))
        {
            return Task.FromResult(new DesynthResult(0, 0, ["分解対象の個数が現在の上限と一致しません。"]));
        }

        _plannedQuantity = plannedQuantity;
        foreach (var target in options.Targets)
        {
            _pendingItems.Enqueue(target);
        }

        _errors.Clear();
        _processedCount = 0;
        _completionSource = new TaskCompletionSource<DesynthResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginSelecting(Environment.TickCount64);
        return _completionSource.Task;
    }

    public void SyncFromConfiguration()
    {
        PreviewVersion++;
        FinishProcessing("設定がインポートされたため分解を停止しました。");
    }

    public void Stop() => FinishProcessing("ユーザー操作で分解を停止しました。");

    public void Dispose()
    {
        _disposed = true;
        _framework.Update -= OnFrameworkUpdate;
        _clientState.Logout -= OnLogout;
        FinishProcessing("プラグインが終了したため停止しました。");
    }

    private void OnLogout(int type, int code)
    {
        PreviewVersion++;
        FinishProcessing("ログアウトしたため分解を停止しました。");
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        if (!IsProcessing)
        {
            return;
        }

        if (!CanOperate)
        {
            FinishProcessing("ログイン状態、エリア移動、または設定の変更により分解を停止しました。");
            return;
        }

        if (_state != DesynthState.WaitingForResult
            && (ExceedsCurrentCount(_plannedQuantity) || !_jobService.CheckJobCondition(_configuration.DesynthJobCondition)))
        {
            FinishProcessing("現在のジョブまたは個数指定が分解条件を満たさないため停止しました。");
            return;
        }

        var now = Environment.TickCount64;
        if (now < _nextActionAt)
        {
            return;
        }

        try
        {
            switch (_state)
            {
                case DesynthState.Selecting:
                    SelectNext(now);
                    break;
                case DesynthState.WaitingForDialog:
                    ConfirmSelection(now);
                    break;
                case DesynthState.WaitingForResult:
                    CheckResult(now);
                    break;
            }
        }
        catch (Exception ex)
        {
            _pluginLog.Error(ex, "自動分解の処理に失敗しました。");
            FinishProcessing("分解処理中の例外により停止しました。");
        }
    }

    private void BeginSelecting(long now)
    {
        _state = DesynthState.Selecting;
        _nextActionAt = now;
        _deadline = now + ActionTimeout;
    }

    private void SelectNext(long now)
    {
        if (_currentItem == null)
        {
            if (!_pendingItems.TryDequeue(out var target))
            {
                FinishProcessing();
                return;
            }

            _currentItem = target.Item;
            _currentItemRemaining = target.Quantity;
        }

        if (_gameUiService.IsAddonVisible(GameUiConstants.SalvageDialogAddonName) || IsResultVisible()
            || _gameUiService.IsSalvageResultOpen())
        {
            FinishProcessing("既に分解確認または結果画面が開いているため停止しました。");
            return;
        }

        if (!_gameUiService.IsAddonVisible(GameUiConstants.SalvageItemSelectorAddonName))
        {
            if (now >= _deadline)
            {
                FinishProcessing("分解アイテム選択画面が開かないため停止しました。");
                return;
            }

            _gameUiService.TryOpenSalvageItemSelector();
            _nextActionAt = now + ActionInterval;
            return;
        }

        if (!SlotMatches(_currentItem))
        {
            FinishProcessing($"所持品が確認時と異なるため停止: {_currentItem.Name}");
            return;
        }

        _dialogCloseVersion = _addonStateTracker.GetCloseVersion(GameUiConstants.SalvageDialogAddonName);
        _state = DesynthState.WaitingForDialog;
        _deadline = now + ActionTimeout;
        if (!_gameUiService.TrySelectSalvageItem(_currentItem))
        {
            FinishProcessing("分解対象を選択できないため停止しました。");
        }
    }

    private void ConfirmSelection(long now)
    {
        if (_addonStateTracker.GetCloseVersion(GameUiConstants.SalvageDialogAddonName) != _dialogCloseVersion
            || _currentItem == null || !SlotMatches(_currentItem))
        {
            FinishProcessing("分解確認が閉じたか、対象が変化したため停止しました。");
            return;
        }

        if (now >= _deadline)
        {
            FinishProcessing("分解確認が期限内に表示されないため停止しました。");
            return;
        }

        if (!_gameUiService.IsAddonVisible(GameUiConstants.SalvageDialogAddonName))
        {
            return;
        }

        _resultOpenVersion = _addonStateTracker.GetOpenVersion(GameUiConstants.SalvageResultAddonName);
        _autoResultOpenVersion = _addonStateTracker.GetOpenVersion(GameUiConstants.SalvageAutoDialogAddonName);
        if (!_gameUiService.TryConfirmDesynth(_currentItem))
        {
            FinishProcessing("分解確認の対象または個数を照合できないため停止しました。");
            return;
        }

        _state = DesynthState.WaitingForResult;
        _deadline = now + ResultTimeout;
    }

    private void CheckResult(long now)
    {
        var resultVisible = IsResultVisible();
        var resultObserved = resultVisible
            || _addonStateTracker.GetOpenVersion(GameUiConstants.SalvageResultAddonName) != _resultOpenVersion
            || _addonStateTracker.GetOpenVersion(GameUiConstants.SalvageAutoDialogAddonName) != _autoResultOpenVersion;
        if (_currentItem == null || now >= _deadline)
        {
            FinishProcessing("分解結果の確認または画面の閉鎖が期限内に完了しなかったため停止しました。");
            return;
        }

        var after = _currentItem with { Quantity = _currentItem.Quantity - 1 };
        _inventoryService.TryGetItem(after.Container, after.Slot, out var current);
        var slotEmpty = current == null && _inventoryService.IsSlotEmpty(after.Container, after.Slot);
        if (!WasConsumed(_currentItem, current, slotEmpty, resultObserved))
        {
            return;
        }

        if (resultVisible || _gameUiService.IsSalvageResultOpen())
        {
            if (resultVisible) _gameUiService.TryCloseSalvageResult();
            _nextActionAt = now + ActionInterval;
            return;
        }

        _processedCount++;
        _currentItemRemaining--;
        _currentItem = _currentItemRemaining > 0 ? after : null;
        _gameUiService.TryRefreshSalvageItemList();
        BeginSelecting(now + ActionInterval);
    }

    private bool ExceedsCurrentCount(long plannedQuantity) => _configuration.DesynthTargetMode == DesynthTargetMode.Count
        && plannedQuantity > Math.Clamp(_configuration.DesynthTargetCount, 1, 999);

    private bool SlotMatches(InventoryItemInfo expected) =>
        _inventoryService.IsSameInventoryItemAvailable(expected, out var current)
        && current.ItemLevel >= _configuration.DesynthMinLevel
        && current.ItemLevel <= _configuration.DesynthMaxLevel
        && MatchesPreview(expected, current);

    internal static bool MatchesPreview(InventoryItemInfo expected, InventoryItemInfo current) =>
        current.CanDesynth && current.Quantity == expected.Quantity && expected.HasSameInstance(current);

    internal static bool WasConsumed(InventoryItemInfo before, InventoryItemInfo? current, bool slotEmpty, bool resultObserved) =>
        resultObserved && (slotEmpty || (current != null &&
            (!before.HasSameInstance(current) || current.Quantity == before.Quantity - 1)));

    private bool IsResultVisible() => _gameUiService.IsAddonVisible(GameUiConstants.SalvageResultAddonName)
        || _gameUiService.IsAddonVisible(GameUiConstants.SalvageAutoDialogAddonName);

    private void FinishProcessing(string? reason = null)
    {
        var completion = _completionSource;
        if (completion == null)
        {
            return;
        }

        _completionSource = null;
        _currentItem = null;
        _currentItemRemaining = 0;
        _pendingItems.Clear();
        if (reason != null)
        {
            _errors.Add(reason);
            _pluginLog.Warning(reason);
        }

        completion.TrySetResult(new DesynthResult(_processedCount, 0, _errors.ToList()));
    }

    private enum DesynthState
    {
        Selecting,
        WaitingForDialog,
        WaitingForResult,
    }
}
