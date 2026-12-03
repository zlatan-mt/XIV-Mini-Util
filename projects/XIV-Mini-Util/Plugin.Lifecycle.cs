// Path: projects/XIV-Mini-Util/Plugin.Lifecycle.cs
// Description: イベント解除とサービス破棄を既存順序で実行する
// Reason: 依存先を破棄する前に購読を解除する順序を明示するため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/Materia/MateriaRetrievalService.cs, projects/XIV-Mini-Util/Services/MateriaExtractService.cs, projects/XIV-Mini-Util/Windows/MainWindow.cs

namespace XivMiniUtil;

public sealed partial class Plugin
{
    private bool _disposed;

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        UnregisterCommands();
        if (_windowSystem != null)
        {
            TryCleanup(() => _pluginInterface.UiBuilder.Draw -= _windowSystem.Draw);
            TryCleanup(() => _pluginInterface.UiBuilder.OpenMainUi -= OpenMainWindow);
            TryCleanup(() => _pluginInterface.UiBuilder.OpenConfigUi -= OpenSettingsWindow);
        }
        if (_shopSearchService != null)
            TryCleanup(() => _shopSearchService.OnSearchCompleted -= OnShopSearchCompleted);

        DisposeService(_mainWindow);
        DisposeService(_shopSearchResultWindow);
        DisposeService(_titleScreenBackgroundService);
        DisposeService(_charaSelectService);
        DisposeService(_dutyReadyNotificationService);
        DisposeService(_materiaRetrievalService);
        DisposeService(_materiaService);
        DisposeService(_desynthService);
        DisposeService(_addonStateTracker);
        DisposeService(_contextMenuService);
        DisposeService(_universalisMarketService);
        DisposeService(_submarineService);
        DisposeService(_submarineDataStorage);
        DisposeService(_discordService);
        DisposeService(_shopDataCache);
    }

    private void DisposeService(IDisposable? service)
    {
        if (service != null)
            TryCleanup(service.Dispose);
    }

    private void TryCleanup(Action cleanup)
    {
        try
        {
            cleanup();
        }
        catch (Exception ex)
        {
            _pluginLog.Warning(ex, "Failed to clean up a plugin resource.");
        }
    }
}
