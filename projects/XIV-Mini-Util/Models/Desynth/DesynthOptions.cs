// Path: projects/XIV-Mini-Util/Models/Desynth/DesynthOptions.cs
// Description: 確認画面で確定した分解の実行順と数量
namespace XivMiniUtil;

public sealed record DesynthOptions(int PreviewVersion, IReadOnlyList<DesynthTarget> Targets);

public sealed record DesynthTarget(InventoryItemInfo Item, int Quantity);
