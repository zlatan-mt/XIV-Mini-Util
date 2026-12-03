// Path: projects/XIV-Mini-Util/Services/TitleBackground/TitleBackgroundPathHelper.cs
// Description: タイトル背景 TerritoryPath の正規化と validation path 生成を提供する
// Reason: hook/UI/設定から共通利用できる純粋ロジックとして退行を検出するため
namespace XivMiniUtil.Services.TitleBackground;

internal static class TitleBackgroundPathHelper
{
    private const string BgPrefix = "bg/";
    private const string LvbExtension = ".lvb";

    public static string NormalizeTerritoryPathInput(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var normalized = input.Trim().Replace('\\', '/');
        while (normalized.Contains("//", StringComparison.Ordinal))
        {
            normalized = normalized.Replace("//", "/", StringComparison.Ordinal);
        }

        if (normalized.StartsWith(BgPrefix, StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[BgPrefix.Length..];
        }

        if (normalized.EndsWith(LvbExtension, StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^LvbExtension.Length];
        }

        return normalized.Trim('/');
    }

    public static string BuildLvbPath(string normalizedTerritoryPath)
    {
        return string.IsNullOrWhiteSpace(normalizedTerritoryPath)
            ? string.Empty
            : $"{BgPrefix}{normalizedTerritoryPath}{LvbExtension}";
    }
}
