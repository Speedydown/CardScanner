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
    private readonly Dictionary<int, MagicCard> _byCardmarketId = new();
    private readonly List<(string Name, MagicCard Card)> _searchList = [];
    private readonly Dictionary<string, int> _printedTotal = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateOnly> _setReleased = new(StringComparer.Ordinal);

    public MagicIndex(IEnumerable<MagicCard> cards)
    {
        foreach (var card in cards)
        {
            Count++;
            _setCodes.Add(card.SetCode);
            if (card.CardmarketId is { } cardmarketId)
            {
                _byCardmarketId.TryAdd(cardmarketId, card);
            }

            _bySetNumber.TryAdd((card.SetCode, CardText.NormalizeNumber(card.CollectorNumber)), card);
            if (int.TryParse(card.CollectorNumber, out var numeric) && numeric > (_printedTotal.GetValueOrDefault(card.SetCode)))
            {
                _printedTotal[card.SetCode] = numeric;
            }

            if (card.ReleasedAt is { } released && (!_setReleased.TryGetValue(card.SetCode, out var known) || released < known))
            {
                _setReleased[card.SetCode] = released;
            }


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

    /// <summary>De Scryfall-kaart bij een Cardmarket-idProduct.</summary>
    public MagicCard? FindByCardmarketId(int idProduct) => _byCardmarketId.GetValueOrDefault(idProduct);

    public MagicCard? FindBySetAndNumber(string setCode, string collectorNumber) =>
        _bySetNumber.GetValueOrDefault((setCode.ToLowerInvariant(), CardText.NormalizeNumber(collectorNumber)));

    public IReadOnlyList<MagicCard> FindByName(string? name) =>
        _byName.GetValueOrDefault(CardText.NormalizeName(name)) ?? (IReadOnlyList<MagicCard>)[];

    /// <summary>Kandidaten voor een herkende kaart, beste eerst.</summary>
    /// <remarks>
    /// Claude leest het nummer meestal goed maar noemt soms de buurset (Legions i.p.v. Scourge, Darksteel i.p.v. Fifth
    /// Dawn). Daarom: set + nummer van Claude en zijn alternatieven, dan naam + nummer over alle printings (met het juiste
    /// totaal achter de schuine streep eerst), dan naam + genoemde set, en als laatste alle printings op naam, de printing
    /// die qua uitgiftedatum het dichtst bij de genoemde set ligt eerst en herdrukken/promo's achteraan.
    /// </remarks>
    public List<CardCandidate> Match(CardQuery query)
    {
        var name = CardText.NormalizeName(query.Name);
        var alternatives = (query.Alternatives ?? []).OrderByDescending(a => a.Confidence).ToList();
        var primarySets = ResolveSetCodes(query.SetCode, query.SetName);
        var altSets = alternatives
            .Select(a => (Sets: ResolveSetCodesLoose(a.SetCode, a.SetName), Number: a.CollectorNumber ?? query.CollectorNumber))
            .ToList();

        // 1. Setcode + collector number: één exacte printing (Claude, dan zijn alternatieven).
        var tries = new List<(IReadOnlySet<string> Sets, string? Number, double Confidence)> { (primarySets, query.CollectorNumber, 1.0) };
        tries.AddRange(altSets.Select(a => (a.Sets, a.Number, 0.9)));
        foreach (var (sets, number, confidence) in tries)
        {
            if (string.IsNullOrWhiteSpace(number))
            {
                continue;
            }

            foreach (var set in sets)
            {
                // Klopt de tekenaar of het copyrightjaar niet, dan las Claude set of nummer verkeerd (vooral bij basic
                // lands: een Mirrodin-Swamp met © 2003 is geen Innistrad 257). Dan verder zoeken op naam, tekenaar en jaar.
                if (FindBySetAndNumber(set, number) is { } card && (name.Length == 0 || NameMatches(card, name))
                    && !ContradictsPhoto(card, query))
                {
                    return [ToCandidate(card, confidence)];
                }
            }
        }

        if (name.Length == 0)
        {
            return [];
        }

        // Oude kaarten (basic lands) hebben vaak geen nummer: de tekenaar die Claude las, scheidt dan de printings.
        var printings = ByYear(ByBorder(ByArtist(FindByName(name), query.Artist), query.BorderColor), query.CopyrightYear);

        // 2. Naam + collector number over alle printings: de set klopte niet, het nummer wel.
        var numbers = alternatives.Select(a => a.CollectorNumber).Prepend(query.CollectorNumber)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();
        foreach (var raw in numbers)
        {
            var number = CardText.NormalizeNumber(raw);
            var total = CardText.NumberTotal(raw);
            var sameNumber = printings
                .Where(c => CardText.NormalizeNumber(c.CollectorNumber) == number)
                .OrderBy(c => IsReprintSet(c.SetCode) ? 1 : 0)
                .ThenBy(c => total is int t && PrintedTotal(c.SetCode) == t ? 0 : 1)
                .ThenBy(c => DistanceInDays(c, primarySets))
                .ToList();
            if (sameNumber.Count > 0)
            {
                var confidence = sameNumber.Count == 1 ? 0.9 : 0.8;
                return sameNumber.Take(MaxCandidates).Select((c, i) => ToCandidate(c, i == 0 ? confidence : 0.5)).ToList();
            }
        }

        // 3. Naam + set (eerst die van Claude, dan de sets van zijn alternatieven).
        foreach (var sets in altSets.Select(a => a.Sets).Prepend(primarySets))
        {
            if (sets.Count == 0)
            {
                continue;
            }

            var inSet = printings.Where(c => sets.Contains(c.SetCode)).ToList();
            if (inSet.Count > 0 && numbers.Count > 0)
            {
                var confidence = inSet.Count == 1 ? 0.9 : 0.7;
                return inSet.Take(MaxCandidates).Select(c => ToCandidate(c, confidence)).ToList();
            }

            if (inSet.Count > 0)
            {
                // Geen nummer gelezen: de set is een gok van Claude (oude basic lands). Die printings eerst, maar de rest
                // erachter, zodat de foto nog met hun afbeeldingen vergeleken kan worden (CandidatePicker).
                var rest = NameOnlyOrder(printings, primarySets, altSets).Where(c => !inSet.Contains(c));
                return inSet.Select(c => ToCandidate(c, inSet.Count == 1 && printings.Count == 1 ? 0.9 : 0.6))
                    .Concat(rest.Select(c => ToCandidate(c, 0.3)))
                    .Take(MaxCandidates)
                    .ToList();
            }
        }

        // 4. Alleen naam: alle printings, die het dichtst bij de genoemde set(s) in tijd eerst, herdrukken achteraan.
        var nameOnly = printings.Count == 1 ? 0.6 : 0.3;
        return NameOnlyOrder(printings, primarySets, altSets).Take(MaxCandidates).Select(c => ToCandidate(c, nameOnly)).ToList();
    }

    private List<MagicCard> NameOnlyOrder(
        IReadOnlyList<MagicCard> printings,
        IReadOnlySet<string> primarySets,
        IEnumerable<(IReadOnlySet<string> Sets, string? Number)> altSets)
    {
        var named = primarySets.Concat(altSets.SelectMany(a => a.Sets)).ToHashSet(StringComparer.Ordinal);
        return named.Count == 0
            ? printings.OrderBy(c => IsReprintSet(c.SetCode) ? 1 : 0).ToList() // stabiel: verder de bestaande volgorde
            : printings.OrderBy(c => IsReprintSet(c.SetCode) ? 1 : 0).ThenBy(c => DistanceInDays(c, named)).ToList();
    }

    /// <summary>Als <see cref="ResolveSetCodes"/>, maar ook voor "Neo Genesis (Unlimited)"-achtige tekst van een alternatief.</summary>
    public IReadOnlySet<string> ResolveSetCodesLoose(string? setCode, string? setName)
    {
        var exact = ResolveSetCodes(setCode, setName);
        if (exact.Count > 0)
        {
            return exact;
        }

        // Een alternatief heeft vaak alleen "set": dat kan een code of een naam zijn.
        var asName = ResolveSetCodes(null, setCode);
        if (asName.Count > 0)
        {
            return asName;
        }

        var text = setCode ?? setName;
        var open = text?.IndexOf('(') ?? -1;
        return open > 0 ? ResolveSetCodes(text![..open].Trim(), text[..open].Trim()) : exact;
    }

    /// <summary>
    /// Herdruk-, lijst- en promosets die zelden de bedoelde printing zijn: The List, Secret Lair, Mystery Booster en de
    /// promosets (vier letters die met een p beginnen, zoals pmei).
    /// </summary>
    public static bool IsReprintSet(string setCode) =>
        setCode is "plst" or "sld" or "slc" or "mb1" or "mb2" or "fmb1" or "cmb1" or "cmb2" or "sunf"
        || (setCode.Length == 4 && setCode[0] == 'p');

    /// <summary>
    /// Alleen de printings van de tekenaar die Claude las; alle printings als die er niet bij zit (verkeerd gelezen) of
    /// als Claude geen tekenaar gaf.
    /// </summary>
    internal static IReadOnlyList<MagicCard> ByArtist(IReadOnlyList<MagicCard> printings, string? artist)
    {
        var wanted = NormalizeArtist(artist);
        if (wanted.Length < 3)
        {
            return printings;
        }

        var matching = printings.Where(c => ArtistMatches(c.Artist, wanted)).ToList();
        return matching.Count > 0 ? matching : printings;
    }

    /// <summary>
    /// Alleen de printings die bij het copyrightjaar passen: uitgebracht in dat jaar of het jaar erna (een set die in
    /// januari uitkomt draagt vaak het jaar ervoor). Alle printings als er geen past of het jaar onbekend is.
    /// </summary>
    internal IReadOnlyList<MagicCard> ByYear(IReadOnlyList<MagicCard> printings, int? copyrightYear)
    {
        if (copyrightYear is not int year)
        {
            return printings;
        }

        var matching = printings.Where(c => FitsYear(c, year) != false).ToList();
        return matching.Count > 0 ? matching : printings;
    }

    /// <summary>Past de printing bij het copyrightjaar? Null als de uitgiftedatum onbekend is.</summary>
    private bool? FitsYear(MagicCard card, int copyrightYear)
    {
        var released = _setReleased.TryGetValue(card.SetCode, out var setDate) ? setDate : card.ReleasedAt;
        return released is { } date ? date.Year >= copyrightYear && date.Year <= copyrightYear + 1 : null;
    }

    /// <summary>Spreekt de foto (tekenaar of copyrightjaar) deze printing tegen?</summary>
    private bool ContradictsPhoto(MagicCard card, CardQuery query)
    {
        if (query.CopyrightYear is int year && FitsYear(card, year) == false)
        {
            return true;
        }

        var wanted = NormalizeArtist(query.Artist);
        return wanted.Length >= 3 && !string.IsNullOrEmpty(card.Artist) && !ArtistMatches(card.Artist, wanted);
    }

    /// <summary>Alleen de printings met de randkleur die Claude zag; alle printings als die er niet bij zit of onbekend is.</summary>
    internal static IReadOnlyList<MagicCard> ByBorder(IReadOnlyList<MagicCard> printings, string? borderColor)
    {
        var wanted = borderColor?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(wanted))
        {
            return printings;
        }

        var matching = printings.Where(c => string.Equals(c.BorderColor, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        return matching.Count > 0 ? matching : printings;
    }

    private static bool ArtistMatches(string? cardArtist, string wanted)
    {
        var artist = NormalizeArtist(cardArtist);
        if (artist.Length == 0)
        {
            return false;
        }

        // "Rob Alexander" moet ook "Rob Alexander & Iain McCaig" vinden, en "R. Alexander" de achternaam.
        return artist == wanted
            || artist.Contains(wanted, StringComparison.Ordinal)
            || wanted.Contains(artist, StringComparison.Ordinal)
            || LastName(artist) == LastName(wanted);
    }

    private static string LastName(string normalized) => normalized.Split(' ').Last();

    private static string NormalizeArtist(string? artist)
    {
        if (string.IsNullOrWhiteSpace(artist))
        {
            return "";
        }

        var text = artist.Trim();
        if (text.StartsWith("illus", StringComparison.OrdinalIgnoreCase))
        {
            text = text[(text.IndexOfAny([' ', '.']) is var i and >= 0 ? i + 1 : text.Length)..];
        }

        var letters = new string(text.ToLowerInvariant().Select(ch => char.IsLetter(ch) ? ch : ' ').ToArray());
        return string.Join(' ', letters.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Het hoogste gewone (numerieke) collector number in een set, als benadering van het gedrukte totaal.</summary>
    public int? PrintedTotal(string setCode) => _printedTotal.TryGetValue(setCode, out var total) ? total : null;

    private double DistanceInDays(MagicCard card, IReadOnlySet<string> sets)
    {
        if (card.ReleasedAt is not { } released || sets.Count == 0)
        {
            return double.MaxValue;
        }

        var best = double.MaxValue;
        foreach (var set in sets)
        {
            if (_setReleased.TryGetValue(set, out var setDate))
            {
                best = Math.Min(best, Math.Abs(released.DayNumber - setDate.DayNumber));
            }
        }

        return best;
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
