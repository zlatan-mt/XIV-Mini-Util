// Path: projects/XIV-Mini-Util/Services/Submarine/SubmarineNotificationDispatcher.cs
// Description: 潜水艦通知の非同期送信と例外観測を担当する
// Reason: unsafeなメモリ読取サービスの外でawaitを安全に完了するため

using Dalamud.Plugin.Services;
using XivMiniUtil.Models.Submarine;
using XivMiniUtil.Services.Notification;

namespace XivMiniUtil.Services.Submarine;

internal static class SubmarineNotificationDispatcher
{
    public static async Task<DiscordDelivery> SendSafeAsync(
        DiscordService discordService,
        IPluginLog pluginLog,
        string characterName,
        string world,
        IReadOnlyList<SubmarineData> submarines)
    {
        try
        {
            var delivery = await discordService.SendDispatchNotificationAsync(
                characterName,
                world,
                submarines).ConfigureAwait(false);
            if (delivery.Result == DiscordDeliveryResult.Rejected)
            {
                if (delivery.StatusCode is { } status)
                    pluginLog.Warning("Discarding submarine notification after Discord rejected it (HTTP {0}).", (int)status);
                else
                    pluginLog.Warning("Discarding submarine notification because its webhook URL is invalid.");
            }
            return delivery;
        }
        catch (Exception ex)
        {
            pluginLog.Error("Failed to send submarine dispatch notification ({0}).", ex.GetType().Name);
            return new(DiscordDeliveryResult.Unknown);
        }
    }
}
