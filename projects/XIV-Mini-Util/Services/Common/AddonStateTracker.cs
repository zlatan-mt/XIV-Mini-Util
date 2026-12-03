// Path: projects/XIV-Mini-Util/Services/Common/AddonStateTracker.cs
// Description: AddonLifecycleからアドオンのロード/可視状態を追跡する
// Reason: 精選の調査ログでUI状態を確定させるため
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Plugin.Services;

namespace XivMiniUtil.Services.Common;

public sealed class AddonStateTracker : IDisposable
{
    private static readonly AddonEvent[] TrackedEvents =
    [
        AddonEvent.PostSetup,
        AddonEvent.PreShow,
        AddonEvent.PreUpdate,
        AddonEvent.PreDraw,
        AddonEvent.PreHide,
        AddonEvent.PreFinalize,
    ];

    private readonly IAddonLifecycle _addonLifecycle;
    private readonly IPluginLog _pluginLog;
    private readonly Dictionary<string, AddonState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IAddonLifecycle.AddonEventDelegate> _handlers = new(StringComparer.Ordinal);
    private readonly TimeSpan _visibleGrace = TimeSpan.FromSeconds(1);

    public AddonStateTracker(IAddonLifecycle addonLifecycle, IPluginLog pluginLog)
    {
        _addonLifecycle = addonLifecycle;
        _pluginLog = pluginLog;
    }

    public void Register(string addonName)
    {
        if (_states.ContainsKey(addonName))
        {
            return;
        }

        _states[addonName] = new AddonState();

        IAddonLifecycle.AddonEventDelegate handler = (evt, _) => OnAddonEvent(addonName, evt);
        _handlers[addonName] = handler;
        string[] addonNames = [addonName];
        foreach (var addonEvent in TrackedEvents)
        {
            _addonLifecycle.RegisterListener(addonEvent, addonNames, handler);
        }
    }

    internal int GetCloseVersion(string addonName) => _states.GetValueOrDefault(addonName)?.CloseVersion ?? 0;

    public AddonStateSnapshot GetSnapshot(string addonName, DateTime now)
    {
        if (!_states.TryGetValue(addonName, out var state))
        {
            return new AddonStateSnapshot(false, false, null, null);
        }

        var loaded = state.IsLoaded;
        var visible = loaded && state.LastPreDrawAt.HasValue && now - state.LastPreDrawAt.Value <= _visibleGrace;
        return new AddonStateSnapshot(loaded, visible, state.LastPreUpdateAt, state.LastPreDrawAt);
    }

    public void Dispose()
    {
        foreach (var (addonName, handler) in _handlers)
        {
            string[] addonNames = [addonName];
            foreach (var addonEvent in TrackedEvents)
            {
                _addonLifecycle.UnregisterListener(addonEvent, addonNames, handler);
            }
        }

        _states.Clear();
        _handlers.Clear();
    }

    private void OnAddonEvent(string addonName, AddonEvent addonEvent)
    {
        if (!_states.TryGetValue(addonName, out var state))
        {
            return;
        }

        var now = DateTime.UtcNow;
        var changed = false;

        switch (addonEvent)
        {
            case AddonEvent.PostSetup:
            case AddonEvent.PreShow:
                state.IsHidden = false;
                break;
            case AddonEvent.PreUpdate:
                if (!state.IsLoaded)
                {
                    state.IsLoaded = true;
                    changed = true;
                }

                state.LastPreUpdateAt = now;
                break;
            case AddonEvent.PreDraw:
                if (!state.IsHidden) state.LastPreDrawAt = now;
                break;
            case AddonEvent.PreHide:
                state.IsHidden = true;
                state.CloseVersion++;
                state.LastPreDrawAt = null;
                break;
            case AddonEvent.PreFinalize:
                state.IsHidden = true;
                state.CloseVersion++;
                changed = state.IsLoaded;
                state.IsLoaded = false;
                state.LastPreUpdateAt = null;
                state.LastPreDrawAt = null;

                break;
        }

        if (changed)
        {
            _pluginLog.Debug($"[AddonState] {addonName} loaded={state.IsLoaded}");
        }
    }

    private sealed class AddonState
    {
        public bool IsLoaded { get; set; }
        public bool IsHidden { get; set; }
        public int CloseVersion { get; set; }
        public DateTime? LastPreUpdateAt { get; set; }
        public DateTime? LastPreDrawAt { get; set; }
    }

    public sealed record AddonStateSnapshot(
        bool Loaded,
        bool Visible,
        DateTime? LastPreUpdateAt,
        DateTime? LastPreDrawAt);
}
