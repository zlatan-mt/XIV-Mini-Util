namespace XivMiniUtil.Services.TitleBackground;

internal enum TitleBackgroundLobbyPresence { Unavailable, PreLogin, LoggedIn }
internal enum TitleBackgroundSessionAction { Pause, Update, Start, Stop }

internal static class TitleBackgroundSessionLifecycle
{
    public static TitleBackgroundLobbyPresence GetPresence(bool clientLoggedIn, bool lobbyAvailable, bool lobbyLoggedIn)
        => clientLoggedIn || lobbyLoggedIn ? TitleBackgroundLobbyPresence.LoggedIn
            : lobbyAvailable ? TitleBackgroundLobbyPresence.PreLogin : TitleBackgroundLobbyPresence.Unavailable;

    public static bool ShouldWait(bool enabled, bool hooksReady) => enabled && !hooksReady;

    public static TitleBackgroundSessionAction OnFrame(TitleBackgroundLobbyPresence presence, bool hooksReady, bool waiting)
        => presence switch
        {
            TitleBackgroundLobbyPresence.PreLogin when hooksReady => TitleBackgroundSessionAction.Update,
            TitleBackgroundLobbyPresence.PreLogin when waiting => TitleBackgroundSessionAction.Start,
            TitleBackgroundLobbyPresence.LoggedIn when hooksReady => TitleBackgroundSessionAction.Stop,
            _ => TitleBackgroundSessionAction.Pause,
        };
}

internal sealed class TitleBackgroundLobbyTransition
{
    private GameLobbyType _target = GameLobbyType.None;
    private int _loadDepth;

    public int Generation { get; private set; }
    public bool LoadInProgress => _loadDepth != 0;
    public bool HasTarget => _target != GameLobbyType.None;

    public GameLobbyType Resolve(GameLobbyType current) => HasTarget ? _target : current;
    public bool IsCurrent(int generation) => generation == Generation;

    public void Reset(bool preserveTransition = false)
    {
        Generation++;
        if (!preserveTransition)
            _target = GameLobbyType.None;
    }

    // The most recent Load owns the target even after its callback returns.
    public void BeginLoad(GameLobbyType map)
    {
        _target = map;
        _loadDepth++;
    }

    public void EndLoad() => _loadDepth--;

    public void SetTarget(GameLobbyType map) => _target = map;

    public void Consume(int generation)
    {
        if (IsCurrent(generation))
            _target = GameLobbyType.None;
    }
}
