using System.Collections.ObjectModel;
using CardScanner.App.Services;
using CardScanner.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CardScanner.App.ViewModels;

/// <summary>Tab Wachtrij: overzicht met filter op status, totalen, bewerken en verwijderen van items die in de wachtrij staan.</summary>
public sealed partial class QueueViewModel : ObservableObject
{
    public const string EditAction = "Bewerken";
    public const string DeleteAction = "Verwijderen";
    public const string SoldAction = "Verkocht (elders)";

    private readonly ICardScannerApi _api;
    private readonly IDialogService _dialogs;
    private readonly INavigationService _navigation;
    private readonly CardEditViewModel _editor;
    private readonly bool _constructed;
    private int _loadVersion;

    public QueueViewModel(ICardScannerApi api, IDialogService dialogs, INavigationService navigation, CardEditViewModel editor)
    {
        _api = api;
        _dialogs = dialogs;
        _navigation = navigation;
        _editor = editor;
        SelectedFilter = Filters[0];
        _constructed = true;
    }

    /// <summary>"Alle" plus elke status, met dezelfde Nederlandse tekst als de lijst (<see cref="Formatting.StatusLabel"/>).</summary>
    public IReadOnlyList<Option<QueueStatus?>> Filters { get; } =
    [
        new(null, "Alle"),
        .. Enum.GetValues<QueueStatus>().Select(s => new Option<QueueStatus?>(s, Formatting.StatusLabel(s))),
    ];

    public ObservableCollection<QueueRow> Items { get; } = [];

    [ObservableProperty]
    public partial Option<QueueStatus?>? SelectedFilter { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    public partial string TotalText { get; private set; } = "";

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    [ObservableProperty]
    public partial string? EmptyText { get; private set; }

    partial void OnSelectedFilterChanged(Option<QueueStatus?>? value)
    {
        if (value is null)
        {
            SelectedFilter = Filters[0];
            return;
        }

        // Bij het opbouwen nog niet laden; dat doet de pagina bij het verschijnen.
        if (_constructed)
        {
            RefreshCommand.Execute(null);
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var version = ++_loadVersion;
        IsRefreshing = true;
        try
        {
            var result = await _api.GetQueueAsync(SelectedFilter?.Value);
            if (version != _loadVersion)
            {
                return; // er is intussen een ander filter gekozen
            }

            Items.Clear();
            foreach (var item in result.Items)
            {
                Items.Add(new QueueRow(item, item.ScanId is { } scanId ? _api.PhotoUrl(scanId) : null));
            }

            var cards = result.TotalQuantity == 1 ? "1 kaart" : $"{result.TotalQuantity} kaarten";
            TotalText = $"{cards} · totale waarde {Formatting.Money(result.TotalValue)}";
            ErrorMessage = null;
            EmptyText = Items.Count == 0
                ? SelectedFilter?.Value is { } s ? $"Geen items met status {Formatting.StatusLabel(s)}." : "De wachtrij is leeg."
                : null;
        }
        catch (ApiException ex)
        {
            if (version == _loadVersion)
            {
                ErrorMessage = ex.Message;
                EmptyText = null;
            }
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsRefreshing = false;
            }
        }
    }

    [RelayCommand]
    private async Task OpenItemAsync(QueueRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (!row.IsEditable)
        {
            if (row.CanSell && await _dialogs.ChooseAsync($"{row.Name}: {row.StatusText}", [SoldAction]) == SoldAction)
            {
                await SellAsync(row);
                return;
            }

            if (!row.CanSell)
            {
                await _dialogs.AlertAsync(row.Name,
                    $"Dit item heeft status {Formatting.StatusLabel(row.Item.Status)}. Alleen items die nog in de wachtrij staan ({Formatting.StatusLabel(QueueStatus.Queued)}) kun je bewerken of verwijderen.");
            }

            return;
        }

        var action = await _dialogs.ChooseAsync(row.Name, [EditAction, SoldAction, DeleteAction]);
        if (action == SoldAction)
        {
            await SellAsync(row);
        }
        else if (action == EditAction)
        {
            if (_editor.HasUnsavedScan
                && !await _dialogs.ConfirmAsync("Herkende kaart",
                    "Op het tabblad Resultaat staat een herkende kaart die nog niet in de wachtrij staat. Die gaat verloren. Doorgaan?",
                    "Doorgaan"))
            {
                return;
            }

            _editor.LoadQueueItem(row.Item);
            await _navigation.GoToAsync(AppTab.Result);
        }
        else if (action == DeleteAction)
        {
            await DeleteAsync(row);
        }
    }

    /// <summary>
    /// Elders verkocht (niet via Cardmarket): het aantal gaat omlaag, of het item wordt Verkocht en telt niet meer mee
    /// in de voorraad. Staat het al op Cardmarket, dan moet het daar nog weg.
    /// </summary>
    private async Task SellAsync(QueueRow row)
    {
        var item = row.Item;
        var quantity = 1;
        if (item.Quantity > 1)
        {
            var answer = await _dialogs.PromptNumberAsync(SoldAction, $"Hoeveel van de {item.Quantity} zijn verkocht?", item.Quantity.ToString(), "Verkocht");
            if (answer is null)
            {
                return;
            }

            if (!int.TryParse(answer.Trim(), out quantity) || quantity < 1 || quantity > item.Quantity)
            {
                await _dialogs.AlertAsync(SoldAction, $"Vul een aantal van 1 tot en met {item.Quantity} in.");
                return;
            }
        }
        else if (!await _dialogs.ConfirmAsync(SoldAction, $"{item.Name} is elders verkocht en gaat uit de voorraad?", "Verkocht"))
        {
            return;
        }

        try
        {
            await _api.RecordSaleAsync(item.Id, new QueueSaleRequest { Quantity = quantity, Channel = QueueSaleRequest.Elsewhere });
            await _dialogs.ToastAsync(item.Status == QueueStatus.Posted
                ? "Verkocht. Haal hem ook van Cardmarket."
                : "Verkocht en uit de voorraad");
        }
        catch (ApiException ex)
        {
            await _dialogs.AlertAsync("Verkoop melden mislukt", ex.Message);
        }

        await RefreshAsync();
    }

    private async Task DeleteAsync(QueueRow row)
    {
        var item = row.Item;
        if (!await _dialogs.ConfirmAsync("Verwijderen", $"{item.Quantity}× {item.Name} uit de wachtrij verwijderen?", DeleteAction))
        {
            return;
        }

        try
        {
            await _api.DeleteQueueItemAsync(item.Id);
            await _dialogs.ToastAsync("Verwijderd uit de wachtrij");
        }
        catch (ApiException ex)
        {
            await _dialogs.AlertAsync("Verwijderen mislukt", ex.Message);
        }

        await RefreshAsync();
    }
}
