// Path: projects/XIV-Mini-Util/Services/ColorantItemResolver.cs
// Description: 染色画面からのアイテムID取得ロジックを担当する
// Reason: ContextMenuServiceから巨大な染色解析ロジックを分離し保守性を高めるため
// RELEVANT FILES: projects/XIV-Mini-Util/Services/ContextMenuService.cs, projects/XIV-Mini-Util/Services/ShopDataCache.cs
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Runtime.InteropServices;
using AtkValueType = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType;

namespace XivMiniUtil.Services.Shop;

public sealed class ColorantItemResolver(IGameGui gameGui, ShopDataCache shopDataCache)
{
    public unsafe uint TryGetItemIdFromAddon()
    {
        var addon = (AtkUnitBase*)(nint)gameGui.GetAddonByName("ColorantColoring", 1);
        if (addon == null || !addon->IsVisible || addon->AtkValues == null)
        {
            return 0;
        }

        // 実測で右クリック対象と連動した染色IDと一覧の選択位置を使う。
        const int stainValueIndex = 14;
        const int selectionValueIndex = 22;
        var count = addon->AtkValuesCount;
        var stain = count > stainValueIndex ? ReadIndex(addon->AtkValues[stainValueIndex]) : -1;
        var candidates = stain > 0 ? shopDataCache.GetStainItemCandidates((uint)stain) : Array.Empty<uint>();
        var selectedIndex = count > selectionValueIndex ? ReadIndex(addon->AtkValues[selectionValueIndex]) : -1;
        if (selectedIndex < 0)
        {
            return ResolveSelection(candidates, string.Empty, 0);
        }

        var listIndex = 0;
        for (var i = 0; i < count; i++)
        {
            var text = SanitizeAddonText(ExtractString(addon->AtkValues[i]));
            if (string.IsNullOrEmpty(text) || ColorantItemTextParser.IsIgnorableUiText(text))
            {
                continue;
            }

            var label = ColorantItemTextParser.TrimItemLabelSuffixes(ColorantItemTextParser.TrimNonLabelSuffix(text));
            var itemId = shopDataCache.GetItemIdFromName(label);
            if (!ShopNameIndex.IsLikelyDyeItemName(text) && !shopDataCache.IsLikelyColorantItemId(itemId))
                continue;

            if (listIndex++ != selectedIndex)
            {
                continue;
            }

            return ResolveSelection(candidates, label, shopDataCache.IsLikelyColorantItemId(itemId) ? itemId : 0);
        }

        return 0;
    }

    internal static bool IsDyeRemover(string label) =>
        label.Contains("テレビン油", StringComparison.Ordinal)
        || label.Contains("Terebinth", StringComparison.OrdinalIgnoreCase)
        || label.Contains("Turpentine", StringComparison.OrdinalIgnoreCase);

    internal static uint ResolveSelection(IReadOnlyList<uint> stainItems, string label, uint selectedItemId)
    {
        if (IsDyeRemover(label))
            return 5728;

        if (selectedItemId != 0)
            return stainItems.Count == 0 || stainItems.Contains(selectedItemId) ? selectedItemId : 0;

        return string.IsNullOrEmpty(label) && stainItems.Count == 1 ? stainItems[0] : 0;
    }

    private static int ReadIndex(AtkValue value) => value.Type switch
    {
        AtkValueType.Int => value.Int,
        AtkValueType.UInt when value.UInt <= int.MaxValue => (int)value.UInt,
        _ => -1,
    };

    private static unsafe string ExtractString(AtkValue value)
    {
        switch (value.Type)
        {
            case FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.String:
            case FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.ManagedString:
#pragma warning disable CS0618 // API 15 defines String8 and ConstString as the same value (10).
            case FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.String8:
#pragma warning restore CS0618
                return value.String.ToString();
            case FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType.WideString:
                return Marshal.PtrToStringUni((nint)value.WideString) ?? string.Empty;
            default:
                return string.Empty;
        }
    }

    private static string SanitizeAddonText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var buffer = new char[text.Length];
        var length = 0;
        foreach (var ch in text)
        {
            if (char.IsControl(ch))
            {
                continue;
            }

            buffer[length] = ch;
            length++;
        }

        return length == 0 ? string.Empty : new string(buffer, 0, length).Trim();
    }
}
