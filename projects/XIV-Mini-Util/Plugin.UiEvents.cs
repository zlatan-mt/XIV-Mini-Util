// Path: projects/XIV-Mini-Util/Plugin.UiEvents.cs
// Description: UIイベントを処理する
// Reason: コマンド処理とフレーム描画時の副作用を分離するため

using XivMiniUtil.Services.Shop;

namespace XivMiniUtil;

public sealed partial class Plugin
{
    private void OpenSettingsWindow()
    {
        _mainWindow.OpenSettingsTab();
    }

    private void OpenMainWindow()
    {
        _mainWindow.IsOpen = true;
    }

    private void OnShopSearchCompleted(SearchResult result)
    {
        var show = _configuration.ShopSearchWindowEnabled && result.Success && result.Locations.Count >= 4;
        _shopSearchResultWindow.IsOpen = false;
        if (show)
        {
            _shopSearchResultWindow.SetResult(result);
            _shopSearchResultWindow.IsOpen = true;
        }
    }
}