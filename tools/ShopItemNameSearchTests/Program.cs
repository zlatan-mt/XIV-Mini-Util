using XivMiniUtil.Services.Shop;

var names = new Dictionary<uint, string>
{
    [90] = "",
    [71] = "水の水の水",
    [12] = "水の水の水",
    [40] = "カラ",
    [42] = "ラント",
    [83] = "カラ\0ラント",
    [17] = "水Potion",
    [21] = "水POTION",
    [65] = "Ｐｏｔｉｏｎ",
    [28] = "エーテル・ハイポーション",
    [31] = "ÜΣ𐐀",
    [3] = "氷水",
    [160] = "絵画:景色【絶】 2",
    [170] = "水 ２：雪",
    [180] = "A:水A"
};
var search = new ShopItemNameSearch(names);
string?[] queries =
[
    null, "", "　\t ", "　水\t", "の", "水の水", "水水", "氷水", "カララント", "カラ\0ラント", "\0",
    "potion", "水pOtIoN", "ｐＯＴＩＯＮ", "üσ𐐨", "\ud801", "\udc00", "エーテル", "・", "なし", "a:水a", "景色【絶】 2水"
];
var comparisons = 0;
foreach (var query in queries.Concat(names.Values.SelectMany(Substrings)).Distinct())
{
    foreach (var limit in new[] { int.MinValue, -1, 0, 1, 2, 3, 50, int.MaxValue })
    {
        var expected = names
            .Where(pair => !string.IsNullOrWhiteSpace(query)
                && pair.Value.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
            .Take(limit)
            .Select(pair => (pair.Key, pair.Value));
        if (!search.Search(query, limit, default).SequenceEqual(expected))
            throw new Exception($"Mismatch for query '{query}' and limit {limit}.");
        comparisons++;
    }
}

foreach (var query in new[] { "水", "potion" })
{
    using var source = new CancellationTokenSource();
    var token = source.Token;
    using var active = search.Search(query, 50, token).GetEnumerator();
    using var limited = search.Search(query, 1, token).GetEnumerator();
    if (!active.MoveNext() || !limited.MoveNext())
        throw new Exception("Expected a first match.");
    source.Cancel();
    ExpectCancellation(active.MoveNext, token);
    ExpectCancellation(() => search.Search(query, 50, token).Any(), token);
    if (limited.MoveNext() || search.Search(query, 0, token).Any() || search.Search(" ", 50, token).Any()
        || new ShopItemNameSearch([]).Search(query, 50, token).Any())
        throw new Exception("Completed or empty searches must stop without further work.");
}

Console.WriteLine($"{comparisons} ordered comparisons and cancellation checks passed.");

static IEnumerable<string> Substrings(string name)
{
    for (var start = 0; start < name.Length; start++)
        for (var end = start + 1; end <= name.Length; end++)
            yield return name[start..end];
}

static void ExpectCancellation(Func<bool> moveNext, CancellationToken token)
{
    try
    {
        moveNext();
        throw new Exception("Expected cancellation.");
    }
    catch (OperationCanceledException ex) when (ex.CancellationToken == token) { }
}
