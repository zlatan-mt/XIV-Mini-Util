// Path: projects/XIV-Mini-Util/Configuration.CharaSelect.cs
// Description: CharaSelect 関連の保存設定を保持する
// Reason: Configuration の巨大化を抑え、JSON プロパティ互換を維持したまま機能別に分割するため
namespace XivMiniUtil;

public sealed partial class Configuration
{
    // ログイン/キャラ選択画面設定
    public bool CharaSelectEmoteEnabled { get; set; } = false;
    public Dictionary<ulong, uint> CharaSelectSelectedEmotes { get; set; } = new();
    public Dictionary<ulong, List<uint>> CharaSelectEmotePresets { get; set; } = new();
    public Dictionary<ulong, int> CharaSelectActiveEmotePresetIndexes { get; set; } = new();
    public Dictionary<ulong, uint> CharaSelectLastRecordedEmotes { get; set; } = new();
    public Dictionary<ulong, ushort> CharaSelectVoiceIds { get; set; } = new();
    public bool CharaSelectShowLastDataCenterNameEnabled { get; set; } = false;
    public string CharaSelectLastDataCenterName { get; set; } = string.Empty;

    private void ApplyCharaSelectFrom(Configuration source)
    {
        CharaSelectEmoteEnabled = source.CharaSelectEmoteEnabled;
        CharaSelectSelectedEmotes = source.CharaSelectSelectedEmotes?
            .Where(pair => pair.Key != 0 && pair.Value != 0)
            .ToDictionary(pair => pair.Key, pair => pair.Value)
            ?? new Dictionary<ulong, uint>();
        CharaSelectEmotePresets = source.CharaSelectEmotePresets?
            .Where(pair => pair.Key != 0 && pair.Value != null)
            .ToDictionary(pair => pair.Key, pair => pair.Value.ToList())
            ?? new Dictionary<ulong, List<uint>>();
        CharaSelectActiveEmotePresetIndexes = source.CharaSelectActiveEmotePresetIndexes?
            .Where(pair => pair.Key != 0 && pair.Value >= 0)
            .ToDictionary(pair => pair.Key, pair => pair.Value)
            ?? new Dictionary<ulong, int>();
        CharaSelectLastRecordedEmotes = source.CharaSelectLastRecordedEmotes?
            .Where(pair => pair.Key != 0 && pair.Value != 0)
            .ToDictionary(pair => pair.Key, pair => pair.Value)
            ?? new Dictionary<ulong, uint>();
        CharaSelectVoiceIds = source.CharaSelectVoiceIds?
            .Where(pair => pair.Key != 0 && pair.Value != 0)
            .ToDictionary(pair => pair.Key, pair => pair.Value)
            ?? new Dictionary<ulong, ushort>();
        CharaSelectShowLastDataCenterNameEnabled = source.CharaSelectShowLastDataCenterNameEnabled;
        CharaSelectLastDataCenterName = source.CharaSelectLastDataCenterName ?? string.Empty;
    }

    private bool NormalizeCharaSelectSettings()
    {
        var changed = false;

        if (CharaSelectSelectedEmotes == null)
        {
            CharaSelectSelectedEmotes = new Dictionary<ulong, uint>();
            changed = true;
        }
        else
        {
            var normalizedEmotes = CharaSelectSelectedEmotes
                .Where(pair => pair.Key != 0 && pair.Value != 0)
                .ToDictionary(pair => pair.Key, pair => pair.Value);

            if (normalizedEmotes.Count != CharaSelectSelectedEmotes.Count)
            {
                CharaSelectSelectedEmotes = normalizedEmotes;
                changed = true;
            }
        }

        if (CharaSelectEmotePresets == null)
        {
            CharaSelectEmotePresets = new Dictionary<ulong, List<uint>>();
            changed = true;
        }

        if (CharaSelectActiveEmotePresetIndexes == null)
        {
            CharaSelectActiveEmotePresetIndexes = new Dictionary<ulong, int>();
            changed = true;
        }

        var normalizedPresets = CharaSelectEmotePresets
            .Where(pair => pair.Key != 0)
            .Select(pair =>
            {
                var emotes = (pair.Value ?? new List<uint>())
                    .Where(emoteId => emoteId != 0)
                    .Distinct()
                    .ToList();
                return new KeyValuePair<ulong, List<uint>>(pair.Key, emotes);
            })
            .Where(pair => pair.Value.Count > 0)
            .ToDictionary(pair => pair.Key, pair => pair.Value);

        foreach (var pair in CharaSelectSelectedEmotes)
        {
            if (!normalizedPresets.ContainsKey(pair.Key) && pair.Value != 0)
            {
                normalizedPresets[pair.Key] = new List<uint> { pair.Value };
            }
        }

        if (!DictionaryListEquals(CharaSelectEmotePresets, normalizedPresets))
        {
            CharaSelectEmotePresets = normalizedPresets;
            changed = true;
        }

        var normalizedActiveIndexes = CharaSelectActiveEmotePresetIndexes
            .Where(pair => pair.Key != 0 && CharaSelectEmotePresets.TryGetValue(pair.Key, out var emotes) && emotes.Count > 0)
            .ToDictionary(
                pair => pair.Key,
                pair =>
                {
                    var emotes = CharaSelectEmotePresets[pair.Key];
                    return Math.Clamp(pair.Value, 0, emotes.Count - 1);
                });

        foreach (var key in CharaSelectEmotePresets.Keys)
        {
            normalizedActiveIndexes.TryAdd(key, 0);
        }

        if (!CharaSelectActiveEmotePresetIndexes.OrderBy(pair => pair.Key).SequenceEqual(normalizedActiveIndexes.OrderBy(pair => pair.Key)))
        {
            CharaSelectActiveEmotePresetIndexes = normalizedActiveIndexes;
            changed = true;
        }

        if (CharaSelectLastRecordedEmotes == null)
        {
            CharaSelectLastRecordedEmotes = new Dictionary<ulong, uint>();
            changed = true;
        }
        else
        {
            var normalizedLastRecorded = CharaSelectLastRecordedEmotes
                .Where(pair => pair.Key != 0 && pair.Value != 0)
                .ToDictionary(pair => pair.Key, pair => pair.Value);

            if (!CharaSelectLastRecordedEmotes.OrderBy(pair => pair.Key).SequenceEqual(normalizedLastRecorded.OrderBy(pair => pair.Key)))
            {
                CharaSelectLastRecordedEmotes = normalizedLastRecorded;
                changed = true;
            }
        }

        if (CharaSelectVoiceIds == null)
        {
            CharaSelectVoiceIds = new Dictionary<ulong, ushort>();
            changed = true;
        }
        else
        {
            var normalizedVoiceIds = CharaSelectVoiceIds
                .Where(pair => pair.Key != 0 && pair.Value != 0)
                .ToDictionary(pair => pair.Key, pair => pair.Value);

            if (normalizedVoiceIds.Count != CharaSelectVoiceIds.Count)
            {
                CharaSelectVoiceIds = normalizedVoiceIds;
                changed = true;
            }
        }

        var normalizedLastDataCenterName = (CharaSelectLastDataCenterName ?? string.Empty).Trim();
        if (CharaSelectLastDataCenterName != normalizedLastDataCenterName)
        {
            CharaSelectLastDataCenterName = normalizedLastDataCenterName;
            changed = true;
        }

        return changed;
    }
}
