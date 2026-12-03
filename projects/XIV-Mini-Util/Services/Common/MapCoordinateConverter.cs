// Path: projects/XIV-Mini-Util/Services/MapCoordinateConverter.cs
// Description: FFXIV座標変換の共通処理を提供する
// Reason: 座標変換ロジックを集約し重複を削減するため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/NpcLocationResolver.cs, projects/XIV-Mini-Util/Services/TeleportService.cs
using System;

namespace XivMiniUtil.Services.Common;

internal static class MapCoordinateConverter
{
    public static float ConvertFromFloat(float rawPosition, float offset, ushort sizeFactor, bool roundToTenth)
    {
        var value = ConvertCore(rawPosition, offset, sizeFactor);
        return roundToTenth ? MathF.Round(value, 1, MidpointRounding.AwayFromZero) : value;
    }

    // MapMarker coordinates are already offset into the map texture.
    internal static float ConvertFromMarker(short pixel, ushort sizeFactor) =>
        1f + (pixel / 2048f) * (41f / (sizeFactor / 100f));

    private static float ConvertCore(float rawPosition, float offset, ushort sizeFactor) =>
        1f + (rawPosition + offset) * 0.02f + 2048f / sizeFactor;
}
