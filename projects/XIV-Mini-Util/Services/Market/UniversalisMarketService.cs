// Path: projects/XIV-Mini-Util/Services/Market/UniversalisMarketService.cs
// Description: Universalis APIから現在DC内の最安マーケット価格を取得する
// Reason: 右クリック起点で外部マーケット価格を安全に確認するため
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace XivMiniUtil.Services.Market;

public sealed class UniversalisMarketService : IDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(30);

    private readonly IDataManager _dataManager;
    private readonly IObjectTable _objectTable;
    private readonly IClientState _clientState;
    private readonly IFramework _framework;
    private readonly IChatGui _chatGui;
    private readonly IPluginLog _pluginLog;
    private readonly Configuration _configuration;
    private readonly HttpClient _httpClient;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly ConcurrentDictionary<string, byte> _runningRequests = new(StringComparer.Ordinal);
    internal const int MaxCachedResults = 256;
    private const int RequestConcurrency = 3;
    private readonly SemaphoreSlim _requestSlots = new(RequestConcurrency);
    private readonly TimeProvider _clock;
    private readonly TimeSpan _requestTimeout;
    private readonly object _requestLock = new();
    private DateTimeOffset _retryAfter;
    private Task<IReadOnlyList<UniversalisDataCenter>>? _dataCenterRequest;

    private readonly Dictionary<string, CachedResult> _resultCache = new(StringComparer.Ordinal);
    private readonly object _cacheLock = new();

    private readonly CancellationToken _disposeToken;
    private IReadOnlyList<UniversalisDataCenter>? _dataCenters;
    private int _session;

    public UniversalisMarketService(
        IDataManager dataManager,
        IObjectTable objectTable,
        IClientState clientState,
        IFramework framework,
        IChatGui chatGui,
        IPluginLog pluginLog,
        Configuration configuration)
        : this(dataManager, objectTable, clientState, framework, chatGui, pluginLog, configuration,
            new HttpClient(), TimeProvider.System, RequestTimeout)
    {
    }

    internal UniversalisMarketService(
        IDataManager dataManager, IObjectTable objectTable, IClientState clientState, IFramework framework,
        IChatGui chatGui, IPluginLog pluginLog, Configuration configuration,
        HttpClient httpClient, TimeProvider clock, TimeSpan requestTimeout)
    {
        _dataManager = dataManager;
        _objectTable = objectTable;
        _clientState = clientState;
        _framework = framework;
        _disposeToken = _disposeCts.Token;
        _clientState.Login += OnSessionChanged;
        _clientState.Logout += OnLogout;
        _chatGui = chatGui;
        _pluginLog = pluginLog;
        _configuration = configuration;
        _clock = clock;
        _requestTimeout = requestTimeout;
        _httpClient = httpClient;
        _httpClient.BaseAddress = new Uri("https://universalis.app/api/v2/");
        _httpClient.Timeout = Timeout.InfiniteTimeSpan;
        _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("XivMiniUtil", GetPluginVersion()));
    }

    public void CheckLowestPrice(uint itemId, UniversalisItemQuality quality)
    {
        var player = _objectTable.LocalPlayer;
        if (!_clientState.IsLoggedIn || player == null || _disposeToken.IsCancellationRequested)
        {
            return;
        }

        _ = RunLowestPriceCheckAsync(itemId, quality, player.CurrentWorld.RowId, player.HomeWorld.RowId,
            Volatile.Read(ref _session), _configuration.UniversalisSearchRegionWide,
            _configuration.UniversalisShowTopThreeListings ? 3 : 1);
    }

    public void Dispose()
    {
        _clientState.Login -= OnSessionChanged;
        _clientState.Logout -= OnLogout;
        _disposeCts.Cancel();
        _disposeCts.Dispose();
        _httpClient.Dispose();
        _runningRequests.Clear();
        lock (_cacheLock)
        {
            _resultCache.Clear();
        }
    }

    private void OnSessionChanged() => Interlocked.Increment(ref _session);

    private void OnLogout(int type, int code) => OnSessionChanged();

    private async Task RunLowestPriceCheckAsync(uint itemId, UniversalisItemQuality quality,
        uint currentWorldId, uint homeWorldId, int session, bool regionWide, int listingLimit)
    {
        string? registeredKey = null;
        void ReportError(string message) => PostForSession(session, () => PostError(message));
        try
        {
            if (itemId == 0)
            {
                ReportError("アイテムIDが取得できませんでした。");
                return;
            }

            var itemName = GetItemName(itemId);
            var sessionKey = $"{session}:{currentWorldId}:{homeWorldId}:{regionWide}:{itemId}:{quality}:{listingLimit}";
            if (!_runningRequests.TryAdd(sessionKey, 0))
            {
                ReportError($"{itemName} は検索中です。");
                return;
            }

            registeredKey = sessionKey;
            var scope = await ResolveCurrentMarketScopeAsync(currentWorldId, homeWorldId, regionWide, _disposeToken).ConfigureAwait(false);
            if (scope == null)
            {
                ReportError("現在DCを判定できませんでした。");
                return;
            }

            var requestKey = $"{scope.TargetName}:{itemId}:{quality}:{listingLimit}";
            if (TryGetCachedResult(requestKey, out var cachedResult))
            {
                PostForSession(session, () => PostResult(itemName, cachedResult, fromCache: true));
                return;
            }

            var marketData = await FetchMarketDataAsync(scope.TargetName, itemId, quality, _disposeToken).ConfigureAwait(false);
            var result = BuildLowestPriceResult(marketData, quality, listingLimit, scope.DisplayName);
            if (result == null)
            {
                ReportError($"{itemName} ({FormatQuality(quality)}) の出品が見つかりませんでした。");
                return;
            }

            SetCachedResult(requestKey, result);
            PostForSession(session, () => PostResult(itemName, result, fromCache: false));
        }
        catch (OperationCanceledException) when (_disposeToken.IsCancellationRequested)
        {
            _pluginLog.Debug("Universalis price check was canceled during dispose.");
        }
        catch (OperationCanceledException ex)
        {
            _pluginLog.Warning(ex, "Universalis price check timed out.");
            ReportError("Universalis の価格取得がタイムアウトしました。");
        }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.TooManyRequests
            or System.Net.HttpStatusCode.ServiceUnavailable)
        {
            _pluginLog.Debug($"Universalis request throttled: {ex.Message}");
            ReportError("Universalis は混み合っています。少し待ってから再試行してください。");
        }
        catch (HttpRequestException ex)
        {
            _pluginLog.Warning(ex, "Universalis price check failed.");
            ReportError("Universalis の価格取得に失敗しました。");
        }
        catch (JsonException ex)
        {
            _pluginLog.Warning(ex, "Universalis response parsing failed.");
            ReportError("Universalis の応答を読み取れませんでした。");
        }
        catch (Exception ex)
        {
            _pluginLog.Warning(ex, "Unexpected Universalis price check error.");
            ReportError("Universalis の価格確認中にエラーが発生しました。");
        }
        finally
        {
            if (registeredKey != null)
            {
                _runningRequests.TryRemove(registeredKey, out _);
            }
        }
    }

    private void PostForSession(int session, System.Action post)
    {
        if (_disposeToken.IsCancellationRequested)
        {
            return;
        }

        _ = _framework.RunOnFrameworkThread(() =>
        {
            if (!_disposeToken.IsCancellationRequested && _clientState.IsLoggedIn && Volatile.Read(ref _session) == session)
            {
                post();
            }
        });
    }

    private async Task<MarketScope?> ResolveCurrentMarketScopeAsync(uint currentWorldId, uint homeWorldId,
        bool regionWide, CancellationToken cancellationToken)
    {
        var dataCenters = await GetDataCentersAsync(cancellationToken).ConfigureAwait(false);
        if (currentWorldId != 0)
        {
            var currentScope = FindMarketScope(dataCenters, currentWorldId, regionWide);
            if (currentScope != null)
            {
                _pluginLog.Debug($"Universalis scope resolved from CurrentWorld: {currentWorldId} -> {currentScope.DisplayName}");
                return currentScope;
            }
        }

        if (homeWorldId != 0)
        {
            var homeScope = FindMarketScope(dataCenters, homeWorldId, regionWide);
            if (homeScope != null)
            {
                _pluginLog.Warning($"Universalis scope resolved from HomeWorld fallback: {homeWorldId} -> {homeScope.DisplayName}");
                return homeScope;
            }
        }

        _pluginLog.Warning("Universalis DC resolution failed.");
        return null;
    }

    private static MarketScope? FindMarketScope(IReadOnlyList<UniversalisDataCenter> dataCenters, uint worldId, bool regionWide)
    {
        var dataCenter = dataCenters.FirstOrDefault(dc => dc.Worlds.Contains(worldId));
        if (dataCenter == null)
        {
            return null;
        }

        if (regionWide && !string.IsNullOrWhiteSpace(dataCenter.Region))
        {
            return new MarketScope(dataCenter.Region, $"{dataCenter.Region}全体");
        }

        return new MarketScope(dataCenter.Name, $"{dataCenter.Name} DC");
    }

    internal Task<IReadOnlyList<UniversalisDataCenter>> GetDataCentersAsync(CancellationToken cancellationToken)
    {
        lock (_requestLock)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<IReadOnlyList<UniversalisDataCenter>>(cancellationToken);
            if (_dataCenters != null)
                return Task.FromResult(_dataCenters);

            if (_dataCenterRequest == null || _dataCenterRequest.IsCompleted)
                _dataCenterRequest = FetchDataCentersAsync();

            return _dataCenterRequest.WaitAsync(cancellationToken);
        }
    }

    private async Task<IReadOnlyList<UniversalisDataCenter>> FetchDataCentersAsync()
    {
        var dataCenters = await GetJsonAsync<List<UniversalisDataCenter>>("data-centers", _disposeToken).ConfigureAwait(false);
        if (dataCenters.Count > 0)
        {
            lock (_requestLock)
                _dataCenters = dataCenters;
        }

        return dataCenters;
    }

    private Task<UniversalisMarketData> FetchMarketDataAsync(string worldDcOrRegionName, uint itemId,
        UniversalisItemQuality quality, CancellationToken cancellationToken)
    {
        var hq = quality == UniversalisItemQuality.HighQuality ? "true" : "false";
        return GetJsonAsync<UniversalisMarketData>(
            $"{Uri.EscapeDataString(worldDcOrRegionName)}/{itemId}?listings=40&entries=20&hq={hq}", cancellationToken);
    }

    internal async Task<T> GetJsonAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_disposeToken, cancellationToken);
        request.CancelAfter(_requestTimeout);
        var token = request.Token;
        token.ThrowIfCancellationRequested();

        if (!_requestSlots.Wait(0, token))
            throw new HttpRequestException("All request slots are in use.", null, System.Net.HttpStatusCode.ServiceUnavailable);

        try
        {
            lock (_requestLock)
            {
                if (_clock.GetUtcNow() < _retryAfter)
                    throw new HttpRequestException("Retry-After is still active.", null, System.Net.HttpStatusCode.TooManyRequests);
            }

            using var response = await _httpClient.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                lock (_requestLock)
                {
                    var now = _clock.GetUtcNow();
                    var retryAfter = response.Headers.RetryAfter;
                    var next = retryAfter?.Date ?? now + (retryAfter?.Delta ?? TimeSpan.FromSeconds(10));
                    if (next > _retryAfter)
                        _retryAfter = next;
                }
            }
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            return await JsonSerializer.DeserializeAsync<T>(stream, cancellationToken: token).ConfigureAwait(false)
                ?? throw new JsonException("Universalis response was empty.");
        }
        finally
        {
            _requestSlots.Release();
        }
    }

    private LowestPriceResult? BuildLowestPriceResult(UniversalisMarketData marketData, UniversalisItemQuality quality, int listingLimit, string scopeName)
    {
        var shouldUseHq = quality == UniversalisItemQuality.HighQuality;
        var latestSale = FindLatestSale(marketData, quality);
        var listings = marketData.Listings
            .Where(entry => entry.PricePerUnit > 0 && entry.Hq == shouldUseHq)
            .OrderBy(entry => entry.PricePerUnit)
            .ThenBy(entry => entry.Total)
            .ThenBy(entry => entry.Quantity)
            .Take(listingLimit)
            .Select(entry => BuildListingResult(entry, marketData, shouldUseHq))
            .ToList();

        if (listings.Count == 0)
        {
            return latestSale == null
                ? null
                : new LowestPriceResult(Array.Empty<ListingResult>(), shouldUseHq, scopeName, latestSale);
        }

        return new LowestPriceResult(listings, shouldUseHq, scopeName, latestSale);
    }

    private static ListingResult BuildListingResult(UniversalisListing listing, UniversalisMarketData marketData, bool hq)
    {
        DateTimeOffset? reviewedAt = null;
        if (listing.LastReviewTime > 0)
        {
            reviewedAt = DateTimeOffset.FromUnixTimeSeconds(listing.LastReviewTime);
        }
        else if (marketData.LastUploadTime > 0)
        {
            reviewedAt = DateTimeOffset.FromUnixTimeMilliseconds(marketData.LastUploadTime);
        }

        return new ListingResult(
            listing.PricePerUnit,
            listing.Total,
            listing.Quantity,
            listing.WorldName ?? marketData.WorldName ?? marketData.DcName ?? "不明",
            hq,
            reviewedAt);
    }

    private static LatestSaleResult? FindLatestSale(UniversalisMarketData marketData, UniversalisItemQuality quality)
    {
        var shouldUseHq = quality == UniversalisItemQuality.HighQuality;
        var sale = marketData.RecentHistory
            .Where(entry => entry.PricePerUnit > 0 && entry.Hq == shouldUseHq)
            .OrderByDescending(entry => entry.Timestamp)
            .FirstOrDefault();

        if (sale == null)
        {
            return null;
        }

        DateTimeOffset? soldAt = null;
        if (sale.Timestamp > 0)
        {
            soldAt = DateTimeOffset.FromUnixTimeSeconds(sale.Timestamp);
        }

        return new LatestSaleResult(
            sale.PricePerUnit,
            sale.Quantity,
            sale.WorldName ?? marketData.WorldName ?? marketData.DcName ?? "不明",
            soldAt);
    }

    private string GetItemName(uint itemId)
    {
        var item = _dataManager.Excel.GetSheet<Item>().GetRowOrDefault(itemId);
        return item?.Name.ToString() ?? $"Item {itemId}";
    }

    internal bool TryGetCachedResult(string requestKey, out LowestPriceResult result)
    {
        lock (_cacheLock)
        {
            if (_resultCache.TryGetValue(requestKey, out var cached))
            {
                if (_clock.GetUtcNow() - cached.CachedAt < CacheDuration)
                {
                    result = cached.Result;
                    return true;
                }

                _resultCache.Remove(requestKey);
            }
        }

        result = default!;
        return false;
    }

    internal void SetCachedResult(string requestKey, LowestPriceResult result)
    {
        lock (_cacheLock)
        {
            if (_disposeToken.IsCancellationRequested)
                return;

            var now = _clock.GetUtcNow();
            foreach (var (key, entry) in _resultCache)
            {
                if (now - entry.CachedAt >= CacheDuration)
                    _resultCache.Remove(key);
            }

            if (_resultCache.Count >= MaxCachedResults && !_resultCache.ContainsKey(requestKey))
            {
                var oldest = _resultCache.MinBy(entry => entry.Value.CachedAt);
                _resultCache.Remove(oldest.Key);
            }

            _resultCache[requestKey] = new CachedResult(result, now);
        }
    }

    private void PostResult(string itemName, LowestPriceResult result, bool fromCache)
    {
        var quality = result.Hq ? "HQ" : "NQ";
        var cacheLabel = fromCache ? " / cache" : string.Empty;
        var hasMultipleListings = result.Listings.Count > 1;
        var listingLabel = result.Listings.Count > 0
            ? FormatListings(result.Listings)
            : "出品なし";
        var saleLabel = result.LatestSale == null
            ? "最終販売なし"
            : $"最終販売 {result.LatestSale.PricePerUnit:N0} gil / {result.LatestSale.WorldName} / x{result.LatestSale.Quantity:N0} / {FormatSaleAge(result.LatestSale.SoldAt)}";
        var message = hasMultipleListings
            ? $"[Universalis] {itemName} ({quality} / {result.ScopeName}):{Environment.NewLine}{listingLabel}{Environment.NewLine}{saleLabel}{cacheLabel}"
            : $"[Universalis] {itemName} ({quality} / {result.ScopeName}): {listingLabel} / {saleLabel}{cacheLabel}";
        _chatGui.Print(new XivChatEntry
        {
            Type = XivChatType.Echo,
            Message = new SeStringBuilder().AddText(message).Build(),
        });
    }

    private static string FormatListings(IReadOnlyList<ListingResult> listings)
    {
        if (listings.Count == 1)
        {
            var listing = listings[0];
            return $"最安単価 {listing.PricePerUnit:N0} gil / {listing.WorldName} / x{listing.Quantity:N0} / {FormatReviewAge(listing.ReviewedAt)}";
        }

        return string.Join(
            Environment.NewLine,
            listings.Select((listing, index) =>
                $"{index + 1}位 {listing.PricePerUnit:N0} gil / {listing.WorldName} / x{listing.Quantity:N0} / {FormatReviewAge(listing.ReviewedAt)}"));
    }

    private static string FormatQuality(UniversalisItemQuality quality)
    {
        return quality == UniversalisItemQuality.HighQuality ? "HQ" : "NQ";
    }

    private void PostError(string message)
    {
        _chatGui.Print(new XivChatEntry
        {
            Type = XivChatType.Echo,
            Message = new SeStringBuilder().AddText($"[Universalis] {message}").Build(),
        });
    }

    private static string FormatReviewAge(DateTimeOffset? reviewedAt)
    {
        if (reviewedAt == null)
        {
            return "確認時刻不明";
        }

        var elapsed = DateTimeOffset.UtcNow - reviewedAt.Value.ToUniversalTime();
        if (elapsed.TotalMinutes < 1)
        {
            return "たった今確認";
        }

        if (elapsed.TotalHours < 1)
        {
            return $"{Math.Max(1, (int)elapsed.TotalMinutes)}分前確認";
        }

        if (elapsed.TotalDays < 1)
        {
            return $"{Math.Max(1, (int)elapsed.TotalHours)}時間前確認";
        }

        return $"約{Math.Max(1, (int)elapsed.TotalDays)}日前確認 / データが古い可能性あり";
    }

    private static string FormatSaleAge(DateTimeOffset? soldAt)
    {
        if (soldAt == null)
        {
            return "販売時刻不明";
        }

        var elapsed = DateTimeOffset.UtcNow - soldAt.Value.ToUniversalTime();
        if (elapsed.TotalMinutes < 1)
        {
            return "たった今販売";
        }

        if (elapsed.TotalHours < 1)
        {
            return $"{Math.Max(1, (int)elapsed.TotalMinutes)}分前販売";
        }

        if (elapsed.TotalDays < 1)
        {
            return $"{Math.Max(1, (int)elapsed.TotalHours)}時間前販売";
        }

        return $"約{Math.Max(1, (int)elapsed.TotalDays)}日前販売";
    }

    private static string GetPluginVersion()
    {
        return Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
    }

    private sealed record MarketScope(string TargetName, string DisplayName);

    private sealed record CachedResult(LowestPriceResult Result, DateTimeOffset CachedAt);

    internal sealed record ListingResult(
        long PricePerUnit,
        long Total,
        long Quantity,
        string WorldName,
        bool Hq,
        DateTimeOffset? ReviewedAt);

    internal sealed record LowestPriceResult(
        IReadOnlyList<ListingResult> Listings,
        bool Hq,
        string ScopeName,
        LatestSaleResult? LatestSale);

    internal sealed record LatestSaleResult(
        long PricePerUnit,
        long Quantity,
        string WorldName,
        DateTimeOffset? SoldAt);

    internal sealed class UniversalisDataCenter
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("region")]
        public string Region { get; set; } = string.Empty;

        [JsonPropertyName("worlds")]
        public IReadOnlyList<uint> Worlds { get; set; } = Array.Empty<uint>();
    }

    private sealed class UniversalisMarketData
    {
        [JsonPropertyName("dcName")]
        public string? DcName { get; set; }

        [JsonPropertyName("worldName")]
        public string? WorldName { get; set; }

        [JsonPropertyName("lastUploadTime")]
        public long LastUploadTime { get; set; }

        [JsonPropertyName("listings")]
        public List<UniversalisListing> Listings { get; set; } = new();

        [JsonPropertyName("recentHistory")]
        public List<UniversalisHistoryEntry> RecentHistory { get; set; } = new();
    }

    private sealed class UniversalisListing
    {
        [JsonPropertyName("pricePerUnit")]
        public long PricePerUnit { get; set; }

        [JsonPropertyName("quantity")]
        public long Quantity { get; set; }

        [JsonPropertyName("total")]
        public long Total { get; set; }

        [JsonPropertyName("hq")]
        public bool Hq { get; set; }

        [JsonPropertyName("worldName")]
        public string? WorldName { get; set; }

        [JsonPropertyName("lastReviewTime")]
        public long LastReviewTime { get; set; }
    }

    private sealed class UniversalisHistoryEntry
    {
        [JsonPropertyName("pricePerUnit")]
        public long PricePerUnit { get; set; }

        [JsonPropertyName("quantity")]
        public long Quantity { get; set; }

        [JsonPropertyName("hq")]
        public bool Hq { get; set; }

        [JsonPropertyName("worldName")]
        public string? WorldName { get; set; }

        [JsonPropertyName("timestamp")]
        public long Timestamp { get; set; }
    }
}

public enum UniversalisItemQuality
{
    Normal,
    HighQuality,
}
