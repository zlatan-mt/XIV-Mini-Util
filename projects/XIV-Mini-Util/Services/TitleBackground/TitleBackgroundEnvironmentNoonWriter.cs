using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;

namespace XivMiniUtil.Services.TitleBackground;

internal static unsafe class TitleBackgroundEnvironmentNoonWriter
{
    // エオルゼア時間の正午（24h × 3600 秒の半分）。背景セッション中のみ毎フレーム上書きし、
    // ログインした瞬間に呼び出し側のゲートが外れて書込が止まる（post-login へはリークしない）。
    public const float NoonDayTimeSeconds = 43200f;

    public static bool TryApplyDayTimeSeconds(float dayTimeSeconds)
    {
        if (!float.IsFinite(dayTimeSeconds) || dayTimeSeconds < 0f || dayTimeSeconds >= 86400f)
        {
            return false;
        }

        var manager = EnvManager.Instance();
        if (manager == null)
        {
            return false;
        }

        manager->DayTimeSeconds = dayTimeSeconds;
        return true;
    }
}
