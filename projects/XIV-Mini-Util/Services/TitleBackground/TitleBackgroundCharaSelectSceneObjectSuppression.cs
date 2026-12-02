namespace XivMiniUtil.Services.TitleBackground;

internal static class TitleBackgroundCharaSelectSceneObjectSuppressionLogic
{
    private static readonly string[] FightTokens = ["_gmc", "_ice0", "_mag0", "_dst0", "sgvf_w_lvd_b", "sgvf_n4gw_b35"];
    private static readonly string[] SceneryTokens = ["_flo", "_plt", "_tree", "_enkei", "_a8_", "_lig", "_light"];

    public static bool ShouldSuppressSharedGroup(string path)
    {
        foreach (var token in SceneryTokens)
            if (path.Contains(token, StringComparison.OrdinalIgnoreCase))
                return false;

        foreach (var token in FightTokens)
            if (path.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;

        return false;
    }
}

internal sealed class TitleBackgroundCharaSelectSceneObjectSuppressionRuntimeState
{
    public const int WriteBudgetPerInstance = 8;
    public const int StableStreakTarget = 5;
    public const int NoMatchGracePasses = 120;
    public const int MaxPassesPerGeneration = 600;

    private readonly Dictionary<ulong, int> _writeAttempts = [];
    private int _generation;
    private int _passes;
    private int _stableStreak;
    private bool _everMatched;
    private bool _passMatched;
    private bool _passDirty;

    public int TotalWriteCalls { get; private set; }
    public string? StopReason { get; private set; }
    public bool Completed => StopReason != null;

    public void ArmForGeneration(int generation, bool rearm)
    {
        if (_generation == generation && !rearm)
            return;

        Reset();
        _generation = generation;
    }

    public void BeginPass()
    {
        _passes++;
        _passMatched = _passDirty = false;
    }

    public void ObserveMatch()
    {
        _passMatched = _everMatched = true;
    }

    public void MarkPassDirty() => _passDirty = true;

    public bool TryConsumeWriteBudget(ulong instanceKey)
    {
        _passDirty = true;
        _writeAttempts.TryGetValue(instanceKey, out var used);
        if (Completed || used >= WriteBudgetPerInstance)
            return false;

        _writeAttempts[instanceKey] = used + 1;
        TotalWriteCalls++;
        return true;
    }

    public void EndPass()
    {
        _stableStreak = _passMatched && !_passDirty ? _stableStreak + 1 : 0;
        if (_stableStreak >= StableStreakTarget)
            StopReason = "stable";
        else if (!_everMatched && _passes >= NoMatchGracePasses)
            StopReason = "no-matched-instances";
        else if (_passes >= MaxPassesPerGeneration)
            StopReason = "budget-exhausted";
    }

    public void Reset()
    {
        _generation = _passes = _stableStreak = TotalWriteCalls = 0;
        _everMatched = _passMatched = _passDirty = false;
        StopReason = null;
        _writeAttempts.Clear();
    }
}
