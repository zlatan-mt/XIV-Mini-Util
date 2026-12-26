// Path: projects/XIV-Mini-Util/Windows/Components/SearchTab.cs
// Description: ショップ検索タブのUIと検索処理を担当する
// Reason: MainWindowから検索の状態管理を分離するため
using Dalamud.Bindings.ImGui;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using ImGui = Dalamud.Bindings.ImGui.ImGui;
using XivMiniUtil.Services.Shop;

namespace XivMiniUtil.Windows.Components;

public sealed class SearchTab : ITabComponent
{
    private sealed record SearchResults(string Heading, (uint Id, string Label)[] Items);

    private readonly ShopDataCache _shopDataCache;
    private readonly ShopSearchService _shopSearchService;
    private string _searchQuery = string.Empty;
    private SearchResults? _searchResults;
    private bool _isSearching;
    private string? _searchStatusMessage;
    private CancellationTokenSource? _searchCts;
    private readonly object _searchLock = new();
    private bool _disposed;

    public SearchTab(ShopDataCache shopDataCache, ShopSearchService shopSearchService)
    {
        _shopDataCache = shopDataCache;
        _shopSearchService = shopSearchService;
    }

    public void Draw()
    {
        ImGui.Text("アイテム名で販売場所を検索");
        ImGui.Separator();

        var buildStatus = _shopDataCache.BuildStatus;
        if (buildStatus.State is ShopCacheBuildState.Failed or ShopCacheBuildState.Canceled)
        {
            ImGui.TextWrapped(buildStatus.Message);
            if (ImGui.Button("ショップデータを再取得"))
            {
                _ = _shopDataCache.RebuildAsync("検索画面から再試行");
            }
        }
        else if (!_shopDataCache.IsInitialized)
        {
            ImGui.TextColored(new Vector4(1, 1, 0, 1), "ショップデータを準備中です...");
        }

        if (!_shopDataCache.IsInitialized)
        {
            return;
        }

        var enterPressed = ImGui.InputTextWithHint("##ItemNameSearch", "アイテム名を入力...", ref _searchQuery, 100, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();

        if ((ImGui.Button("検索") || enterPressed) && !string.IsNullOrWhiteSpace(_searchQuery))
        {
            _ = ExecuteSearchAsync(_searchQuery);
        }

        SearchResults? results;
        bool isSearching;
        string? statusMessage;
        lock (_searchLock)
        {
            results = _searchResults;
            isSearching = _isSearching;
            statusMessage = _searchStatusMessage;
        }

        if (isSearching)
        {
            ImGui.Text("検索中...");
        }
        else if (statusMessage != null)
        {
            ImGui.TextWrapped(statusMessage);
        }

        ImGui.Separator();
        ImGui.BeginChild("SearchResults", new Vector2(0, -1), true);
        if (!isSearching && results != null)
        {
            ImGui.Text(results.Heading);
            foreach (var (id, label) in results.Items)
            {
                if (ImGui.Selectable(label))
                {
                    _shopSearchService.Search(id);
                }
            }
        }
        else if (!isSearching && statusMessage?.Contains("0件") == true)
        {
            ImGui.TextDisabled("該当なし");
        }

        ImGui.EndChild();
    }

    public void Dispose()
    {
        lock (_searchLock)
        {
            _disposed = true;
            _searchCts?.Cancel();
            _searchCts = null;
        }
    }

    private async Task ExecuteSearchAsync(string query)
    {
        CancellationTokenSource source;
        lock (_searchLock)
        {
            if (_disposed) return;
            _searchCts?.Cancel();
            source = new CancellationTokenSource();
            _searchCts = source;
            _isSearching = true;
            _searchResults = null;
            _searchStatusMessage = null;
        }

        var token = source.Token;
        try
        {
            var items = await Task.Run(() => _shopDataCache.SearchItemsByName(query, 50, token)
                .Select(static item => (item.Id, Label: $"{item.Name}##{item.Id}"))
                .ToArray(), token).ConfigureAwait(false);
            var results = items.Length == 0 ? null : new SearchResults($"検索結果: {items.Length}件", items);

            lock (_searchLock)
            {
                if (ReferenceEquals(_searchCts, source))
                {
                    _searchResults = results;
                    _searchStatusMessage = results == null ? "該当するアイテムがありません（0件）" : null;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            lock (_searchLock)
            {
                if (ReferenceEquals(_searchCts, source))
                {
                    _searchStatusMessage = $"検索エラー: {ex.Message}";
                }
            }
        }
        finally
        {
            lock (_searchLock)
            {
                if (ReferenceEquals(_searchCts, source))
                {
                    _searchCts = null;
                    _isSearching = false;
                }

                source.Dispose();
            }
        }
    }
}
