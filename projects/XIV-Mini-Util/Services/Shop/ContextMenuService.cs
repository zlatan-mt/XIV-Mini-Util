// Path: projects/XIV-Mini-Util/Services/ContextMenuService.cs
// Description: アイテム右クリックメニューに販売場所検索を追加する
// Reason: コンテキストメニュー処理を独立させて保守性を高めるため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/ShopSearchService.cs, projects/XIV-Mini-Util/Services/ShopDataCache.cs, projects/XIV-Mini-Util/Plugin.cs
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using XivMiniUtil.Services.Market;

namespace XivMiniUtil.Services.Shop;

public sealed class ContextMenuService : IDisposable
{
    private const string SearchLabel = "販売場所を検索";
    private const string UniversalisSearchLabel = "Universalisで価格確認";

    private readonly IContextMenu _contextMenu;
    private readonly IGameGui _gameGui;
    private readonly IDataManager _dataManager;
    private readonly ShopSearchService _shopSearchService;
    private readonly ShopDataCache _shopDataCache;
    private readonly UniversalisMarketService _universalisMarketService;
    private readonly IPluginLog _pluginLog;
    private readonly ColorantItemResolver _colorantItemResolver;

    public ContextMenuService(
        IContextMenu contextMenu,
        IGameGui gameGui,
        IDataManager dataManager,
        ShopSearchService shopSearchService,
        ShopDataCache shopDataCache,
        UniversalisMarketService universalisMarketService,
        IPluginLog pluginLog)
    {
        _contextMenu = contextMenu;
        _gameGui = gameGui;
        _dataManager = dataManager;
        _shopSearchService = shopSearchService;
        _shopDataCache = shopDataCache;
        _universalisMarketService = universalisMarketService;
        _pluginLog = pluginLog;
        _colorantItemResolver = new ColorantItemResolver(gameGui, shopDataCache);

        _contextMenu.OnMenuOpened += OnMenuOpened;
    }

    public void Dispose()
    {
        _contextMenu.OnMenuOpened -= OnMenuOpened;
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        var addonName = args.AddonName ?? string.Empty;
        if (args.Target == null || !TryGetItemContext(args.Target, addonName, out var itemContext))
        {
            return;
        }

        var itemId = itemContext.ItemId;
        var isReady = _shopDataCache.IsInitialized;
        var hasData = _shopDataCache.HasShopData(itemId);
        var isMarketable = IsMarketableItem(itemId);
        var hasSale = hasData || _shopDataCache.HasNpcSale(itemId);
        var label = BuildMenuLabel(isReady, hasData, hasSale);

        // MenuItemはNameとOnClickedを明示的に設定する
        // PrefixCharを設定して警告を回避（大文字でボックスレターアイコンになる）
        var menuItem = new MenuItem
        {
            Name = new SeStringBuilder().AddText(label).Build(),
            OnClicked = _ => { if (isReady && hasSale) _shopSearchService.Search(itemId); },
            IsEnabled = isReady && hasSale,
            PrefixChar = 'M', // M for Mini-Util
        };

        args.AddMenuItem(menuItem);

        var universalisMenuItem = new MenuItem
        {
            Name = new SeStringBuilder().AddText(BuildUniversalisMenuLabel(isMarketable, itemContext.Quality)).Build(),
            OnClicked = _ =>
            {
                if (isMarketable) _universalisMarketService.CheckLowestPrice(itemId, itemContext.Quality);
            },
            PrefixChar = 'U',
            IsEnabled = isMarketable,
        };

        args.AddMenuItem(universalisMenuItem);
    }

    private bool TryGetItemContext(object target, string addonName, out ItemContext itemContext)
    {
        if (target is MenuTargetInventory inventoryTarget && inventoryTarget.TargetItem is { ItemId: not 0 } inventoryItem)
        {
            itemContext = CreateItemContext(inventoryItem.ItemId);
            return itemContext.ItemId != 0;
        }

        if (addonName == "ColorantColoring")
        {
            itemContext = CreateItemContext(_colorantItemResolver.TryGetItemIdFromAddon());
            return itemContext.ItemId != 0;
        }

        if (target is MenuTargetDefault { TargetContentId: not 0 } or MenuTargetDefault { TargetObject: not null }
            || string.IsNullOrEmpty(addonName))
        {
            itemContext = default;
            return false;
        }

        var agentItemId = GetRawItemIdFromAgent(addonName);
        itemContext = CreateItemContext(agentItemId != 0 ? agentItemId : _gameGui.HoveredItem);
        return itemContext.ItemId != 0;
    }

    private unsafe uint GetRawItemIdFromAgent(string addonName)
    {
        try
        {
            uint itemId = 0;

            switch (addonName)
            {
                case "ChatLog":
                    var agentChatLog = AgentChatLog.Instance();
                    if (agentChatLog != null)
                    {
                        itemId = agentChatLog->ContextItemId;
                    }
                    break;

                case "RecipeNote":
                    var agentRecipeNote = AgentRecipeNote.Instance();
                    if (agentRecipeNote != null)
                    {
                        itemId = agentRecipeNote->ContextMenuResultItemId;
                    }
                    break;

                case "ItemSearch":
                    var agentContext = AgentContext.Instance();
                    if (agentContext != null)
                    {
                        itemId = (uint)agentContext->UpdateCheckerParam;
                    }
                    break;
            }

            return itemId;
        }
        catch (Exception ex)
        {
            _pluginLog.Warning(ex, $"Agent経由のItemId取得に失敗: {addonName}");
            return 0;
        }
    }

    private static string BuildMenuLabel(bool isReady, bool hasData, bool hasSale)
    {
        if (!isReady)
        {
            return $"{SearchLabel} (準備中)";
        }

        if (!hasData)
        {
            return hasSale ? $"{SearchLabel} (位置不明)" : $"{SearchLabel} (販売なし)";
        }

        return SearchLabel;
    }

    private static string BuildUniversalisMenuLabel(bool isMarketable, UniversalisItemQuality quality)
    {
        var qualityLabel = quality == UniversalisItemQuality.HighQuality ? "HQ" : "NQ";
        var label = $"{UniversalisSearchLabel} ({qualityLabel})";
        return isMarketable ? label : $"{label} (取引不可)";
    }

    private bool IsMarketableItem(uint itemId)
    {
        var normalizedItemId = NormalizeItemId(itemId);
        var item = _dataManager.Excel.GetSheet<Item>().GetRowOrDefault(normalizedItemId);
        return item.HasValue && item.Value.ItemSearchCategory.RowId != 0;
    }

    internal static uint NormalizeItemId(uint itemId)
    {
        return ShopItemIdentity.Normalize(itemId);
    }

    internal static UniversalisItemQuality GetItemQuality(uint itemId)
    {
        return ShopItemIdentity.GetQuality(itemId);
    }

    private static uint NormalizeItemId(ulong itemId)
    {
        return ShopItemIdentity.Normalize(itemId);
    }

    private static UniversalisItemQuality GetItemQuality(ulong itemId)
    {
        return ShopItemIdentity.GetQuality(itemId);
    }

    private static ItemContext CreateItemContext(ulong rawItemId)
    {
        return new ItemContext(NormalizeItemId(rawItemId), GetItemQuality(rawItemId));
    }

    private readonly record struct ItemContext(uint ItemId, UniversalisItemQuality Quality);
}
