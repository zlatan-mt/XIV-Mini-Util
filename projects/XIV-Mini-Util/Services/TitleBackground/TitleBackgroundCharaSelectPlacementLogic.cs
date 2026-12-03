using System.Numerics;

namespace XivMiniUtil.Services.TitleBackground;

internal readonly record struct TitleBackgroundPlacementPose(Vector3 Position, float Rotation)
{
    public bool IsFinite => TitleBackgroundCameraMath.IsFiniteVector(Position) && float.IsFinite(Rotation);
    public bool IsWithinWriteBounds => IsFinite && MathF.Abs(Position.X) <= 100000f
        && MathF.Abs(Position.Y) <= 100000f && MathF.Abs(Position.Z) <= 100000f;
}

internal static class TitleBackgroundCharaSelectPlacementLogic
{
    public const float CapturePositionEpsilon = 0.01f;
    private const float RotationEpsilon = 0.01f;

    public static bool IsPositionReadbackWithinEpsilon(Vector3 expected, Vector3 actual)
        => TitleBackgroundCameraMath.IsFiniteVector(expected) && TitleBackgroundCameraMath.IsFiniteVector(actual)
            && MathF.Abs(expected.X - actual.X) <= CapturePositionEpsilon
            && MathF.Abs(expected.Y - actual.Y) <= CapturePositionEpsilon
            && MathF.Abs(expected.Z - actual.Z) <= CapturePositionEpsilon;

    public static bool IsRotationReadbackWithinEpsilon(float expected, float actual)
        => float.IsFinite(expected) && float.IsFinite(actual)
            && MathF.Abs(TitleBackgroundCameraMath.NormalizeRadians(actual - expected)) <= RotationEpsilon;
}
