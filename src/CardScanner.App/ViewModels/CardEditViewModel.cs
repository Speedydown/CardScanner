using System.Collections.ObjectModel;
using CardScanner.App.Services;
using CardScanner.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Condition = CardScanner.Core.Condition;

namespace CardScanner.App.ViewModels;

/// <summary>
/// Tab Resultaat: de herkende kaart controleren en aanpassen, of een bestaand Queued-item bewerken.
/// Wijzig je conditie, taal of een vinkje, dan wordt de voorgestelde prijs opnieuw berekend; de prijs zelf wordt alleen
/// overschreven als je hem niet zelf hebt aangepast.
/// </summary>
public sealed partial class CardEditViewModel : ObservableObject
{
    public const string MoreLanguagesLabel = "Meer talen…";

    /// <summary>De talen die altijd in de picker staan (afspraak: NL en EN, de rest via 'meer').</summary>
    public static readonly Language[] DefaultLanguages = [Language.Dutch, Language.English];

    private readonly ICardScannerApi _api;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly IMessenger _messenger;

    private int? _queueItemId;
    private Guid? _scanId;
    private bool _loading;
    private int _priceVersion;
    private PriceInfo? _prices;
    private Option<Language?>? _previousLanguage;

    public CardEditViewModel(ICardScannerApi api, IDialogService dialogs, INavigationService navigation, IMessenger messenger)
    {
        _api = api;
        _dialogs = dialogs;
        _navigation = navigation;
        _messenger = messenger;
        ResetLanguageOptions(Language.English);
        SelectedSearchGame = SearchGameOptions[0];
    }

    public IReadOnlyList<Option<Condition>> ConditionOptions { get; } =
        Enum.GetValues<Condition>().Select(c => new Option<Condition>(c, Formatting.ConditionLabel(c))).ToList();

    /// <summary>Taalkeuzes; de optie met waarde null is "Meer talen…".</summary>
    public ObservableCollection<Option<Language?>> LanguageOptions { get; } = [];

    public ObservableCollection<CandidateItem> Candidates { get; } = [];

    /// <summary>De lopende prijsberekening of taalkeuze (voor tests en om op te wachten).</summary>
    public Task PendingWork { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(SaveButtonText), nameof(HasUnsavedScan))]
    public partial bool HasCard { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveButtonText), nameof(HasUnsavedScan), nameof(Title))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    public partial bool IsExistingItem { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameLabel), nameof(IsMagic), nameof(IsPokemon))]
    public partial Game Game { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(SetLine), nameof(CardImageUrl), nameof(HasProduct))]
    public partial CardCandidate? Card { get; private set; }

    [ObservableProperty]
    public partial string? OwnPhoto { get; private set; }

    [ObservableProperty]
    public partial string CandidatesTitle { get; private set; } = "Kandidaten";

    [ObservableProperty]
    public partial CandidateItem? SelectedCandidate { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand))]
    public partial string? SearchText { get; set; }

    /// <summary>In welk spel er gezocht wordt (standaard dat van de kaart; anders te kiezen als Claude zich vergiste).</summary>
    public IReadOnlyList<Option<Game>> SearchGameOptions { get; } = [new(Game.Magic, "Magic"), new(Game.Pokemon, "Pokémon")];

    [ObservableProperty]
    public partial Option<Game>? SelectedSearchGame { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand))]
    public partial bool IsSearching { get; private set; }

    [ObservableProperty]
    public partial Option<Condition>? SelectedCondition { get; set; }

    [ObservableProperty]
    public partial string? ConditionReasoning { get; private set; }

    [ObservableProperty]
    public partial Option<Language?>? SelectedLanguage { get; set; }

    [ObservableProperty]
    public partial bool IsFoil { get; set; }

    [ObservableProperty]
    public partial bool IsFirstEdition { get; set; }

    [ObservableProperty]
    public partial bool IsReverseHolo { get; set; }

    [ObservableProperty]
    public partial string TrendText { get; private set; } = "–";

    [ObservableProperty]
    public partial string LowText { get; private set; } = "–";

    [ObservableProperty]
    public partial string Avg30Text { get; private set; } = "–";

    [ObservableProperty]
    public partial string PriceVariantText { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SuggestedPriceText))]
    public partial decimal? SuggestedPrice { get; private set; }

    [ObservableProperty]
    public partial string? PriceMessage { get; private set; }

    [ObservableProperty]
    public partial bool IsPricing { get; private set; }

    [ObservableProperty]
    public partial string QuantityText { get; set; } = "1";

    [ObservableProperty]
    public partial string PriceText { get; set; } = "";

    [ObservableProperty]
    public partial string? Comment { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DeleteCommand))]
    public partial bool IsSaving { get; private set; }

    public bool IsEmpty => !HasCard;
    public string Title => IsExistingItem ? "Wachtrij-item bewerken" : "Herkende kaart";
    public string SaveButtonText => IsExistingItem ? "Opslaan" : "In wachtrij zetten";
    public string GameLabel => Game == Game.Pokemon ? "Pokémon" : "Magic";
    public bool IsMagic => Game == Game.Magic;
    public bool IsPokemon => Game == Game.Pokemon;
    public string Name => Card?.Name ?? "";
    public string SetLine => Card is null ? "" : Formatting.SetLine(Card.SetName, Card.SetCode, Card.CollectorNumber);
    public string? CardImageUrl => Card?.ImageUrl;
    public bool HasProduct => Card?.IdProduct is not null;
    public string SuggestedPriceText => Formatting.Money(SuggestedPrice);

    /// <summary>Er staat een herkende kaart klaar die nog niet in de wachtrij is gezet.</summary>
    public bool HasUnsavedScan => HasCard && !IsExistingItem;

    /// <summary>De scan die nu open staat (null als er niets of een wachtrij-item open staat).</summary>
    public Guid? CurrentScanId => HasCard && !IsExistingItem ? _scanId : null;

    /// <summary>Een nieuwe scan laden (vanaf het Scan-scherm).</summary>
    /// <param name="quantity">Het aantal dat al bij de foto is opgegeven (scanwachtrij of het Aantal-veld), anders 1.</param>
    public void LoadScan(ScanResult result, string? localPhotoPath, int quantity = 1)
    {
        var recognition = result.Recognition;
        var card = result.SelectedCandidate ?? result.Candidates.FirstOrDefault();
        if (card is null && recognition is not null)
        {
            // Geen Cardmarket-product gevonden: toon wat Claude zag, zodat de gebruiker kan zoeken.
            card = new CardCandidate
            {
                Game = recognition.Game,
                Name = recognition.Name,
                SetCode = recognition.SetCode,
                SetName = recognition.SetName,
                CollectorNumber = recognition.CollectorNumber,
            };
        }

        Load(() =>
        {
            _queueItemId = null;
            _scanId = result.ScanId;
            IsExistingItem = false;
            Game = card?.Game ?? recognition?.Game ?? Game.Magic;
            Card = card;
            OwnPhoto = localPhotoPath ?? (result.ScanId != Guid.Empty ? _api.PhotoUrl(result.ScanId) : null);
            SetCandidates("Kandidaten", result.Candidates.Select(c => new CandidateItem(c, new CandidateItem(c, null).IsSameAs(result.SelectedCandidate) ? result.Prices : null)));
            SelectedCondition = ConditionOption(recognition?.Condition ?? Condition.NM);
            ConditionReasoning = recognition?.ConditionReasoning;
            ResetLanguageOptions(recognition?.Language ?? Language.English);
            IsFoil = recognition?.IsFoil ?? false;
            IsFirstEdition = recognition?.IsFirstEdition ?? false;
            IsReverseHolo = recognition?.IsReverseHolo ?? false;
            QuantityText = Math.Clamp(quantity, 1, 999).ToString(Formatting.Dutch);
            Comment = null;
            SearchText = null;
            SetPrices(result.Prices);
            SuggestedPrice = result.SuggestedPrice;
            PriceText = result.SuggestedPrice is { } p ? Formatting.PriceInput(p) : "";
            PriceMessage = card?.IdProduct is null
                ? NoProductMessage
                : null;
        });
    }

    /// <summary>Een bestaand wachtrij-item laden om te bewerken (PUT).</summary>
    public void LoadQueueItem(QueueItemDto item)
    {
        Load(() =>
        {
            _queueItemId = item.Id;
            _scanId = item.ScanId;
            IsExistingItem = true;
            Game = item.Game;
            Card = new CardCandidate
            {
                Game = item.Game,
                IdProduct = item.IdProduct,
                Name = item.Name,
                SetCode = item.SetCode,
                SetName = item.SetName,
                CollectorNumber = item.CollectorNumber,
                ImageUrl = item.ImageUrl,
                Confidence = 1,
            };
            OwnPhoto = item.ScanId is { } scanId ? _api.PhotoUrl(scanId) : null;
            SetCandidates("Kandidaten", []);
            SelectedCondition = ConditionOption(item.Condition);
            ConditionReasoning = null;
            ResetLanguageOptions(item.Language);
            IsFoil = item.IsFoil;
            IsFirstEdition = item.IsFirstEdition;
            IsReverseHolo = item.IsReverseHolo;
            QuantityText = item.Quantity.ToString(Formatting.Dutch);
            Comment = item.Comment;
            SearchText = null;
            SetPrices(new PriceInfo { Trend = item.TrendSnapshot, Low = item.LowSnapshot, Avg30 = item.Avg30Snapshot });
            SuggestedPrice = null;
            PriceText = Formatting.PriceInput(item.Price);
            PriceMessage = null;
        });

        // Actuele prijzen en voorgestelde prijs ophalen; de opgeslagen prijs blijft staan.
        PendingWork = RecalculatePriceAsync();
    }

    /// <summary>Het scherm leegmaken.</summary>
    public void Clear()
    {
        Load(() =>
        {
            _queueItemId = null;
            _scanId = null;
            IsExistingItem = false;
            Card = null;
            OwnPhoto = null;
            SetCandidates("Kandidaten", []);
            ConditionReasoning = null;
            SetPrices(null);
            SuggestedPrice = null;
            PriceText = "";
            QuantityText = "1";
            Comment = null;
            PriceMessage = null;
            SearchText = null;
        });
        HasCard = false;
    }

    private void Load(Action apply)
    {
        _priceVersion++; // lopende prijsberekeningen zijn niet meer van toepassing
        IsPricing = false;
        _loading = true;
        try
        {
            apply();
            SelectedSearchGame = SearchGameOptions.First(o => o.Value == Game);
            HasCard = true;
        }
        finally
        {
            _loading = false;
        }
    }

    private Option<Condition> ConditionOption(Condition condition) => ConditionOptions.First(o => o.Value == condition);

    private void ResetLanguageOptions(Language selected)
    {
        LanguageOptions.Clear();
        foreach (var language in DefaultLanguages.Append(selected).Distinct())
        {
            LanguageOptions.Add(new(language, Formatting.LanguageLabel(language)));
        }

        LanguageOptions.Add(new(null, MoreLanguagesLabel));
        SelectedLanguage = LanguageOptions.First(o => o.Value == selected);
        _previousLanguage = SelectedLanguage;
    }

    private void SetCandidates(string title, IEnumerable<CandidateItem> items)
    {
        CandidatesTitle = title;
        Candidates.Clear();
        foreach (var item in items)
        {
            Candidates.Add(item);
        }

        SelectedCandidate = Candidates.FirstOrDefault(c => c.IsSameAs(Card));
    }

    // ---- Reageren op wijzigingen ----

    partial void OnGameChanged(Game value) => SelectedSearchGame = SearchGameOptions.First(o => o.Value == value);

    partial void OnSelectedConditionChanged(Option<Condition>? value) => OnPricingInputChanged();
    partial void OnIsFoilChanged(bool value) => OnPricingInputChanged();
    partial void OnIsFirstEditionChanged(bool value) => OnPricingInputChanged();
    partial void OnIsReverseHoloChanged(bool value) => OnPricingInputChanged();

    partial void OnSelectedLanguageChanged(Option<Language?>? oldValue, Option<Language?>? newValue)
    {
        if (_loading || newValue is null)
        {
            return;
        }

        if (newValue.Value is null)
        {
            PendingWork = ChooseMoreLanguageAsync(oldValue ?? _previousLanguage);
            return;
        }

        _previousLanguage = newValue;
        OnPricingInputChanged();
    }

    [RelayCommand]
    private void SelectCandidate(CandidateItem? item)
    {
        if (item is not null)
        {
            SelectedCandidate = item;
        }
    }

    partial void OnSelectedCandidateChanged(CandidateItem? value)
    {
        foreach (var candidate in Candidates)
        {
            candidate.IsSelected = ReferenceEquals(candidate, value);
        }

        if (_loading || value is null || value.IsSameAs(Card))
        {
            return;
        }

        // Was de prijs nog de voorgestelde, dan hoort hij bij de vorige kaart en mag hij weg of overschreven worden.
        var priceWasSuggested = !IsPriceEditedByUser(SuggestedPrice);
        Card = value.Card;
        Game = value.Card.Game;
        SetPrices(value.Prices); // geen prijzen bekend: niet die van de vorige kaart laten staan
        if (value.Card.IdProduct is null)
        {
            SuggestedPrice = null;
            if (priceWasSuggested)
            {
                PriceText = "";
            }
        }

        PriceMessage = null;
        OnPricingInputChanged();
    }

    private void OnPricingInputChanged()
    {
        if (_loading || !HasCard)
        {
            return;
        }

        UpdatePriceDisplay();
        PendingWork = RecalculatePriceAsync();
    }

    private async Task ChooseMoreLanguageAsync(Option<Language?>? previous)
    {
        var shown = LanguageOptions.Where(o => o.Value is not null).Select(o => o.Value!.Value).ToHashSet();
        var others = Enum.GetValues<Language>().Where(l => !shown.Contains(l)).ToList();
        var labels = others.Select(Formatting.LanguageLabel).ToList();
        var choice = await _dialogs.ChooseAsync("Taal van de kaart", labels);
        var index = choice is null ? -1 : labels.IndexOf(choice);
        if (index < 0)
        {
            // Geannuleerd: terug naar de vorige taal.
            _loading = true;
            SelectedLanguage = previous ?? LanguageOptions[0];
            _loading = false;
            return;
        }

        var option = new Option<Language?>(others[index], labels[index]);
        LanguageOptions.Insert(LanguageOptions.Count - 1, option);
        _previousLanguage = option;
        _loading = true;
        SelectedLanguage = option;
        _loading = false;
        UpdatePriceDisplay();
        await RecalculatePriceAsync();
    }

    // ---- Prijzen ----

    private const string NoProductMessage = "Geen Cardmarket-product gevonden. Kies een kandidaat of zoek de kaart op naam.";

    private bool UsesFoilPrices => Game == Game.Pokemon ? IsReverseHolo : IsFoil;

    /// <summary>Foil-/reverse-holoprijzen tonen en bewaren: het vinkje staat aan en er is minstens één foilprijs.</summary>
    private bool ShowsFoilVariant => UsesFoilPrices && (_prices?.TrendFoil ?? _prices?.LowFoil ?? _prices?.Avg30Foil) is not null;

    private void SetPrices(PriceInfo? prices)
    {
        _prices = prices;
        UpdatePriceDisplay();
    }

    private void UpdatePriceDisplay()
    {
        var p = _prices;
        var foil = ShowsFoilVariant;
        TrendText = Formatting.Money(foil ? p?.TrendFoil : p?.Trend);
        LowText = Formatting.Money(foil ? p?.LowFoil : p?.Low);
        Avg30Text = Formatting.Money(foil ? p?.Avg30Foil : p?.Avg30);
        PriceVariantText = foil ? (Game == Game.Pokemon ? "Prijzen voor reverse holo" : "Prijzen voor foil") : "";
    }

    /// <summary>Vraagt de voorgestelde prijs opnieuw op; laat een zelf aangepaste prijs staan.</summary>
    public async Task RecalculatePriceAsync()
    {
        var version = ++_priceVersion; // ook als er niets te berekenen is: een lopende berekening is achterhaald
        if (Card?.IdProduct is not { } idProduct)
        {
            IsPricing = false;
            PriceMessage = NoProductMessage;
            return;
        }

        if (SelectedCondition is null || SelectedLanguage?.Value is not { } language)
        {
            IsPricing = false;
            return;
        }

        var query = new PriceQuery(idProduct, Game, SelectedCondition.Value, language, IsFoil, IsFirstEdition, IsReverseHolo);
        IsPricing = true;
        try
        {
            var suggestion = await _api.SuggestPriceAsync(query);
            if (version != _priceVersion)
            {
                return; // er is intussen iets anders gekozen
            }

            var previousSuggestion = SuggestedPrice;
            SetPrices(suggestion.Prices);
            SuggestedPrice = suggestion.SuggestedPrice;
            PriceMessage = suggestion.SuggestedPrice is null ? "Geen prijs bekend voor deze kaart; vul zelf een prijs in." : null;
            if (suggestion.SuggestedPrice is { } suggested && !IsPriceEditedByUser(previousSuggestion))
            {
                PriceText = Formatting.PriceInput(suggested);
            }
        }
        catch (ApiException ex)
        {
            if (version == _priceVersion)
            {
                PriceMessage = ex.Message;
            }
        }
        finally
        {
            if (version == _priceVersion)
            {
                IsPricing = false;
            }
        }
    }

    /// <summary>
    /// True als de gebruiker de prijs zelf heeft ingevuld: het veld is niet leeg en wijkt af van de vorige voorgestelde prijs.
    /// </summary>
    private bool IsPriceEditedByUser(decimal? previousSuggestion) =>
        !string.IsNullOrWhiteSpace(PriceText)
        && !(Formatting.TryParsePrice(PriceText, out var current) && previousSuggestion == current);

    // ---- Zoeken ----

    private bool CanSearch() => !IsSearching && !string.IsNullOrWhiteSpace(SearchText) && SearchText.Trim().Length >= 2;

    [RelayCommand(CanExecute = nameof(CanSearch))]
    private async Task SearchAsync()
    {
        var query = SearchText!.Trim();
        IsSearching = true;
        try
        {
            var results = await _api.SearchAsync(query, SelectedSearchGame?.Value ?? Game);
            _loading = true;
            try
            {
                SetCandidates(
                    results.Count == 0 ? $"Niets gevonden voor '{query}'" : $"Zoekresultaten voor '{query}' ({results.Count})",
                    results.Select(r => new CandidateItem(r.Card, r.Prices)));
            }
            finally
            {
                _loading = false;
            }
        }
        catch (ApiException ex)
        {
            await _dialogs.AlertAsync("Zoeken mislukt", ex.Message);
        }
        finally
        {
            IsSearching = false;
        }
    }


    // ---- Opslaan / verwijderen ----

    private bool CanSave() => !IsSaving;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (BuildRequest() is not { } request)
        {
            return;
        }

        // Een tikfout als 150 i.p.v. 1,50 niet ongemerkt in de wachtrij zetten.
        if (Formatting.IsImplausiblePrice(request.Price, request.TrendSnapshot)
            && !await _dialogs.ConfirmAsync("Onwaarschijnlijke prijs",
                $"{Formatting.Money(request.Price)} is meer dan {Formatting.ImplausiblePriceFactor:0}× de trendprijs ({Formatting.Money(request.TrendSnapshot)}). Klopt de prijs?",
                "Toch opslaan", "Aanpassen"))
        {
            return;
        }

        IsSaving = true;
        try
        {
            if (_queueItemId is { } id)
            {
                await _api.UpdateQueueItemAsync(id, request);
                Clear();
                await _dialogs.ToastAsync("Wijzigingen opgeslagen");
                await _navigation.GoToAsync(AppTab.Queue);
            }
            else
            {
                var result = await _api.AddToQueueAsync(request);
                Clear();
                _messenger.Send(new ScannedCardQueuedMessage(request.ScanId));
                await _dialogs.ToastAsync(result.Merged
                    ? $"Bestaand item opgehoogd naar {result.Item.Quantity} stuks"
                    : $"{result.Item.Name} staat in de wachtrij");
                await _navigation.GoToAsync(AppTab.Scan);
            }
        }
        catch (ApiException ex)
        {
            await _dialogs.AlertAsync(ex.IsConnectionProblem ? "Server niet bereikbaar" : "Opslaan mislukt", ex.Message);
        }
        finally
        {
            IsSaving = false;
        }
    }

    private bool CanDelete() => !IsSaving && IsExistingItem;

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        if (_queueItemId is not { } id
            || !await _dialogs.ConfirmAsync("Verwijderen", $"{Name} uit de wachtrij verwijderen?", "Verwijderen"))
        {
            return;
        }

        IsSaving = true;
        try
        {
            await _api.DeleteQueueItemAsync(id);
            Clear();
            await _dialogs.ToastAsync("Verwijderd uit de wachtrij");
            await _navigation.GoToAsync(AppTab.Queue);
        }
        catch (ApiException ex)
        {
            await _dialogs.AlertAsync("Verwijderen mislukt", ex.Message);
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>Een achterkant fotograferen om de conditie te bevestigen; de kaart wordt daarna opnieuw herkend.</summary>
    [RelayCommand]
    private void AddBackPhoto() => RequestPhoto(back: true);

    /// <summary>De voorkant opnieuw fotograferen (onscherp, glans, verkeerde kaart herkend).</summary>
    [RelayCommand]
    private void RetakePhoto() => RequestPhoto(back: false);

    private void RequestPhoto(bool back)
    {
        if (CurrentScanId is { } scanId)
        {
            _messenger.Send(new ScanPhotoRequestMessage(scanId, back));
        }
    }

    [RelayCommand]
    private async Task CancelAsync()
    {
        var backTo = IsExistingItem ? AppTab.Queue : AppTab.Scan;
        Clear();
        await _navigation.GoToAsync(backTo);
    }

    /// <summary>Controleert de invoer; toont een melding en geeft null als er iets niet klopt.</summary>
    internal QueueItemRequest? BuildRequest()
    {
        string? error = null;
        var quantity = 0;
        var price = 0m;
        if (Card is null || Card.IdProduct is not > 0)
        {
            error = "Deze kaart heeft geen Cardmarket-product. Kies een kandidaat of zoek de kaart op naam.";
        }
        else if (!Formatting.TryParseQuantity(QuantityText, out quantity))
        {
            error = "Vul een aantal in van 1 tot en met 999.";
        }
        else if (!Formatting.TryParsePrice(PriceText, out price) || price <= 0)
        {
            error = "Vul een geldige prijs in, bijvoorbeeld 1,50.";
        }
        else if (SelectedCondition is null || SelectedLanguage?.Value is null)
        {
            error = "Kies een conditie en een taal.";
        }

        if (error is not null)
        {
            _ = _dialogs.AlertAsync("Controleer de invoer", error);
            return null;
        }

        var foil = ShowsFoilVariant;
        return new QueueItemRequest
        {
            ScanId = _scanId,
            Game = Game,
            IdProduct = Card!.IdProduct!.Value,
            Name = Card.Name,
            SetCode = Card.SetCode,
            SetName = Card.SetName,
            CollectorNumber = Card.CollectorNumber,
            ImageUrl = Card.ImageUrl,
            Condition = SelectedCondition!.Value,
            Language = SelectedLanguage!.Value!.Value,
            IsFoil = IsFoil,
            IsFirstEdition = IsFirstEdition,
            IsReverseHolo = IsReverseHolo,
            Quantity = quantity,
            Price = price,
            Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment.Trim(),
            TrendSnapshot = foil ? _prices?.TrendFoil : _prices?.Trend,
            LowSnapshot = foil ? _prices?.LowFoil : _prices?.Low,
            Avg30Snapshot = foil ? _prices?.Avg30Foil : _prices?.Avg30,
        };
    }
}
