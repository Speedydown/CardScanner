using System.Collections.Concurrent;
using CardScanner.Core;

namespace CardScanner.Server.Catalog;

/// <summary>Zoekt een Pokemon-kaart op set + nummer op (TCGdex), met het Cardmarket idProduct.</summary>
public interface IPokemonCardLookup
{
    Task<PokemonCardInfo?> GetCardAsync(string setId, string number, CancellationToken ct = default);
}

/// <summary>
/// Pokemon-matching. De Cardmarket-productlijst (game 6) heeft geen collector numbers en geen setnamen, en de namen
/// bevatten de aanvallen ("Onix [Screech | Rage]"). Daarom: set + nummer via TCGdex (geeft het Cardmarket idProduct),
/// en als dat niet lukt: kale naam in de Cardmarket-productlijst, eventueel gefilterd op de expansion.
/// </summary>
public sealed class PokemonIndex
{
    public const int MaxCandidates = 50;

    private readonly Dictionary<int, CardmarketProduct> _products = new();
    private readonly Dictionary<string, List<CardmarketProduct>> _byBaseName = new(StringComparer.Ordinal);
    private readonly List<(string Name, CardmarketProduct Product)> _searchList = [];
    private readonly Dictionary<string, PokemonSet> _setsByKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PokemonSet> _setsById = new(StringComparer.OrdinalIgnoreCase);

    // Geleerd uit TCGdex-treffers: welke Cardmarket idExpansion bij welke TCGdex-set hoort (en andersom).
    private readonly ConcurrentDictionary<string, int> _expansionBySet = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<int, PokemonSet> _setByExpansion = new();

    public PokemonIndex(IEnumerable<CardmarketProduct> products, IEnumerable<PokemonSet> sets, IReadOnlyDictionary<string, string>? aliases = null)
    {
        foreach (var p in products)
        {
            _products[p.IdProduct] = p;
            var baseName = CardText.PokemonBaseName(p.Name);
            if (!_byBaseName.TryGetValue(baseName, out var list))
            {
                _byBaseName[baseName] = list = [];
            }

            list.Add(p);
            _searchList.Add((CardText.NormalizeName(p.Name), p));
        }

        foreach (var set in sets)
        {
            _setsById[set.Id] = set;
            _setsByKey.TryAdd(CardText.NormalizeName(set.Id), set);
            _setsByKey.TryAdd(CardText.NormalizeName(set.Name), set);
        }

        foreach (var (alias, setId) in aliases ?? PokemonSetAliases.BuiltIn)
        {
            if (_setsById.TryGetValue(setId, out var set))
            {
                _setsByKey[CardText.NormalizeName(alias)] = set;
            }
        }
    }

    public int ProductCount => _products.Count;
    public int SetCount => _setsById.Count;

    public CardmarketProduct? GetProduct(int idProduct) => _products.GetValueOrDefault(idProduct);

    public PokemonSet? ResolveSet(string? setCode, string? setName)
    {
        foreach (var key in new[] { setCode, setName })
        {
            var k = CardText.NormalizeName(key);
            if (k.Length > 0 && _setsByKey.TryGetValue(k, out var set))
            {
                return set;
            }
        }

        return null;
    }

    /// <summary>Producten met precies deze kale naam ("onix" → alle Onix-printings).</summary>
    public IReadOnlyList<CardmarketProduct> FindByName(string? name) =>
        _byBaseName.GetValueOrDefault(CardText.PokemonBaseName(name)) ?? (IReadOnlyList<CardmarketProduct>)[];

    /// <summary>Zoveel set + nummer-combinaties worden hooguit bij TCGdex nagevraagd per herkenning.</summary>
    public const int MaxLookups = 8;

    public async Task<List<CardCandidate>> MatchAsync(CardQuery query, IPokemonCardLookup lookup, CancellationToken ct = default)
    {
        var name = CardText.PokemonBaseName(query.Name);
        var attempts = LookupAttempts(query);

        // 1. Set + nummer via TCGdex → Cardmarket idProduct, gecontroleerd op de naam en de aanvallen in de Cardmarket-naam.
        //    Eerst wat Claude zegt, dan zijn alternatieven, dan de sets met het juiste totaal ("37/64" → een set van 64).
        for (var i = 0; i < attempts.Count; i++)
        {
            var (set, number) = attempts[i];
            var card = await lookup.GetCardAsync(set.Id, number, ct);
            if (card is null || (name.Length > 0 && !NamesMatch(name, card)))
            {
                continue;
            }

            var (product, confidence) = ResolveProduct(card, set, query.HoloArtwork, out var alternatives);
            var id = product?.IdProduct ?? card.IdProduct;
            if (id is null)
            {
                continue;
            }

            if (product is not null && confidence >= 0.95)
            {
                Learn(set, product.IdExpansion);
            }

            // Japanse kaart: Cardmarket verkoopt die in een eigen (Japanse) expansion, niet onder het Engelse product.
            if (query.Language == Language.Japanese && product is not null && JapaneseCounterpart(product) is { } jp)
            {
                return
                [
                    new()
                    {
                        Game = Game.Pokemon,
                        IdProduct = jp.IdProduct,
                        Name = card.Name,
                        SetCode = set.Id,
                        SetName = $"{set.Name} (Japans)",
                        CollectorNumber = card.LocalId,
                        ImageUrl = card.ImageUrl,
                        Confidence = Math.Min(0.8, i == 0 ? confidence : Math.Round(confidence * 0.9, 2)),
                    },
                ];
            }

            List<CardCandidate> result =
            [
                new()
                {
                    Game = Game.Pokemon,
                    IdProduct = id,
                    Name = card.Name,
                    SetCode = set.Id,
                    SetName = set.Name,
                    CollectorNumber = card.LocalId,
                    ImageUrl = card.ImageUrl,
                    // Niet de set + nummer die Claude als eerste noemde: iets minder zeker.
                    Confidence = i == 0 ? confidence : Math.Round(confidence * 0.9, 2),
                },
            ];
            result.AddRange(alternatives.Select(p => ToCandidate(p, 0.5)));
            return result;
        }

        if (name.Length == 0)
        {
            return [];
        }

        // 2. Kale naam in de productlijst. Printings in een set die Claude noemde (of met het juiste totaal) eerst,
        //    voor zover bekend welke Cardmarket-expansion bij die set hoort.
        var byName = FindByName(name);
        var preferred = attempts
            .Select(a => _expansionBySet.TryGetValue(a.Set.Id, out var e) ? e : (int?)null)
            .OfType<int>()
            .ToHashSet();
        var primary = ResolveSet(query.SetCode, query.SetName);
        if (primary is not null && _expansionBySet.TryGetValue(primary.Id, out var expansion))
        {
            var inSet = byName.Where(p => p.IdExpansion == expansion).ToList();
            if (inSet.Count > 0)
            {
                var confidence = inSet.Count == 1 ? 0.8 : 0.6;
                return inSet.Take(MaxCandidates).Select(p => ToCandidate(p, confidence)).ToList();
            }
        }

        // 3. Alleen naam: alle printings als kandidaten, die in een genoemde set eerst.
        var nameOnly = byName.Count == 1 ? 0.5 : 0.3;
        return byName
            .OrderBy(p => preferred.Contains(p.IdExpansion) ? 0 : 1)
            .Take(MaxCandidates)
            .Select(p => ToCandidate(p, preferred.Contains(p.IdExpansion) ? Math.Max(nameOnly, 0.4) : nameOnly))
            .ToList();
    }

    /// <summary>
    /// De set + nummer-combinaties om bij TCGdex na te vragen, beste eerst: wat Claude zegt, zijn alternatieven (op
    /// zekerheid) en dan elke set waarvan het officiële aantal kaarten gelijk is aan het totaal achter de schuine streep.
    /// </summary>
    internal List<(PokemonSet Set, string Number)> LookupAttempts(CardQuery query)
    {
        var attempts = new List<(PokemonSet Set, string Number)>();
        void Add(PokemonSet? set, string? rawNumber)
        {
            var number = CardText.NormalizeNumber(rawNumber);
            if (set is not null && number.Length > 0
                && !attempts.Any(a => a.Set.Id.Equals(set.Id, StringComparison.OrdinalIgnoreCase) && a.Number == number))
            {
                attempts.Add((set, number));
            }
        }

        var alternatives = (query.Alternatives ?? []).OrderByDescending(a => a.Confidence).ToList();
        Add(ResolveSet(query.SetCode, query.SetName), query.CollectorNumber);
        foreach (var alt in alternatives)
        {
            Add(ResolveSetLoose(alt.SetCode, alt.SetName), alt.CollectorNumber ?? query.CollectorNumber);
        }

        foreach (var rawNumber in alternatives.Select(a => a.CollectorNumber).Prepend(query.CollectorNumber))
        {
            if (CardText.NumberTotal(rawNumber) is int total)
            {
                foreach (var set in _setsById.Values.Where(s => s.OfficialCount == total).OrderBy(s => s.Id, StringComparer.Ordinal))
                {
                    Add(set, rawNumber);
                }
            }
        }

        return attempts.Take(MaxLookups).ToList();
    }

    /// <summary>
    /// Als <see cref="ResolveSet"/>, maar ook voor wat Claude bij een alternatief schrijft: "Neo Genesis (Unlimited)",
    /// "base6 (Legendary Collection, reverse holo)".
    /// </summary>
    public PokemonSet? ResolveSetLoose(string? setCode, string? setName)
    {
        if (ResolveSet(setCode, setName) is { } exact)
        {
            return exact;
        }

        foreach (var text in new[] { setCode, setName })
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            var open = text.IndexOf('(');
            var parts = new List<string> { open > 0 ? text[..open] : text };
            if (open >= 0)
            {
                parts.AddRange(text[(open + 1)..].TrimEnd(')').Split(','));
            }

            foreach (var part in parts)
            {
                if (ResolveSet(part.Trim(), null) is { } set)
                {
                    return set;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Leert van een TCGdex-kaart welke Cardmarket-expansion bij de set hoort, maar alleen als het idProduct bestaat en de
    /// aanvallen in de Cardmarket-naam kloppen. Geeft true als dat lukte.
    /// </summary>
    public bool TryLearn(PokemonCardInfo card)
    {
        if (!_setsById.TryGetValue(card.SetId, out var set)
            || card.IdProduct is not int id
            || GetProduct(id) is not { } product
            || MovesMatch(product, card) != true)
        {
            return false;
        }

        Learn(set, product.IdExpansion);
        return true;
    }

    /// <summary>
    /// Het Japanse tegenstuk van een (Engels) product: dezelfde Cardmarket-naam, inclusief aanvallen, in precies één andere
    /// expansion die niet als Engelse TCGdex-set bekend is. Bij meerdere kandidaat-expansions is het niet zeker: null.
    /// </summary>
    internal CardmarketProduct? JapaneseCounterpart(CardmarketProduct english)
    {
        var others = FindByName(english.Name)
            .Where(p => p.IdExpansion != english.IdExpansion
                        && string.Equals(p.Name, english.Name, StringComparison.OrdinalIgnoreCase)
                        && !_setByExpansion.ContainsKey(p.IdExpansion))
            .ToList();
        return others.Select(p => p.IdExpansion).Distinct().Count() == 1 ? others.MinBy(p => p.IdProduct) : null;
    }

    /// <summary>Weet de index al welke Cardmarket-expansion bij deze set hoort?</summary>
    public bool KnowsExpansion(string setId) => _expansionBySet.ContainsKey(setId);

    /// <summary>Alle TCGdex-sets.</summary>
    public IReadOnlyCollection<PokemonSet> Sets => _setsById.Values;

    private void Learn(PokemonSet set, int idExpansion)
    {
        _expansionBySet[set.Id] = idExpansion;
        _setByExpansion[idExpansion] = set;
    }

    /// <summary>Zoeken op (een deel van) de naam, voor handmatig corrigeren. Exacte kale naam eerst.</summary>
    public List<CardmarketProduct> Search(string query, int limit = MaxCandidates)
    {
        var q = CardText.NormalizeName(query);
        if (q.Length == 0)
        {
            return [];
        }

        var exact = FindByName(q);
        var seen = new HashSet<int>(exact.Select(p => p.IdProduct));
        var rest = _searchList
            .Where(x => x.Name.Contains(q, StringComparison.Ordinal) && !seen.Contains(x.Product.IdProduct))
            .OrderBy(x => x.Name.StartsWith(q, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(x => x.Name, StringComparer.Ordinal)
            .Select(x => x.Product);
        return exact.Concat(rest).Take(limit).ToList();
    }

    public CardCandidate ToCandidate(CardmarketProduct product, double confidence)
    {
        var set = _setByExpansion.GetValueOrDefault(product.IdExpansion);
        return new CardCandidate
        {
            Game = Game.Pokemon,
            IdProduct = product.IdProduct,
            Name = product.Name,
            SetCode = set?.Id,
            SetName = set?.Name,
            Confidence = confidence,
        };
    }

    /// <summary>Productnummers van een holo/niet-holo-paar liggen dicht bij elkaar; een veel later product is een losse variant.</summary>
    public const int HoloPairMaxDistance = 1000;

    /// <summary>
    /// Het Cardmarket-product bij een TCGdex-kaart. TCGdex' idProduct klopt niet altijd (bv. Neo Genesis Totodile 80 en 81
    /// wijzen allebei naar 274480), dus de aanvallen in de Cardmarket-naam ("Totodile [Leer | Fury Swipes]") beslissen.
    /// <para>
    /// Heeft de set twee producten met dezelfde naam en aanvallen (de holo en de gewone versie van een rare, zoals Neo
    /// Discovery Yanma 17 en 36 of Expedition Mew holo/niet-holo), dan beslist of de kaart holo is: volgens TCGdex' varianten,
    /// anders volgens wat Claude zag (<paramref name="holoArtwork"/>). De holo is het laagste productnummer van het paar.
    /// </para>
    /// Staan er verder meerdere passende producten in dezelfde expansion (een later toegevoegde variant), dan wint het oudste
    /// (laagste idProduct) en komen de andere als <paramref name="alternatives"/> terug.
    /// </summary>
    private (CardmarketProduct? Product, double Confidence) ResolveProduct(
        PokemonCardInfo card, PokemonSet set, bool? holoArtwork, out List<CardmarketProduct> alternatives)
    {
        alternatives = [];
        var product = card.IdProduct is int id ? GetProduct(id) : null;
        var check = product is null ? null : MovesMatch(product, card);
        int? expansion = product?.IdExpansion ?? (_expansionBySet.TryGetValue(set.Id, out var e) ? e : null);
        var matching = FindByName(card.Name).Where(p => MovesMatch(p, card) == true).OrderBy(p => p.IdProduct).ToList();
        var inExpansion = expansion is null ? [] : matching.Where(p => p.IdExpansion == expansion).ToList();

        // Holo/niet-holo-paar: TCGdex wijst vaak beide kaarten naar hetzelfde product.
        var pair = inExpansion.Where(p => p.IdProduct - (inExpansion.FirstOrDefault()?.IdProduct ?? 0) < HoloPairMaxDistance).ToList();
        if (pair.Count == 2 && IsHolo(card, holoArtwork) is bool holo)
        {
            alternatives = [holo ? pair[1] : pair[0]];
            return (holo ? pair[0] : pair[1], 0.95);
        }

        if (check == true)
        {
            return (product, 1.0);
        }

        // Zoek een product met dezelfde naam en passende aanvallen, liefst in dezelfde expansion.
        if (inExpansion.Count > 0)
        {
            alternatives = inExpansion.Skip(1).ToList();
            return (inExpansion[0], inExpansion.Count == 1 ? 1.0 : 0.9);
        }

        if (product is null && card.IdProduct is null && matching.Count == 1)
        {
            return (matching[0], 0.8);
        }

        // Geen controle mogelijk (geen aanvallen bekend) → TCGdex vertrouwen; tegenstrijdig → lagere zekerheid.
        return (product, check is null ? 0.9 : 0.6);
    }

    /// <summary>
    /// Is deze printing de holo? Volgens TCGdex: alleen een holo-variant (geen gewone of reverse) = holo, een gewone variant zonder holo = niet-holo.
    /// Twijfel (beide, of onbekend) → wat Claude zag; null als ook dat onbekend is.
    /// </summary>
    internal static bool? IsHolo(PokemonCardInfo card, bool? holoArtwork)
    {
        var variants = card.Variants ?? [];
        var hasHolo = variants.Contains("holo");
        var hasNormal = variants.Contains("normal");
        var hasReverse = variants.Contains("reverse");
        if (hasHolo && !hasNormal && !hasReverse)
        {
            return true;
        }

        if (hasNormal && !hasHolo)
        {
            return false;
        }

        return holoArtwork;
    }


    /// <summary>De aanvallen/abilities tussen haken in een Cardmarket-naam: "Onix [Screech | Rage]" → screech, rage.</summary>
    public static IReadOnlyList<string> BracketMoves(string cardmarketName)
    {
        var open = cardmarketName.IndexOf('[');
        var close = cardmarketName.LastIndexOf(']');
        if (open < 0 || close <= open)
        {
            return [];
        }

        return cardmarketName[(open + 1)..close]
            .Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(CardText.NormalizeName)
            .ToList();
    }

    /// <summary>true/false als de aanvallen vergeleken kunnen worden; null als een van beide ze niet heeft.</summary>
    public static bool? MovesMatch(CardmarketProduct product, PokemonCardInfo card)
    {
        var bracket = BracketMoves(product.Name);
        if (bracket.Count == 0 || card.Moves is not { Count: > 0 })
        {
            return null;
        }

        var known = card.Moves.Select(CardText.NormalizeName).ToHashSet(StringComparer.Ordinal);
        return bracket.All(known.Contains);
    }

    /// <summary>Naam van Claude tegen de TCGdex-naam; een extra woord ("Onix" vs "Onix δ") mag.</summary>
    private static bool NamesMatch(string name, PokemonCardInfo card)
    {
        var tcgdex = CardText.PokemonBaseName(card.Name);
        return tcgdex == name
            || tcgdex.StartsWith(name + " ", StringComparison.Ordinal)
            || name.StartsWith(tcgdex + " ", StringComparison.Ordinal);
    }
}
