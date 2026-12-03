// Path: projects/XIV-Mini-Util/Services/SubmarineService.cs
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using XivMiniUtil.Models.Submarine;
using XivMiniUtil.Services.Notification;

namespace XivMiniUtil.Services.Submarine;

public sealed unsafe class SubmarineService : IDisposable
{
    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly IObjectTable _objectTable;
    private readonly IPlayerState _playerState;
    private readonly IPluginLog _pluginLog;
    private readonly Configuration _configuration;
    private readonly SubmarineDataStorage _storage;
    private readonly DiscordService _discordService;

    private long _nextPoll;
    private readonly SubmarineRosterObservation _rosterObservation = new();
    private readonly Dictionary<ulong, SubmarineVoyageNotifications> _voyagesByCharacter = new();

    public SubmarineService(
        IFramework framework,
        IClientState clientState,
        IObjectTable objectTable,
        IPlayerState playerState,
        IPluginLog pluginLog,
        Configuration configuration,
        SubmarineDataStorage storage,
        DiscordService discordService)
    {
        _framework = framework;
        _clientState = clientState;
        _objectTable = objectTable;
        _playerState = playerState;
        _pluginLog = pluginLog;
        _configuration = configuration;
        _storage = storage;
        _discordService = discordService;

        _framework.Update += OnUpdate;
        _clientState.Logout += OnLogout;
        _clientState.TerritoryChanged += OnTerritoryChanged;
    }

    private void OnUpdate(IFramework _)
    {
        var tick = Environment.TickCount64;
        if (tick < _nextPoll) return;
        _nextPoll = tick + 5000;
        _storage.CheckAndSaveIfNeeded();
        if (!_configuration.SubmarineTrackerEnabled || !_storage.HasLoadedData) return;

        var now = DateTime.UtcNow;
        var data = TryReadSubmarineData(now);
        if (data is { } read && _rosterObservation.CanApply(
                _storage.Get(read.ContentId)?.Submarines ?? [], read.Submarines))
        {
            if (!_voyagesByCharacter.TryGetValue(read.ContentId, out var voyages))
                _voyagesByCharacter.Add(read.ContentId, voyages = new());
            voyages.Observe(read.Submarines, _configuration.SubmarineNotificationEnabled);
            _storage.Update(read.ContentId, read.CharacterName, read.Submarines, now);
        }
        else if (data == null)
        {
            _rosterObservation.Reset();
        }

        var player = _objectTable.LocalPlayer;
        if (_clientState.IsLoggedIn && player != null && _voyagesByCharacter.TryGetValue(_playerState.ContentId, out var active))
            active.SendPending(_configuration.SubmarineNotificationEnabled, tick, _configuration.NotificationRateLimitRetryMax, pending =>
                SubmarineNotificationDispatcher.SendSafeAsync(_discordService, _pluginLog,
                    player.Name.TextValue, player.HomeWorld.Value.Name.ToString(), pending));
    }

    private void OnLogout(int type, int code)
    {
        _rosterObservation.Reset();
        foreach (var voyages in _voyagesByCharacter.Values)
            voyages.BeginSession();
        _storage.Save();
    }

    private void OnTerritoryChanged(uint territoryId)
    {
        _rosterObservation.Reset();
        _storage.Save();
    }

    private (ulong ContentId, string CharacterName, List<SubmarineData> Submarines)? TryReadSubmarineData(DateTime nowUtc)
    {
        var player = _objectTable.LocalPlayer;
        if (!_clientState.IsLoggedIn || player == null) return null;

        var housing = HousingManager.Instance();
        if (housing == null || !housing->IsInWorkshop()) return null;
        var workshop = housing->WorkshopTerritory;
        if (workshop == null || !workshop->IsLoaded()) return null;

        var submarines = new List<SubmarineData>();
        foreach (ref var entry in workshop->Submersible.Data)
        {
            var name = entry.NameString;
            if (entry.RankId == 0 && entry.RegisterTime == 0 && entry.ReturnTime == 0 && string.IsNullOrEmpty(name)) continue;
            if (entry.RankId == 0 || entry.RegisterTime == 0 || string.IsNullOrWhiteSpace(name)) return null;

            var registerTime = DateTime.UnixEpoch.AddSeconds(entry.RegisterTime);
            var returnTime = DateTime.UnixEpoch.AddSeconds(entry.ReturnTime);
            if (submarines.Any(sub => sub.Name == name && sub.RegisterTime == registerTime)) return null;
            var status = entry.ReturnTime == 0 ? SubmarineStatus.Unknown
                : nowUtc < returnTime ? SubmarineStatus.Exploring : SubmarineStatus.Completed;
            submarines.Add(new SubmarineData
            {
                Name = name,
                Rank = entry.RankId,
                RegisterTime = registerTime,
                ReturnTime = returnTime,
                Status = status,
            });
        }

        return (_playerState.ContentId, player.Name.TextValue, submarines);
    }

    public void Dispose()
    {
        _framework.Update -= OnUpdate;
        _clientState.Logout -= OnLogout;
        _clientState.TerritoryChanged -= OnTerritoryChanged;

        _storage.Save();
    }
}

internal sealed class SubmarineRosterObservation
{
    private (string Name, DateTime Registered)[]? _possibleShrink;

    internal bool CanApply(IReadOnlyList<SubmarineData> previous, IReadOnlyList<SubmarineData> current)
    {
        var currentRoster = GetRoster(current);
        if (GetRoster(previous).All(currentRoster.Contains))
        {
            Reset();
            return true;
        }

        // Even a loaded workshop can expose a partially populated roster during an update.
        if (_possibleShrink != null && _possibleShrink.SequenceEqual(currentRoster))
        {
            Reset();
            return true;
        }
        _possibleShrink = currentRoster;
        return false;
    }

    internal void Reset() => _possibleShrink = null;

    private static (string, DateTime)[] GetRoster(IReadOnlyList<SubmarineData> submarines) =>
        submarines.Select(sub => (sub.Name, sub.RegisterTime)).Order().ToArray();
}

internal sealed class SubmarineVoyageNotifications
{
    private readonly HashSet<(string Name, DateTime Registered, DateTime Returns)> _observed = new();
    private Task<DiscordDelivery>? _sending;
    private readonly Queue<IReadOnlyList<SubmarineData>> _pending = new();
    private bool _hasBaseline;
    private int _retries;
    private long _retryAt;

    internal IReadOnlyList<SubmarineData>? Pending => _pending.TryPeek(out var next) ? next : null;

    internal void Observe(IReadOnlyList<SubmarineData> submarines, bool notificationEnabled = true)
    {
        if (submarines.Count != 0 && submarines.All(sub => sub.Status == SubmarineStatus.Exploring))
        {
            var hasNewVoyage = false;
            foreach (var sub in submarines)
                hasNewVoyage |= _observed.Add((sub.Name, sub.RegisterTime, sub.ReturnTime));
            if (hasNewVoyage && _hasBaseline && notificationEnabled)
                _pending.Enqueue(submarines);
        }
        _hasBaseline = true;
    }

    internal void SendPending(bool notificationEnabled, long now, int maxRetries,
        Func<IReadOnlyList<SubmarineData>, Task<DiscordDelivery>> send)
    {
        if (_sending is { IsCompleted: true } sent)
        {
            Complete(sent.GetAwaiter().GetResult(), now, maxRetries);
            _sending = null;
        }
        if (_sending == null && notificationEnabled && now >= _retryAt && Pending is { } pending)
            _sending = send(pending);
    }

    internal void Complete(DiscordDelivery delivery, long now, int maxRetries)
    {
        if (delivery.Result == DiscordDeliveryResult.Deferred)
            return;

        if (delivery.Result == DiscordDeliveryResult.RateLimited)
        {
            var delay = delivery.RetryAfter ?? TimeSpan.FromSeconds(5);
            _retryAt = now + Math.Max(0, (long)Math.Ceiling(delay.TotalMilliseconds));
        }

        if (delivery.Result is DiscordDeliveryResult.RateLimited or DiscordDeliveryResult.Retryable
            && _retries < Math.Clamp(maxRetries, 0, 10))
        {
            _retries++;
            return;
        }

        // An ambiguous response may already have been delivered.
        _pending.TryDequeue(out _);
        _retries = 0;
    }

    internal void BeginSession() => _hasBaseline = false;
}
