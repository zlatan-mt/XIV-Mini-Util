// Path: projects/XIV-Mini-Util/Services/DiscordService.cs
using Dalamud.Plugin.Services;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using XivMiniUtil.Models.Submarine;
using XivMiniUtil.Windows;

namespace XivMiniUtil.Services.Notification;

internal enum DiscordDeliveryResult
{
    Sent,
    Rejected,
    Unknown,
    Retryable,
    RateLimited,
    Deferred,
}

internal readonly record struct DiscordDelivery(DiscordDeliveryResult Result, TimeSpan? RetryAfter = null,
    HttpStatusCode? StatusCode = null);

public class DiscordService : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly CancellationToken _shutdownToken;
    private readonly Configuration _configuration;
    private readonly IPluginLog _pluginLog;
    private readonly IChatGui _chatGui;

    public DiscordService(Configuration configuration, IPluginLog pluginLog, IChatGui chatGui)
        : this(configuration, pluginLog, chatGui, new HttpClientHandler { AllowAutoRedirect = false }, Task.Delay)
    {
    }

    internal DiscordService(Configuration configuration, IPluginLog pluginLog, IChatGui chatGui,
        HttpMessageHandler handler, Func<TimeSpan, CancellationToken, Task> delay)
    {
        _configuration = configuration;
        _pluginLog = pluginLog;
        _chatGui = chatGui;
        _delay = delay;
        _httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        _shutdownToken = _shutdown.Token;
    }

    public async Task SendTestNotificationAsync()
    {
        if (string.IsNullOrWhiteSpace(_configuration.DiscordWebhookUrl))
        {
            _chatGui.Print("[XIV Mini Util] Discord Webhook URLが設定されていません。");
            return;
        }

        var japaneseCulture = new CultureInfo("ja-JP");
        var now = DateTime.Now;

        // ダミーの潜水艦データを生成
        var dummySubmarines = new List<(string Name, DateTime ReturnTime, double DurationHours)>
        {
            ("シャーク級1号", now.AddHours(12), 18.5),
            ("シャーク級2号", now.AddHours(14), 20.0),
            ("シャーク級3号", now.AddHours(16), 22.5),
            ("シャーク級4号", now.AddHours(18), 24.0),
        };

        var maxReturnTime = dummySubmarines.Max(s => s.ReturnTime);

        // 各潜水艦の情報をフォーマット
        var submarineLines = new List<string>();
        foreach (var sub in dummySubmarines.OrderBy(s => s.ReturnTime))
        {
            var returnTimeText = sub.ReturnTime.ToString("M/d(ddd) HH:mm", japaneseCulture);
            submarineLines.Add($"{sub.Name}  {returnTimeText} ({sub.DurationHours:F1}h)");
        }

        var relativeTimeText = GetRelativeTimeText(maxReturnTime);

        var payload = new DiscordNotificationPayload
        {
            Username = "XIV Mini Util",
            Embeds = new List<DiscordEmbed>
            {
                new DiscordEmbed
                {
                    Author = new DiscordAuthor
                    {
                        Name = "🧪 テスト通知 - TestChar@TestWorld - 4隻出航"
                    },
                    Description = $"🟠 帰還時間: {maxReturnTime.ToString("M/d(ddd) HH:mm", japaneseCulture)}\n```\n" +
                                  string.Join("\n", submarineLines) + "\n```",
                    Color = 0x808080, // Gray (テスト用)
                    Timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    Footer = new DiscordFooter { Text = $"🧪 TEST | {relativeTimeText}" }
                }
            }
        };

        try
        {
            if ((await SendPayloadAsync(payload, isTest: true)).Result != DiscordDeliveryResult.Sent)
                throw new InvalidOperationException("Discord delivery could not be confirmed.");
            _chatGui.Print("[XIV Mini Util] テスト通知を送信しました。");
        }
        catch (OperationCanceledException)
        {
            _chatGui.Print("[XIV Mini Util] テスト通知の送信を中止しました。");
        }
        catch (Exception ex)
        {
            _pluginLog.Error("Discord test notification failed ({0}).", ex.GetType().Name);
            _chatGui.Print("[XIV Mini Util] テスト通知の送信に失敗しました。");
        }
    }

    /// <summary>
    /// 全艦出航時の通知を送信する
    /// </summary>
    internal Task<DiscordDelivery> SendDispatchNotificationAsync(string characterName, string world, IReadOnlyList<SubmarineData> submarines)
    {
        if (!CanSend(_configuration.DiscordWebhookUrl, isTest: false))
            return Task.FromResult(new DiscordDelivery(DiscordDeliveryResult.Deferred));

        var japaneseCulture = new CultureInfo("ja-JP");

        // 最大帰還時刻を取得
        var maxReturnTime = submarines.Max(s => s.ReturnTime).ToLocalTime();

        // 各潜水艦の情報をフォーマット (コードブロック用に整列)
        var submarineLines = new List<string>();
        var nowUtc = DateTime.UtcNow;

        // 名前の最大幅を計算 (日本語文字は2幅としてカウント)
        int GetDisplayWidth(string s) => s.Sum(c => c > 127 ? 2 : 1);
        var maxNameWidth = submarines.Max(s => GetDisplayWidth(s.Name));

        foreach (var sub in submarines.OrderBy(s => s.ReturnTime))
        {
            // ReturnTime は UTC として扱う (Kind が Unspecified でも対応)
            var returnTimeUtc = sub.ReturnTime.Kind == DateTimeKind.Local
                ? sub.ReturnTime.ToUniversalTime()
                : DateTime.SpecifyKind(sub.ReturnTime, DateTimeKind.Utc);
            var returnTimeLocal = returnTimeUtc.ToLocalTime();
            var remaining = returnTimeUtc - nowUtc;

            // 残り時間: 0時間未満（過去）または異常に長い場合は "--h"
            string remainingText;
            if (remaining.TotalHours < 0 || remaining.TotalDays > 7)
            {
                remainingText = "-- h";
            }
            else
            {
                remainingText = $"{remaining.TotalHours,3:F0} h";
            }

            // 名前をパディング
            var nameWidth = GetDisplayWidth(sub.Name);
            var paddedName = sub.Name + new string(' ', maxNameWidth - nameWidth);

            var returnTimeText = returnTimeLocal.ToString("M/d(ddd) HH:mm", japaneseCulture);
            submarineLines.Add($"{paddedName} {returnTimeText} ({remainingText})");
        }

        // 相対時間テキストを生成
        var relativeTimeText = GetRelativeTimeText(maxReturnTime);

        var payload = new DiscordNotificationPayload
        {
            Username = "XIV Mini Util",
            Embeds = new List<DiscordEmbed>
            {
                new DiscordEmbed
                {
                    Author = new DiscordAuthor
                    {
                        Name = $"{characterName}@{world} - {submarines.Count}隻出航"
                    },
                    Description = $"🟠 帰還時間: {maxReturnTime.ToString("M/d(ddd) HH:mm", japaneseCulture)}\n```\n" +
                                  string.Join("\n", submarineLines) + "\n```",
                    Color = 0xFFA500, // Orange
                    Timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    Footer = new DiscordFooter { Text = $"{relativeTimeText}•{MainWindow.BuildInfo}" }
                }
            }
        };

        return SendPayloadAsync(payload);
    }

    /// <summary>
    /// 相対時間テキストを生成（今日/明日/日付）
    /// </summary>
    private static string GetRelativeTimeText(DateTime targetTime)
    {
        var now = DateTime.Now;
        var today = now.Date;
        var targetDate = targetTime.Date;

        if (targetDate == today)
        {
            return $"今日 {targetTime:HH:mm}";
        }
        else if (targetDate == today.AddDays(1))
        {
            return $"明日 {targetTime:HH:mm}";
        }
        else
        {
            return targetTime.ToString("M/d HH:mm", new CultureInfo("ja-JP"));
        }
    }

    internal async Task<DiscordDelivery> SendPayloadAsync(DiscordNotificationPayload payload, bool isTest = false)
    {
        var url = _configuration.DiscordWebhookUrl;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps)
            return new(DiscordDeliveryResult.Rejected);

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        });
        var maxRetries = Math.Clamp(_configuration.NotificationRateLimitRetryMax, 0, 10);

        for (var attempt = 0; CanSend(url, isTest); attempt++)
        {
            var delivery = await SendOnceAsync(endpoint, json).ConfigureAwait(false);
            // The submarine queue owns its retries. Only manual test notifications wait here.
            if (!isTest || delivery.Result != DiscordDeliveryResult.RateLimited || attempt >= maxRetries)
                return delivery;

            var delay = delivery.RetryAfter ?? TimeSpan.FromSeconds(Math.Pow(2, attempt));
            try
            {
                while (delay > TimeSpan.Zero)
                {
                    if (!CanSend(url, isTest)) return new(DiscordDeliveryResult.Deferred);
                    var chunk = delay > TimeSpan.FromHours(1) ? TimeSpan.FromHours(1) : delay;
                    await _delay(chunk, _shutdownToken).ConfigureAwait(false);
                    delay -= chunk;
                }
            }
            catch (OperationCanceledException)
            {
                return new(DiscordDeliveryResult.Deferred);
            }
        }

        return new(DiscordDeliveryResult.Deferred);
    }

    private async Task<DiscordDelivery> SendOnceAsync(Uri endpoint, string json)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                _shutdownToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return new(DiscordDeliveryResult.Sent);

            var status = response.StatusCode;
            if (status == HttpStatusCode.TooManyRequests)
            {
                var retryAfter = response.Headers.RetryAfter;
                return new(DiscordDeliveryResult.RateLimited,
                    retryAfter?.Delta ?? retryAfter?.Date - DateTimeOffset.UtcNow, status);
            }
            return new(status == HttpStatusCode.RequestTimeout || (int)status >= 500
                ? DiscordDeliveryResult.Unknown : DiscordDeliveryResult.Rejected, StatusCode: status);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.NameResolutionError
            or HttpRequestError.SecureConnectionError
            || ex is { HttpRequestError: HttpRequestError.ConnectionError, InnerException: SocketException
                { SocketErrorCode: SocketError.ConnectionRefused } })
        {
            return new(DiscordDeliveryResult.Retryable);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or ObjectDisposedException)
        {
            return new(DiscordDeliveryResult.Unknown);
        }
    }

    private bool CanSend(string url, bool isTest) =>
        !_shutdownToken.IsCancellationRequested
        && (isTest || _configuration.SubmarineTrackerEnabled && _configuration.SubmarineNotificationEnabled)
        && string.Equals(url, _configuration.DiscordWebhookUrl, StringComparison.Ordinal);

    public void Dispose()
    {
        _shutdown.Cancel();
        _httpClient.Dispose();
        _shutdown.Dispose();
    }
}
