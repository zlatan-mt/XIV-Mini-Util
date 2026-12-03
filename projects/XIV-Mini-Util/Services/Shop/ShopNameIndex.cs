// Path: projects/XIV-Mini-Util/Services/ShopNameIndex.cs
// Description: アイテム名・染色名の索引生成と名前正規化を担当する
// Reason: ShopDataCacheの索引構築責務を分離して保守性を高めるため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/ShopDataCache.cs
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace XivMiniUtil.Services.Shop;

internal sealed class ShopNameIndex
{
    private readonly Dictionary<string, uint> _itemNameToId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, uint> _normalizedNameToId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, string> _itemNames = new();
    private readonly Dictionary<uint, uint[]> _stainItems = new();
    private readonly HashSet<uint> _stainItemIds = new();
    private readonly HashSet<uint> _colorants = new();

    public ShopNameIndex(ExcelSheet<Item> items, ExcelSheet<Stain> stains, CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = item.Name.ToString();
            if (item.RowId == 0 || string.IsNullOrWhiteSpace(name))
                continue;

            _itemNames.Add(item.RowId, name);
            _itemNameToId.TryAdd(name, item.RowId);
            var normalized = NormalizeName(name);
            if (normalized.Length > 0)
                _normalizedNameToId.TryAdd(normalized, item.RowId);
            if (IsLikelyDyeItemName(name))
                _colorants.Add(item.RowId);
        }

        foreach (var stain in stains)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidates = ShopDataExtractors.GetStainItemIds(stain);
            if (stain.RowId != 0 && candidates.Length > 0)
            {
                _stainItems.Add(stain.RowId, candidates);
                _stainItemIds.UnionWith(candidates);
            }
        }
    }

    public string GetItemName(uint itemId) => _itemNames.GetValueOrDefault(itemId) ?? string.Empty;

    public bool IsStainItem(uint itemId) => _stainItemIds.Contains(itemId);

    public bool IsColorant(uint itemId) => IsStainItem(itemId) || _colorants.Contains(itemId);

    public IReadOnlyList<uint> GetStainItemCandidates(uint stainId) =>
        _stainItems.GetValueOrDefault(stainId) ?? Array.Empty<uint>();

    public uint GetItemIdFromName(string name) =>
        _itemNameToId.TryGetValue(name, out var id) ? id : _normalizedNameToId.GetValueOrDefault(NormalizeName(name));

    public static bool IsLikelyDyeItemName(string name) =>
        name.Contains("染料", StringComparison.Ordinal)
        || name.Contains("カララント", StringComparison.Ordinal)
        || name.Contains("Dye", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Colorant", StringComparison.OrdinalIgnoreCase)
        || ColorantItemResolver.IsDyeRemover(name);

    private static string NormalizeName(string name)
    {
        var buffer = new char[name.Length];
        var length = 0;
        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch))
                buffer[length++] = ch;
        }

        return new string(buffer, 0, length);
    }
}
