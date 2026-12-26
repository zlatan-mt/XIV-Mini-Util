namespace XivMiniUtil.Services.Shop;

internal sealed class ShopItemNameSearch
{
    private readonly Dictionary<uint, string> _names;
    private readonly string _joinedNames;
    private readonly int[] _starts;
    private readonly uint[] _ids;

    public ShopItemNameSearch(Dictionary<uint, string> names)
    {
        // The snapshot's dictionary is complete at this point and never changes afterwards.
        _names = names;
        _starts = new int[names.Count];
        _ids = new uint[names.Count];
        var offset = 0;
        var index = 0;
        foreach (var (id, name) in names)
        {
            _starts[index] = offset;
            _ids[index++] = id;
            offset += name.Length + 1;
        }

        // The exact length is known, so no temporary buffer is needed to join the names.
        _joinedNames = string.Create(offset, names.Values, static (text, values) =>
        {
            foreach (var name in values)
            {
                name.CopyTo(text);
                text[name.Length] = '\0';
                text = text[(name.Length + 1)..];
            }
        });
    }

    public IEnumerable<(uint Id, string Name)> Search(string? query, int limit, CancellationToken cancellationToken)
    {
        if (limit <= 0 || string.IsNullOrWhiteSpace(query))
            return [];

        var trimmedQuery = query.Trim();
        return CanUseOrdinal(trimmedQuery)
            ? SearchOrdinal(trimmedQuery, limit, cancellationToken)
            : SearchIgnoreCase(trimmedQuery, limit, cancellationToken);
    }

    private IEnumerable<(uint Id, string Name)> SearchIgnoreCase(string query, int limit, CancellationToken cancellationToken)
    {
        foreach (var (id, name) in _names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!name.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;

            yield return (id, name);
            if (--limit == 0)
                yield break;
        }
    }

    private IEnumerable<(uint Id, string Name)> SearchOrdinal(string query, int limit, CancellationToken cancellationToken)
    {
        for (var i = 0; i < _ids.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hit = query.Length == 1
                ? _joinedNames.IndexOf(query[0], _starts[i])
                : _joinedNames.IndexOf(query, _starts[i], StringComparison.Ordinal);
            cancellationToken.ThrowIfCancellationRequested();
            if (hit < 0)
                yield break;

            // Find the containing name, then resume at the next item even for repeated matches.
            if (i + 1 < _starts.Length && hit >= _starts[i + 1])
            {
                var position = Array.BinarySearch(_starts, i + 1, _starts.Length - i - 1, hit);
                i = position >= 0 ? position : ~position - 1;
            }
            var id = _ids[i];
            yield return (id, _names[id]);
            if (--limit == 0)
                yield break;
        }
    }

    private static bool CanUseOrdinal(string query)
    {
        // Accept only uncased characters. NUL must use the per-name path to avoid crossing item boundaries.
        foreach (var ch in query)
        {
            if (ch is not (>= '\u3041' and <= '\u30ff' or >= '\u3400' and <= '\u4dbf' or >= '\u4e00' and <= '\u9fff')
                && !char.IsPunctuation(ch) && !char.IsDigit(ch) && !char.IsWhiteSpace(ch))
                return false;
        }
        return true;
    }
}
