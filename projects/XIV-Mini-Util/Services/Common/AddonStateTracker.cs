// Path: projects/XIV-Mini-Util/Services/Common/AddonStateTracker.cs
// Description: AddonLifecycleからアドオンのロード/可視状態を追跡する
// Reason: 精選の調査ログでUI状態を確定させるため
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace XivMiniUtil.Services.Common;

public sealed class AddonStateTracker : IDisposable
{
    private static readonly AddonEvent[] TrackedEvents =
    [
        AddonEvent.PreSetup,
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
    private readonly IGameGui _gameGui;

    public AddonStateTracker(IAddonLifecycle addonLifecycle, IPluginLog pluginLog, IGameGui gameGui)
    {
        _addonLifecycle = addonLifecycle;
        _pluginLog = pluginLog;
        _gameGui = gameGui;
    }

    public void Register(string addonName)
    {
        if (_states.ContainsKey(addonName))
        {
            return;
        }

        _states[addonName] = new AddonState();

        IAddonLifecycle.AddonEventDelegate handler = (evt, args) => OnAddonEvent(addonName, evt, args.Addon);
        _handlers[addonName] = handler;
        string[] addonNames = [addonName];
        foreach (var addonEvent in TrackedEvents)
        {
            _addonLifecycle.RegisterListener(addonEvent, addonNames, handler);
        }
    }

    internal int GetCloseVersion(string addonName) => _states.GetValueOrDefault(addonName)?.CloseVersion ?? 0;

    internal int GetOpenVersion(string addonName) => _states.GetValueOrDefault(addonName)?.OpenVersion ?? 0;

    public unsafe AddonStateSnapshot GetSnapshot(string addonName)
    {
        if (!_states.TryGetValue(addonName, out var state))
        {
            return new AddonStateSnapshot(false, false, null, null);
        }

        var addon = (AtkUnitBase*)(nint)_gameGui.GetAddonByName(addonName, 1);
        var loaded = addon != null && (nint)addon != state.FinalizedAddress;
        var visible = loaded && !state.IsHidden && addon->IsVisible;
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

    private void OnAddonEvent(string addonName, AddonEvent addonEvent, nint address)
    {
        if (!_states.TryGetValue(addonName, out var state))
        {
            return;
        }

        var now = DateTime.UtcNow;
        var changed = false;

        switch (addonEvent)
        {
            case AddonEvent.PreSetup:
                state.FinalizedAddress = 0;
                state.IsHidden = false;
                break;
            case AddonEvent.PostSetup:
            case AddonEvent.PreShow:
                state.FinalizedAddress = 0;
                state.IsHidden = false;
                state.OpenVersion++;
                changed = !state.IsLoaded;
                state.IsLoaded = true;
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
                state.FinalizedAddress = address;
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
        public int OpenVersion { get; set; }
        public nint FinalizedAddress { get; set; }
        public DateTime? LastPreUpdateAt { get; set; }
        public DateTime? LastPreDrawAt { get; set; }
    }

    public readonly record struct AddonStateSnapshot(
        bool Loaded,
        bool Visible,
        DateTime? LastPreUpdateAt,
        DateTime? LastPreDrawAt);
}
