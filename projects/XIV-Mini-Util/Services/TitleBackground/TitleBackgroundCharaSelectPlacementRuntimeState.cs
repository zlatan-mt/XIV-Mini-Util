using XivMiniUtil.Services.CharaSelect;

namespace XivMiniUtil.Services.TitleBackground;

internal sealed class TitleBackgroundCharaSelectPlacementRuntimeState
{
    private const int StableSampleTarget = 5;
    private const int CaptureFrameBudget = 480;
    private const int WriteBudget = 3;
    private CharaSelectActorIdentityKey _key;
    private CharaSelectIdentityResolveSource _source;
    private int _generation;
    private int _frames;
    private int _samples;
    private int _attempts;
    private TitleBackgroundPlacementPose _lastSample;

    public bool Confirmed { get; private set; }
    public TitleBackgroundPlacementPose LastPlacement { get; private set; }

    public bool Matches(int generation, CharaSelectActorIdentityKey key, CharaSelectIdentityResolveSource source)
        => generation > 0 && _generation == generation && _key == key && _source == source;

    public void Begin(int generation, CharaSelectActorIdentityKey key, CharaSelectIdentityResolveSource source)
    {
        Reset();
        _generation = generation;
        _key = key;
        _source = source;
    }

    public bool Observe(TitleBackgroundPlacementPose? sample)
    {
        if (_generation <= 0 || Confirmed || _attempts >= WriteBudget || _frames >= CaptureFrameBudget)
            return false;

        _frames++;
        if (sample is not { IsFinite: true } current)
        {
            _samples = 0;
            return false;
        }

        var stable = _samples > 0
            && TitleBackgroundCharaSelectPlacementLogic.IsPositionReadbackWithinEpsilon(_lastSample.Position, current.Position)
            && TitleBackgroundCharaSelectPlacementLogic.IsRotationReadbackWithinEpsilon(_lastSample.Rotation, current.Rotation);
        _samples = stable ? _samples + 1 : 1;
        _lastSample = current;
        return _samples >= StableSampleTarget;
    }

    public bool TryConsumeWrite(int generation, CharaSelectActorIdentityKey key, CharaSelectIdentityResolveSource source)
    {
        if (!Matches(generation, key, source) || Confirmed || _samples < StableSampleTarget || _attempts >= WriteBudget)
            return false;

        _attempts++;
        return true;
    }

    public void Confirm(TitleBackgroundPlacementPose pose)
    {
        LastPlacement = pose;
        Confirmed = true;
    }

    public void Reset()
    {
        _generation = _frames = _attempts = _samples = 0;
        _key = default;
        _source = default;
        Confirmed = false;
        LastPlacement = default;
    }
}
