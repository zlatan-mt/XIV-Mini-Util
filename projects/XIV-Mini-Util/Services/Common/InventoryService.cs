// Path: projects/XIV-Mini-Util/Services/InventoryService.cs
// Description: インベントリとアーマリーチェストを走査してアイテム情報を提供する
// Reason: マテリア精製と分解の判定ロジックを集約するため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/Materia/MateriaExtractService.cs, projects/XIV-Mini-Util/Services/Desynth/DesynthService.cs, projects/XIV-Mini-Util/Models/Common/InventoryItemInfo.cs
using Dalamud.Game.ClientState;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using XivMiniUtil;
using XivMiniUtil.Models.Common;
using XivMiniUtil.Models.Desynth;

namespace XivMiniUtil.Services.Common;

public sealed class InventoryService
{
    private static readonly InventoryType[] InventoryContainers =
    [
        InventoryType.Inventory1,
        InventoryType.Inventory2,
        InventoryType.Inventory3,
        InventoryType.Inventory4,
    ];

    private static readonly InventoryType[] ArmoryContainers =
    [
        InventoryType.ArmoryMainHand,
        InventoryType.ArmoryOffHand,
        InventoryType.ArmoryHead,
        InventoryType.ArmoryBody,
        InventoryType.ArmoryHands,
        InventoryType.ArmoryWaist,
        InventoryType.ArmoryLegs,
        InventoryType.ArmoryFeets,
        InventoryType.ArmoryEar,
        InventoryType.ArmoryNeck,
        InventoryType.ArmoryWrist,
        InventoryType.ArmoryRings,
    ];

    private static readonly InventoryType[] EquippedContainers =
    [
        InventoryType.EquippedItems,
    ];

    private static readonly InventoryType[] AllContainers = [..InventoryContainers, ..ArmoryContainers, ..EquippedContainers];

    private readonly IClientState _clientState;
    private readonly IDataManager _dataManager;
    private readonly IPluginLog _pluginLog;

    public InventoryService(IClientState clientState, IDataManager dataManager, IPluginLog pluginLog)
    {
        _clientState = clientState;
        _dataManager = dataManager;
        _pluginLog = pluginLog;
    }

    public bool IsPlayerLoggedIn => _clientState.IsLoggedIn;

    public IEnumerable<InventoryItemInfo> GetExtractableItems()
    {
        if (!IsPlayerLoggedIn)
        {
            return Array.Empty<InventoryItemInfo>();
        }

        return GetItems(AllContainers)
            .Where(item => item.Spiritbond >= 10000 && item.CanExtractMateria);
    }

    public MateriaScanSnapshot GetMateriaScanSnapshot()
    {
        if (!IsPlayerLoggedIn)
        {
            return MateriaScanSnapshot.Empty;
        }

        var items = GetItems(AllContainers);
        var spiritbondReady = 0;
        var slotReady = 0;
        var eligibleItems = new List<InventoryItemInfo>();

        foreach (var item in items)
        {
            if (item.Spiritbond >= 10000)
            {
                spiritbondReady++;
            }

            if (item.CanExtractMateria)
            {
                slotReady++;
            }

            if (item.Spiritbond >= 10000 && item.CanExtractMateria)
            {
                eligibleItems.Add(item);
            }
        }

        return new MateriaScanSnapshot(
            true,
            items.Count,
            spiritbondReady,
            slotReady,
            eligibleItems.Count,
            eligibleItems);
    }

    public IEnumerable<InventoryItemInfo> GetDesynthableItems(int minLevel, int maxLevel)
    {
        if (!IsPlayerLoggedIn)
        {
            return Array.Empty<InventoryItemInfo>();
        }

        // 分解対象は所持品のみとする（アーマリーチェスト/装備中は除外）
        return GetItems(InventoryContainers)
            .Where(item => item.CanDesynth && item.ItemLevel >= minLevel && item.ItemLevel <= maxLevel);
    }

    public unsafe bool TryGetItem(InventoryType containerType, int slot, out InventoryItemInfo itemInfo)
    {
        itemInfo = null!;
        var item = GetLoadedSlot(containerType, slot);
        return TryCreateInventoryItemInfo(item, containerType, slot, out itemInfo);
    }

    public unsafe bool IsSlotEmpty(InventoryType containerType, int slot)
    {
        var item = GetLoadedSlot(containerType, slot);
        return item != null && item->ItemId == 0;
    }

    private unsafe InventoryItem* GetLoadedSlot(InventoryType containerType, int slot)
    {
        if (!IsPlayerLoggedIn)
        {
            return null;
        }

        var manager = InventoryManager.Instance();
        var container = manager == null ? null : manager->GetInventoryContainer(containerType);
        return container == null || !container->IsLoaded || slot < 0 || slot >= container->Size
            ? null
            : container->GetInventorySlot(slot);
    }

    public bool IsSameInventoryItemAvailable(InventoryItemInfo expected, out InventoryItemInfo current)
    {
        if (!TryGetItem(expected.Container, expected.Slot, out current))
        {
            return false;
        }

        return current.ItemId == expected.ItemId && current.Quantity > 0;
    }

    public int GetMaxItemLevel()
    {
        if (!IsPlayerLoggedIn)
        {
            return 0;
        }

        var maxLevel = 0;
        foreach (var item in GetItems(AllContainers))
        {
            if (item.ItemLevel > maxLevel)
            {
                maxLevel = item.ItemLevel;
            }
        }

        return maxLevel;
    }

    internal InventoryPreviewSnapshot ScanPreview(DesynthPreviewRequest request, bool materia, bool desynth)
    {
        if (!IsPlayerLoggedIn || (!materia && !desynth))
        {
            return InventoryPreviewSnapshot.Empty with { IsLoggedIn = IsPlayerLoggedIn, Request = request };
        }

        var extractable = new List<InventoryItemInfo>();
        var desynthable = new List<InventoryItemInfo>();
        var extractableQuantity = 0;
        var desynthableQuantity = 0;
        var maxItemLevel = 0;
        var validDesynthMode = Enum.IsDefined(request.TargetMode);
        ScanItems(AllContainers, item =>
        {
            if (materia && item.CanExtractMateria && item.Spiritbond >= 10_000)
            {
                extractable.Add(item);
                extractableQuantity += item.Quantity;
            }

            if (desynth)
            {
                maxItemLevel = Math.Max(maxItemLevel, item.ItemLevel);
                if (validDesynthMode && InventoryContainers.Contains(item.Container)
                    && item.CanDesynth && item.ItemLevel >= request.MinLevel && item.ItemLevel <= request.MaxLevel)
                {
                    desynthable.Add(item);
                    desynthableQuantity += item.Quantity;
                }
            }
        });

        var effectiveCount = request.TargetMode switch
        {
            DesynthTargetMode.Count => Math.Min(desynthableQuantity, request.NormalizedTargetCount),
            DesynthTargetMode.All => desynthableQuantity,
            _ => 0,
        };
        return new InventoryPreviewSnapshot(DateTime.UtcNow, true, extractable, extractable.Count,
            extractableQuantity, desynthable, desynthable.Count, desynthableQuantity, effectiveCount, maxItemLevel, request);
    }

    private List<InventoryItemInfo> GetItems(IEnumerable<InventoryType> containerTypes)
    {
        var results = new List<InventoryItemInfo>();
        ScanItems(containerTypes, results.Add);
        return results;
    }

    private unsafe void ScanItems(IEnumerable<InventoryType> containerTypes, Action<InventoryItemInfo> visit)
    {
        var manager = InventoryManager.Instance();
        if (manager == null)
        {
            _pluginLog.Error("InventoryManagerが取得できません。");
            return;
        }

        var itemSheet = _dataManager.GetExcelSheet<Item>();
        if (itemSheet == null)
        {
            _pluginLog.Error("Itemシートが取得できません。");
            return;
        }

        foreach (var containerType in containerTypes)
        {
            var container = manager->GetInventoryContainer(containerType);
            if (container == null || !container->IsLoaded)
            {
                continue;
            }

            for (var slot = 0; slot < container->Size; slot++)
            {
                var item = container->GetInventorySlot(slot);
                if (item == null || item->IsSymbolic || item->ItemId == 0)
                {
                    continue;
                }

                if (TryCreateInventoryItemInfo(item, containerType, slot, itemSheet, out var info))
                {
                    visit(info);
                }
            }
        }
    }

    private unsafe bool TryCreateInventoryItemInfo(
        InventoryItem* item,
        InventoryType containerType,
        int slot,
        out InventoryItemInfo itemInfo)
    {
        itemInfo = null!;
        if (item == null || item->IsSymbolic || item->ItemId == 0)
        {
            return false;
        }

        var itemSheet = _dataManager.GetExcelSheet<Item>();
        if (itemSheet == null)
        {
            _pluginLog.Error("Itemシートが取得できません。");
            return false;
        }

        return TryCreateInventoryItemInfo(item, containerType, slot, itemSheet, out itemInfo);
    }

    private static unsafe bool TryCreateInventoryItemInfo(
        InventoryItem* item,
        InventoryType containerType,
        int slot,
        Lumina.Excel.ExcelSheet<Item> itemSheet,
        out InventoryItemInfo itemInfo)
    {
        itemInfo = null!;
        if (item == null || item->IsSymbolic || item->ItemId == 0)
        {
            return false;
        }

        if (itemSheet.GetRowOrDefault(item->ItemId) is not { RowId: not 0 } row)
        {
            return false;
        }

        var canDesynth = row.Desynth > 0;
        var itemLevel = (int)(row.LevelItem.ValueNullable?.RowId ?? 0);
        var canExtractMateria = row.MateriaSlotCount > 0 && (item->Flags & InventoryItem.ItemFlags.Collectable) == 0;
        var name = row.Name.ToString();

        itemInfo = new InventoryItemInfo(
            item->ItemId,
            name,
            itemLevel,
            item->SpiritbondOrCollectability,
            item->Quantity,
            containerType,
            slot,
            canExtractMateria,
            canDesynth) { Flags = item->Flags, Identity = InventoryItemIdentity.Capture(item) };
        return true;
    }
}
