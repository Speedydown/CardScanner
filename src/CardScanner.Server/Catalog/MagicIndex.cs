using CardScanner.Core;

namespace CardScanner.Server.Catalog;

/// <summary>
/// In-memory index over de Scryfall-printings. Matching: (setcode + collector number), dan naam + set, dan alleen naam.
/// Puur en zonder IO, zodat hij met kleine fixtures te testen is.
/// </summary>
public sealed class MagicIndex
{
    public const int MaxCandidates = 50;

    private readonly Dictionary<(string Set, string Number), MagicCard> _bySetNumber = new();
    private readonly Dictionary<string, List<MagicCard>> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _setCodesByName = new(StringComparer.Ordinal);
    private readonly HashSet<string> _setCodes = new(StringComparer.Ordinal);
    private readonly List<(string Name, MagicCard Card)> _searchList = [];

    public MagicIndex(IEnumerable<MagicCard> cards)
    {
        foreach (var card in cards)
        {
            Count++;
            _setCodes.Add(card.SetCode);
            _bySetNumber.TryAdd((card.SetCode, CardText.NormalizeNumber(card.CollectorNumber)), card);

            var setName = CardText.NormalizeName(card.SetName);
            if (!_setCodesByName.TryGetValue(setName, out var codes))
            {
                _setCodesByName[setName] = codes = new HashSet<string>(StringComparer.Ordinal);
            }

            codes.Add(card.SetCode);

            var fullName = CardText.NormalizeName(card.Name);
            AddName(fullName, card);
            _searchList.Add((fullName, card));
            if (card.Name.Contains("//", StringComparison.Ordinal))
            {
                foreach (var face in card.Name.Split("//", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    AddName(CardText.NormalizeName(face), card);
                }
            }
        }

        foreach (var list in _byName.Values)
        {
            list.Sort(NewestFirst);
        }
    }

    public int Count { get; }

    private void AddName(string name, MagicCard card)
    {
        if (!_byName.TryGetValue(name, out var list))
        {
            _byName[name] = list = [];
        }

        list.Add(card);
    }

    private static int NewestFirst(MagicCard a, MagicCard b)
    {
        // Printings met een Cardmarket-koppeling eerst, daarna de nieuwste.
        var cm = (b.CardmarketId is not null).CompareTo(a.CardmarketId is not null);
        return cm != 0 ? cm : Nullable.Compare(b.ReleasedAt, a.ReleasedAt);
    }

    /// <summary>Setcodes die bij een opgegeven code en/of setnaam horen.</summary>
    public IReadOnlySet<string> ResolveSetCodes(string? setCode, string? setName)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var code = setCode?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(code) && _setCodes.Contains(code))
        {
            result.Add(code);
        }

        var name = CardText.NormalizeName(setName);
        if (name.Length > 0 && _setCodesByName.TryGetValue(name, out var codes))
        {
            result.UnionWith(codes);
        }

        return result;
    }

    public MagicCard? FindBySetAndNumber(string setCode, string collectorNumber) =>
        _bySetNumber.GetValueOrDefault((setCode.ToLowerInvariant(), CardText.NormalizeNumber(collectorNumber)));

    public IReadOnlyList<MagicCard> FindByName(string? name) =>
        _byName.GetValueOrDefault(CardText.NormalizeName(name)) ?? (IReadOnlyList<MagicCard>)[];

    /// <summary>Kandidaten voor een herkende kaart, beste eerst.</summary>
    public List<CardCandidate> Match(CardQuery query)
    {
        var sets = ResolveSetCodes(query.SetCode, query.SetName);
        var name = CardText.NormalizeName(query.Name);

        // 1. Setcode + collector number: één exacte printing.
        if (!string.IsNullOrWhiteSpace(query.CollectorNumber))
        {
            foreach (var set in sets)
            {
                if (FindBySetAndNumber(set, query.CollectorNumber) is { } card)
                {
                    var nameMatches = name.Length == 0 || NameMatches(card, name);
                    if (nameMatches)
                    {
                        return [ToCandidate(card, 1.0)];
                    }
                }
            }
        }

        if (name.Length == 0)
        {
            return [];
        }

        var printings = FindByName(name);

        // 2. Naam + set.
        if (sets.Count > 0)
        {
            var inSet = printings.Where(c => sets.Contains(c.SetCode)).ToList();
            if (inSet.Count > 0)
            {
                var confidence = inSet.Count == 1 ? 0.9 : 0.7;
                return inSet.Take(MaxCandidates).Select(c => ToCandidate(c, confidence)).ToList();
            }
        }

        // 3. Alleen naam: alle printings als kandidaten.
        var nameOnly = printings.Count == 1 ? 0.6 : 0.3;
        return printings.Take(MaxCandidates).Select(c => ToCandidate(c, nameOnly)).ToList();
    }

    /// <summary>Zoeken op (een deel van) de naam, voor handmatig corrigeren. Exacte naam eerst, dan begint-met, dan bevat.</summary>
    public List<MagicCard> Search(string query, int limit = MaxCandidates)
    {
        var q = CardText.NormalizeName(query);
        if (q.Length == 0)
        {
            return [];
        }

        var exact = FindByName(q);
        if (exact.Count >= limit)
        {
            return exact.Take(limit).ToList();
        }

        var seen = new HashSet<MagicCard>(exact, ReferenceEqualityComparer.Instance);
        var rest = _searchList
            .Where(x => x.Name.Contains(q, StringComparison.Ordinal) && !seen.Contains(x.Card))
            .OrderBy(x => x.Name.StartsWith(q, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(x => x.Name, StringComparer.Ordinal)
            .ThenByDescending(x => x.Card.CardmarketId is not null)
            .ThenByDescending(x => x.Card.ReleasedAt)
            .Select(x => x.Card);
        return exact.Concat(rest).Take(limit).ToList();
    }

    private static bool NameMatches(MagicCard card, string normalizedName)
    {
        var full = CardText.NormalizeName(card.Name);
        return full == normalizedName
            || card.Name.Split("//", StringSplitOptions.TrimEntries).Any(f => CardText.NormalizeName(f) == normalizedName);
    }

    public static CardCandidate ToCandidate(MagicCard card, double confidence) => new()
    {
        Game = Game.Magic,
        IdProduct = card.CardmarketId,
        Name = card.Name,
        SetCode = card.SetCode.ToUpperInvariant(),
        SetName = card.SetName,
        CollectorNumber = card.CollectorNumber,
        ImageUrl = card.ImageUrl,
        Confidence = confidence,
    };
}
