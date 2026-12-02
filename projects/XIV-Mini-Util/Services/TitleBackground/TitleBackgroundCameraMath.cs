using System.Numerics;

namespace XivMiniUtil.Services.TitleBackground;

internal static class TitleBackgroundCameraMath
{
    public const float DefaultFovY = 1f;

    public static float ClampFovY(float value)
        => float.IsFinite(value) ? Math.Clamp(value, 0.01f, 180f) : DefaultFovY;

    public static bool IsFiniteVector(Vector3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    public static float NormalizeRadians(float value) => MathF.IEEERemainder(value, 2f * MathF.PI);
}
