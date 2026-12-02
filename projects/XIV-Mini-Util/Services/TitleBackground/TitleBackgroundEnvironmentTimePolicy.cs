namespace XivMiniUtil.Services.TitleBackground;

internal static class TitleBackgroundEnvironmentTimePolicy
{
    // エオルゼア時間の正午（既定）。
    public const float NoonDayTimeSeconds = TitleBackgroundEnvironmentNoonWriter.NoonDayTimeSeconds;

    // FRU クリア後ステージはエオルゼア時間の13時。
    public const int FruClockHour = 13;
    public const int FruClockMinute = 0;
    public const float FruDayTimeSeconds = (FruClockHour * 3600) + (FruClockMinute * 60);

    // candidate id から書き込むべき DayTimeSeconds を返す。FRU 以外は既存の正午固定を維持する。
    public static float ResolveDayTimeSeconds(string? candidateId)
    {
        return string.Equals(
            TitleBackgroundCharacterSelectOverrideCandidateRegistry.NormalizeId(candidateId),
            TitleBackgroundCharacterSelectOverrideCandidateRegistry.FruCandidateId,
            StringComparison.Ordinal)
            ? FruDayTimeSeconds
            : NoonDayTimeSeconds;
    }
}
