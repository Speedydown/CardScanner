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

    public async Task<List<CardCandidate>> MatchAsync(CardQuery query, IPokemonCardLookup lookup, CancellationToken ct = default)
    {
        var set = ResolveSet(query.SetCode, query.SetName);
        var name = CardText.PokemonBaseName(query.Name);
        var number = CardText.NormalizeNumber(query.CollectorNumber);

        // 1. Set + nummer via TCGdex → Cardmarket idProduct, gecontroleerd op de aanvallen in de Cardmarket-naam.
        if (set is not null && number.Length > 0)
        {
            var card = await lookup.GetCardAsync(set.Id, number, ct);
            if (card is not null && (name.Length == 0 || NamesMatch(name, card)))
            {
                var (product, confidence) = ResolveProduct(card, set, out var alternatives);
                var id = product?.IdProduct ?? card.IdProduct;
                if (id is not null)
                {
                    if (product is not null && confidence >= 1.0)
                    {
                        _expansionBySet[set.Id] = product.IdExpansion;
                        _setByExpansion[product.IdExpansion] = set;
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
                            Confidence = confidence,
                        },
                    ];
                    result.AddRange(alternatives.Select(p => ToCandidate(p, 0.5)));
                    return result;
                }
            }
        }

        if (name.Length == 0)
        {
            return [];
        }

        // 2. Kale naam in de productlijst, liefst binnen de bekende expansion van de set.
        var byName = FindByName(name);
        if (set is not null && _expansionBySet.TryGetValue(set.Id, out var expansion))
        {
            var inSet = byName.Where(p => p.IdExpansion == expansion).ToList();
            if (inSet.Count > 0)
            {
                var confidence = inSet.Count == 1 ? 0.8 : 0.6;
                return inSet.Take(MaxCandidates).Select(p => ToCandidate(p, confidence)).ToList();
            }
        }

        // 3. Alleen naam: alle printings als kandidaten.
        var nameOnly = byName.Count == 1 ? 0.5 : 0.3;
        return byName.Take(MaxCandidates).Select(p => ToCandidate(p, nameOnly)).ToList();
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

    /// <summary>
    /// Het Cardmarket-product bij een TCGdex-kaart. TCGdex' idProduct klopt niet altijd (bv. Neo Genesis Totodile 80 en 81
    /// wijzen allebei naar 274480), dus de aanvallen in de Cardmarket-naam ("Totodile [Leer | Fury Swipes]") beslissen.
    /// Staan er meerdere passende producten in dezelfde expansion (een later toegevoegde variant), dan wint het oudste
    /// (laagste idProduct) en komen de andere als <paramref name="alternatives"/> terug.
    /// </summary>
    private (CardmarketProduct? Product, double Confidence) ResolveProduct(PokemonCardInfo card, PokemonSet set, out List<CardmarketProduct> alternatives)
    {
        alternatives = [];
        var product = card.IdProduct is int id ? GetProduct(id) : null;
        var check = product is null ? null : MovesMatch(product, card);
        if (check == true)
        {
            return (product, 1.0);
        }

        // Zoek een product met dezelfde naam en passende aanvallen, liefst in dezelfde expansion.
        int? expansion = product?.IdExpansion ?? (_expansionBySet.TryGetValue(set.Id, out var e) ? e : null);
        var matching = FindByName(card.Name).Where(p => MovesMatch(p, card) == true).OrderBy(p => p.IdProduct).ToList();
        var inExpansion = expansion is null ? [] : matching.Where(p => p.IdExpansion == expansion).ToList();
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
