// Path: projects/XIV-Mini-Util/Models/Common/InventoryItemInfo.cs
// Description: インベントリアイテム情報
using FFXIVClientStructs.FFXIV.Client.Game;

namespace XivMiniUtil;

public sealed record InventoryItemInfo(
    uint ItemId,
    string Name,
    int ItemLevel,
    ushort Spiritbond,
    int Quantity,
    InventoryType Container,
    int Slot,
    bool CanExtractMateria,
    bool CanDesynth)
{
    public InventoryItem.ItemFlags Flags { get; init; }
    internal InventoryItemIdentity Identity { get; init; }

    internal bool HasSameInstance(InventoryItemInfo other) =>
        ItemId == other.ItemId && Flags == other.Flags && Identity == other.Identity;
}

internal readonly record struct InventoryItemIdentity(
    ushort SpiritbondOrCollectability,
    ushort Condition,
    ulong CrafterContentId,
    uint GlamourId,
    uint EventId,
    byte Stain1,
    byte Stain2,
    MateriaSlot Materia1,
    MateriaSlot Materia2,
    MateriaSlot Materia3,
    MateriaSlot Materia4,
    MateriaSlot Materia5)
{
    internal static unsafe InventoryItemIdentity Capture(InventoryItem* item) => new(
        item->SpiritbondOrCollectability, item->Condition, item->CrafterContentId,
        item->GlamourId, item->EventId.Id, item->Stains[0], item->Stains[1],
        ReadMateria(item, 0), ReadMateria(item, 1), ReadMateria(item, 2),
        ReadMateria(item, 3), ReadMateria(item, 4));

    private static unsafe MateriaSlot ReadMateria(InventoryItem* item, int index) =>
        new(item->Materia[index], item->MateriaGrades[index]);
}

internal readonly record struct MateriaSlot(ushort Id, byte Grade);
