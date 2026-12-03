// Path: projects/XIV-Mini-Util/Services/Notification/DutyReadyNotificationService.cs
// Description: コンテンツ突入確認画面の表示を検知してWindows通知音を鳴らす
// Reason: FFXIV側の音量設定に依存しにくいシャキ通知を提供するため
using Dalamud.Plugin.Services;
using System.Diagnostics;
using System.Runtime.InteropServices;
using XivMiniUtil.Services.Common;

namespace XivMiniUtil.Services.Notification;

public sealed class DutyReadyNotificationService : IDisposable
{
    private const uint MbIconExclamation = 0x00000030;
    private const uint SndAsync = 0x0001;
    private const uint SndNodefault = 0x0002;
    private const uint SndFilename = 0x00020000;
    private static readonly string AlarmSoundPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "Media",
        "Alarm05.wav");

    private readonly IFramework _framework;
    private readonly Configuration _configuration;
    private readonly AddonStateTracker _addonStateTracker;
    private readonly DutyReadySoundPlayback _playback;
    private readonly Func<bool> _isGameWindowInactive;

    private (string Name, int CloseVersion)? _visiblePopup;
    private bool _triggeredForCurrentVisible;
    private bool _mutedForCurrentVisible;
    private bool _isRinging;
    private long _ringingStartedAt;
    private long _lastPlayedAt;
    private long _nextWindowCheckAt;
    private bool _gameWindowInactive;
    public DutyReadyNotificationService(
        IFramework framework,
        Configuration configuration,
        AddonStateTracker addonStateTracker,
        IPluginLog pluginLog)
        : this(framework, configuration, addonStateTracker, new DutyReadySoundPlayback(pluginLog,
            () => File.Exists(AlarmSoundPath) && PlaySound(AlarmSoundPath, IntPtr.Zero, SndFilename | SndAsync | SndNodefault),
            () => MessageBeep(MbIconExclamation), () => PlaySound(null, IntPtr.Zero, 0)), IsGameWindowInactive)
    {
    }

    internal DutyReadyNotificationService(IFramework framework, Configuration configuration,
        AddonStateTracker addonStateTracker, DutyReadySoundPlayback playback, Func<bool> isGameWindowInactive)
    {
        _framework = framework;
        _configuration = configuration;
        _addonStateTracker = addonStateTracker;
        _playback = playback;
        _isGameWindowInactive = isGameWindowInactive;

        _framework.Update += OnFrameworkUpdate;
    }

    public void PlayTest()
    {
        _playback.Play();
    }

    public void StopNotification()
    {
        StopRinging();
        _playback.Stop();
        UpdatePopup(GetVisibleDutyReadyPopup());
        _mutedForCurrentVisible = _visiblePopup.HasValue;
    }

    public void Dispose()
    {
        _framework.Update -= OnFrameworkUpdate;
        _playback.Stop();
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (!_configuration.DutyReadySoundNotificationEnabled)
        {
            StopRinging();
            return;
        }

        var now = Environment.TickCount64;
        var popup = GetVisibleDutyReadyPopup();
        var changed = popup != _visiblePopup;
        UpdatePopup(popup);
        var visible = popup.HasValue;
        if (visible && (changed || now >= _nextWindowCheckAt))
        {
            _gameWindowInactive = _isGameWindowInactive();
            _nextWindowCheckAt = now + 200;
        }

        if (visible
            && !_triggeredForCurrentVisible
            && !_mutedForCurrentVisible
            && _gameWindowInactive)
        {
            StartRinging(now);
            _triggeredForCurrentVisible = true;
        }

        if (_isRinging)
        {
            var duration = Math.Clamp(_configuration.DutyReadySoundDurationSeconds, 3, 30) * 1000;
            var timedOut = now - _ringingStartedAt >= duration;
            if (!visible || timedOut || !_gameWindowInactive)
            {
                StopRinging();
            }
            else if (now - _lastPlayedAt >= 1000)
            {
                _playback.Play();
                _lastPlayedAt = now;
            }
        }
    }

    private void UpdatePopup((string Name, int CloseVersion)? popup)
    {
        if (popup == _visiblePopup)
            return;

        StopRinging();
        _visiblePopup = popup;
        _triggeredForCurrentVisible = false;
        _mutedForCurrentVisible = false;
    }

    private (string Name, int CloseVersion)? GetVisibleDutyReadyPopup()
    {
        foreach (var addonName in GameUiConstants.DutyReadyConfirmAddonNames)
        {
            if (_addonStateTracker.GetSnapshot(addonName).Visible)
            {
                return (addonName, _addonStateTracker.GetCloseVersion(addonName));
            }
        }

        return null;
    }

    private void StartRinging(long now)
    {
        _isRinging = true;
        _ringingStartedAt = now;
        _lastPlayedAt = now;
        _playback.Play();
    }

    private static bool IsGameWindowInactive()
    {
        using var currentProcess = Process.GetCurrentProcess();

        var gameWindow = currentProcess.MainWindowHandle;
        if (gameWindow == IntPtr.Zero)
        {
            return false;
        }

        return IsIconic(gameWindow) || GetForegroundWindow() != gameWindow;
    }

    private void StopRinging()
    {
        if (_isRinging)
        {
            _playback.Stop();
        }

        _isRinging = false;
    }

    [DllImport("user32.dll", SetLastError = false)]
    private static extern bool MessageBeep(uint uType);

    [DllImport("user32.dll", SetLastError = false)]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = false)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern bool PlaySound(string? pszSound, IntPtr hmod, uint fdwSound);
}

internal sealed class DutyReadySoundPlayback(IPluginLog log, Func<bool> playWave, Func<bool> beep, Action stopWave)
{
    private bool _ownsPlayback;

    internal void Play()
    {
        try
        {
            if (playWave())
            {
                _ownsPlayback = true;
                return;
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Duty ready WAV playback failed.");
        }

        try
        {
            if (!beep()) log.Warning("Duty ready notification sound playback failed.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Duty ready notification sound playback failed.");
        }
    }

    internal void Stop()
    {
        if (!_ownsPlayback) return;
        _ownsPlayback = false;
        try
        {
            stopWave();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Duty ready notification sound stop failed.");
        }
    }
}
