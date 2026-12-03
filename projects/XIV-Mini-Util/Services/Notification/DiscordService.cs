// Path: projects/XIV-Mini-Util/Services/DiscordService.cs
using Dalamud.Plugin.Services;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using XivMiniUtil.Models.Submarine;
using XivMiniUtil.Windows;

namespace XivMiniUtil.Services.Notification;

public class DiscordService : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly CancellationToken _shutdownToken;
    private readonly Configuration _configuration;
    private readonly IPluginLog _pluginLog;
    private readonly IChatGui _chatGui;

    public DiscordService(Configuration configuration, IPluginLog pluginLog, IChatGui chatGui)
    {
        _configuration = configuration;
        _pluginLog = pluginLog;
        _chatGui = chatGui;
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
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
            await SendPayloadAsync(payload, isTest: true);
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
    public async Task SendDispatchNotificationAsync(string characterName, string world, List<SubmarineData> submarines)
    {
        if (!_configuration.SubmarineNotificationEnabled || string.IsNullOrWhiteSpace(_configuration.DiscordWebhookUrl))
        {
            return;
        }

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

        try
        {
            await SendPayloadAsync(payload).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The plugin unloaded or the notification settings changed.
        }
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

    private async Task SendPayloadAsync(DiscordNotificationPayload payload, bool isTest = false)
    {
        var url = _configuration.DiscordWebhookUrl;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint)
            || (endpoint.Scheme != Uri.UriSchemeHttps && endpoint.Scheme != Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException("Invalid Discord webhook URL.");
        }

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        });
        var maxRetries = Math.Clamp(_configuration.NotificationRateLimitRetryMax, 0, 10);

        for (var attempt = 0; ; attempt++)
        {
            _shutdownToken.ThrowIfCancellationRequested();
            if ((!isTest && !_configuration.SubmarineNotificationEnabled)
                || !string.Equals(url, _configuration.DiscordWebhookUrl, StringComparison.Ordinal))
            {
                throw new OperationCanceledException();
            }

            var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt));
            HttpResponseMessage? response = null;
            try
            {
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                response = await _httpClient.PostAsync(endpoint, content, _shutdownToken).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (!_shutdownToken.IsCancellationRequested)
            {
                if (attempt >= maxRetries) throw new HttpRequestException("Discord network request failed.");
            }
            catch (OperationCanceledException) when (!_shutdownToken.IsCancellationRequested)
            {
                if (attempt >= maxRetries) throw new TimeoutException("Discord request timed out.");
            }

            using (response)
            {
                if (response != null)
                {
                    if (response.IsSuccessStatusCode) return;

                    var status = (int)response.StatusCode;
                    if ((status != 429 && status < 500) || attempt >= maxRetries)
                    {
                        throw new HttpRequestException($"Discord API returned HTTP {status}.", null, response.StatusCode);
                    }

                    var retryAfter = response.Headers.RetryAfter;
                    var serverDelay = retryAfter?.Delta ?? retryAfter?.Date - DateTimeOffset.UtcNow;
                    if (serverDelay > delay) delay = serverDelay.Value;
                }
            }

            // Task.Delay has a finite upper bound. Honor longer Retry-After values in chunks.
            while (delay > TimeSpan.Zero)
            {
                var chunk = delay > TimeSpan.FromHours(1) ? TimeSpan.FromHours(1) : delay;
                await Task.Delay(chunk, _shutdownToken).ConfigureAwait(false);
                delay -= chunk;
            }
        }
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        _httpClient.Dispose();
        _shutdown.Dispose();
    }
}
