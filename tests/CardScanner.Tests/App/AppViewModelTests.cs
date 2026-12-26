using CardScanner.App.Services;
using CardScanner.App.ViewModels;
using CardScanner.Core;

namespace CardScanner.Tests.App;

/// <summary>De viewmodels van de app met de echte API-client tegen de echte server (in-process).</summary>
public sealed class AppViewModelTests : IDisposable
{
    private readonly AppHarness _app = new();

    public void Dispose() => _app.Dispose();

    private async Task<ScanViewModel> ScanBoltAsync()
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        await scan.PickFrontCommand.ExecuteAsync(null);
        await scan.RecognizeCommand.ExecuteAsync(null);
        return scan;
    }

    // ---- Scan ----

    [Fact]
    public async Task Scan_needs_a_front_photo_then_recognizes_and_opens_the_result_tab()
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        Assert.False(scan.RecognizeCommand.CanExecute(null));

        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Camera);
        await scan.PickFrontCommand.ExecuteAsync(null);
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        await scan.PickBackCommand.ExecuteAsync(null);

        Assert.Equal(["camera", "galerij"], _app.Photos.Calls);
        Assert.Equal([ScanViewModel.Camera, ScanViewModel.Gallery], _app.Dialogs.Choices[0].Options);
        Assert.True(scan.HasFront && scan.HasBack);
        Assert.True(scan.RecognizeCommand.CanExecute(null));

        await scan.RecognizeCommand.ExecuteAsync(null);

        Assert.False(scan.IsBusy);
        Assert.Equal([AppTab.Result], _app.Navigation.Visited);
        var editor = _app.Editor;
        Assert.True(editor.HasCard);
        Assert.Equal("Lightning Bolt", editor.Name);
        Assert.Equal("Magic 2010 (M10) #146", editor.SetLine);
        Assert.Equal("/cache/camera.jpg", editor.OwnPhoto);
        Assert.Equal(Condition.EX, editor.SelectedCondition!.Value);
        Assert.Equal("€ 1,34", editor.TrendText);
        Assert.Equal("1,14", editor.PriceText);
        Assert.Equal("In wachtrij zetten", editor.SaveButtonText);
    }

    [Fact]
    public async Task Scan_without_camera_goes_straight_to_the_gallery()
    {
        var scan = _app.CreateScan();
        Assert.Equal("Automatisch", scan.SelectedGame.Label);
        _app.Photos.IsCameraAvailable = false;

        await scan.PickFrontCommand.ExecuteAsync(null);

        Assert.Equal(["galerij"], _app.Photos.Calls);
        Assert.Empty(_app.Dialogs.Choices);
    }

    [Fact]
    public async Task Scan_failure_shows_a_dutch_message_and_stays_on_the_scan_tab()
    {
        await _app.Factory.LoadCatalogAsync();
        _app.Factory.Recognizer.Fail = true;
        var scan = _app.CreateScan();
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        await scan.PickFrontCommand.ExecuteAsync(null);

        await scan.RecognizeCommand.ExecuteAsync(null);

        var (title, message) = Assert.Single(_app.Dialogs.Alerts);
        Assert.Equal("Herkenning mislukt", title);
        Assert.Contains("De kaart kon niet worden herkend", message);
        Assert.Equal(message, scan.ErrorMessage);
        Assert.Empty(_app.Navigation.Visited);
        Assert.False(_app.Editor.HasCard);
    }

    [Fact]
    public async Task Photo_permission_problem_is_explained()
    {
        var scan = _app.CreateScan();
        _app.Photos.Throw = new PhotoPermissionException("denied");
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Camera);

        await scan.PickFrontCommand.ExecuteAsync(null);

        Assert.False(scan.HasFront);
        Assert.Contains("Geen toestemming", Assert.Single(_app.Dialogs.Alerts).Message);
    }

    // ---- Resultaat/bewerken ----

    [Fact]
    public async Task Changing_condition_or_foil_recalculates_and_overwrites_an_untouched_price()
    {
        await ScanBoltAsync();
        var editor = _app.Editor;

        editor.SelectedCondition = editor.ConditionOptions.Single(o => o.Value == Condition.GD);
        await editor.PendingWork;
        Assert.Equal("€ 0,94", editor.SuggestedPriceText);
        Assert.Equal("0,94", editor.PriceText);

        editor.IsFoil = true;
        await editor.PendingWork;
        Assert.Equal(4.01m, editor.SuggestedPrice); // 5,73 × 0,7
        Assert.Equal("4,01", editor.PriceText);
        Assert.Equal("€ 5,73", editor.TrendText);
        Assert.Equal("Prijzen voor foil", editor.PriceVariantText);
    }

    [Fact]
    public async Task A_price_typed_by_the_user_is_not_overwritten()
    {
        await ScanBoltAsync();
        var editor = _app.Editor;

        editor.PriceText = "2,50";
        editor.SelectedCondition = editor.ConditionOptions.Single(o => o.Value == Condition.NM);
        await editor.PendingWork;

        Assert.Equal(1.34m, editor.SuggestedPrice);
        Assert.Equal("2,50", editor.PriceText);
    }

    [Fact]
    public async Task Language_picker_shows_dutch_and_english_and_more_via_a_choice()
    {
        await ScanBoltAsync();
        var editor = _app.Editor;
        Assert.Equal(["Nederlands", "Engels", CardEditViewModel.MoreLanguagesLabel], editor.LanguageOptions.Select(o => o.Label));
        Assert.Equal(Language.English, editor.SelectedLanguage!.Value);

        _app.Dialogs.ChooseAnswers.Enqueue("Duits");
        editor.SelectedLanguage = editor.LanguageOptions.Last();
        await editor.PendingWork;

        Assert.Equal(Language.German, editor.SelectedLanguage!.Value);
        Assert.Equal(["Nederlands", "Engels", "Duits", CardEditViewModel.MoreLanguagesLabel], editor.LanguageOptions.Select(o => o.Label));
        Assert.DoesNotContain("Engels", _app.Dialogs.Choices.Last().Options);

        // Annuleren zet de vorige taal terug.
        editor.SelectedLanguage = editor.LanguageOptions.Last();
        await editor.PendingWork;
        Assert.Equal(Language.German, editor.SelectedLanguage!.Value);
    }

    [Fact]
    public async Task Search_by_name_lists_printings_and_choosing_one_selects_it()
    {
        await ScanBoltAsync();
        var editor = _app.Editor;

        editor.SearchText = "delver";
        await editor.SearchCommand.ExecuteAsync(null);

        var delver = Assert.Single(editor.Candidates);
        Assert.StartsWith("Zoekresultaten voor 'delver'", editor.CandidatesTitle);

        editor.SelectCandidateCommand.Execute(delver);
        await editor.PendingWork;

        Assert.True(delver.IsSelected);
        Assert.Equal(delver.Card.Name, editor.Name);
        Assert.Equal(delver.Card.IdProduct, editor.BuildRequest()!.IdProduct);
    }

    [Fact]
    public async Task Queueing_a_duplicate_reports_the_merge_and_returns_to_an_empty_scan_tab()
    {
        var scan = await ScanBoltAsync();
        await _app.Editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Lightning Bolt staat in de wachtrij", _app.Dialogs.Toasts.Last());
        Assert.Equal(AppTab.Scan, _app.Navigation.Visited.Last());
        Assert.False(scan.HasFront); // leeg Scan-scherm
        Assert.False(_app.Editor.HasCard);

        // Zelfde kaart nog een keer: de server voegt samen.
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        await scan.PickFrontCommand.ExecuteAsync(null);
        await scan.RecognizeCommand.ExecuteAsync(null);
        await _app.Editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Bestaand item opgehoogd naar 2 stuks", _app.Dialogs.Toasts.Last());
        var queue = await _app.Api.GetQueueAsync(null);
        Assert.Equal(2, Assert.Single(queue.Items).Quantity);
    }

    [Fact]
    public async Task Choosing_a_printing_without_cardmarket_link_clears_the_old_prices()
    {
        await _app.Factory.LoadCatalogAsync();
        var bolt = new CardCandidate { Game = Game.Magic, IdProduct = 21192, Name = "Lightning Bolt", SetCode = "M10", CollectorNumber = "146" };
        var unknown = new CardCandidate { Game = Game.Magic, Name = "Lightning Bolt", SetCode = "XXX", CollectorNumber = "1" };
        var editor = _app.Editor;
        editor.LoadScan(new ScanResult
        {
            ScanId = Guid.NewGuid(),
            Recognition = new RecognitionResult { Name = "Lightning Bolt", Condition = Condition.NM },
            Candidates = [bolt, unknown],
            SelectedCandidate = bolt,
            Prices = new PriceInfo { Trend = 1.34m },
            SuggestedPrice = 1.34m,
        }, null);
        Assert.Equal("€ 1,34", editor.TrendText);

        editor.SelectCandidateCommand.Execute(editor.Candidates[1]);
        await editor.PendingWork;

        Assert.Equal("–", editor.TrendText);
        Assert.Null(editor.SuggestedPrice);
        Assert.Equal("", editor.PriceText);
        Assert.Contains("Geen Cardmarket-product", editor.PriceMessage);
        Assert.False(editor.IsPricing);

        // Terug naar de gekoppelde printing: prijs wordt weer voorgesteld en ingevuld.
        editor.SelectCandidateCommand.Execute(editor.Candidates[0]);
        await editor.PendingWork;
        Assert.Equal("1,34", editor.PriceText);
        Assert.Null(editor.PriceMessage);
    }

    [Fact]
    public async Task Scanning_while_a_queue_item_is_open_asks_first()
    {
        var scan = await ScanBoltAsync();
        await _app.Editor.SaveCommand.ExecuteAsync(null);
        var queue = _app.CreateQueue();
        await queue.RefreshCommand.ExecuteAsync(null);
        _app.Dialogs.ChooseAnswers.Enqueue(QueueViewModel.EditAction);
        await queue.OpenItemCommand.ExecuteAsync(queue.Items[0]);
        Assert.True(_app.Editor.DeleteCommand.CanExecute(null));

        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        await scan.PickFrontCommand.ExecuteAsync(null);
        _app.Dialogs.ConfirmAnswer = false;
        var calls = _app.Factory.Recognizer.Calls;
        await scan.RecognizeCommand.ExecuteAsync(null);

        Assert.Equal(calls, _app.Factory.Recognizer.Calls); // niet naar de server gestuurd
        Assert.True(_app.Editor.IsExistingItem);
        Assert.Contains("wachtrij-item open", _app.Dialogs.Confirms.Last());
    }

    [Fact]
    public async Task Invalid_quantity_or_price_is_not_sent()
    {
        await ScanBoltAsync();
        var editor = _app.Editor;

        editor.QuantityText = "0";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("aantal", _app.Dialogs.Alerts.Last().Message);

        editor.QuantityText = "2";
        editor.PriceText = "abc";
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("geldige prijs", _app.Dialogs.Alerts.Last().Message);

        Assert.Empty((await _app.Api.GetQueueAsync(null)).Items);
        Assert.True(editor.HasCard);
    }

    // ---- Scanlijst (Claude-wachtrij op het toestel) ----

    private async Task AddPhotoToBatchAsync(ScanViewModel scan, string quantity)
    {
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Camera);
        await scan.PickFrontCommand.ExecuteAsync(null);
        scan.QuantityText = quantity;
        await scan.AddToBatchCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task Batch_takes_photo_then_quantity_without_waiting_and_recognizes_in_the_background()
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        Assert.False(scan.AddToBatchCommand.CanExecute(null));
        Assert.False(scan.HasBatch);

        await AddPhotoToBatchAsync(scan, "3");
        // Meteen klaar voor de volgende kaart: geen foto meer, aantal terug op 1, niet naar Resultaat.
        Assert.False(scan.HasFront);
        Assert.Equal("1", scan.QuantityText);
        await AddPhotoToBatchAsync(scan, "1");
        Assert.Empty(_app.Navigation.Visited);

        await scan.BatchWork;

        Assert.Equal(2, scan.Batch.Count);
        Assert.All(scan.Batch, i => Assert.Equal(BatchScanStatus.Done, i.Status));
        Assert.Equal(2, _app.Factory.Recognizer.Calls);
        Assert.Equal("2 foto's · 2 klaar om te bekijken", scan.BatchSummary);
        var first = scan.Batch[0];
        Assert.Equal("Lightning Bolt", first.Title);
        Assert.Equal("Magic 2010 (M10) #146", first.SetLine);
        Assert.Equal("3×", first.QuantityText);
        Assert.Equal("Klaar: tik om te bekijken", first.StatusText);

        // Later bekijken: het resultaat opent met het aantal van de foto.
        await scan.OpenBatchItemCommand.ExecuteAsync(first);
        Assert.Equal([AppTab.Result], _app.Navigation.Visited);
        Assert.Equal("Lightning Bolt", _app.Editor.Name);
        Assert.Equal("3", _app.Editor.QuantityText);
        Assert.Equal("/cache/camera.jpg", _app.Editor.OwnPhoto);

        // Een half gemaakte volgende scan blijft staan als een kaart uit de lijst in de wachtrij gaat.
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        await scan.PickFrontCommand.ExecuteAsync(null);
        await _app.Editor.SaveCommand.ExecuteAsync(null);

        Assert.Single(scan.Batch);
        Assert.DoesNotContain(first, scan.Batch);
        Assert.True(scan.HasFront);
        Assert.Equal("1 foto · 1 klaar om te bekijken", scan.BatchSummary);
        var queued = Assert.Single((await _app.Api.GetQueueAsync(null)).Items);
        Assert.Equal(3, queued.Quantity);
    }

    [Fact]
    public async Task Batch_failure_can_be_retried_and_items_can_be_removed()
    {
        await _app.Factory.LoadCatalogAsync();
        _app.Factory.Recognizer.Fail = true;
        var scan = _app.CreateScan();

        await AddPhotoToBatchAsync(scan, "2");
        await scan.BatchWork;

        var item = Assert.Single(scan.Batch);
        Assert.Equal(BatchScanStatus.Failed, item.Status);
        Assert.Contains("De kaart kon niet worden herkend", item.StatusText);
        Assert.Equal("1 foto · 1 mislukt", scan.BatchSummary);
        Assert.Empty(_app.Dialogs.Alerts); // geen pop-up midden in het scannen

        _app.Factory.Recognizer.Fail = false;
        await scan.OpenBatchItemCommand.ExecuteAsync(item);
        await scan.BatchWork;

        Assert.Equal(BatchScanStatus.Done, item.Status);
        Assert.Null(item.Error);
        Assert.Empty(_app.Navigation.Visited);

        scan.RemoveBatchItemCommand.Execute(item);
        Assert.Empty(scan.Batch);
        Assert.False(scan.HasBatch);
        Assert.Equal("", scan.BatchSummary);
    }

    [Fact]
    public async Task Saving_a_batch_card_removed_from_the_list_keeps_the_next_scan()
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        await AddPhotoToBatchAsync(scan, "2");
        await scan.BatchWork;
        var item = scan.Batch[0];
        await scan.OpenBatchItemCommand.ExecuteAsync(item);
        scan.RemoveBatchItemCommand.Execute(item);
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        await scan.PickFrontCommand.ExecuteAsync(null);
        scan.QuantityText = "4";

        await _app.Editor.SaveCommand.ExecuteAsync(null);

        Assert.True(scan.HasFront);
        Assert.Equal("4", scan.QuantityText);
    }

    [Fact]
    public async Task Direct_recognize_uses_the_quantity_and_resets_it_after_saving()
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        await scan.PickFrontCommand.ExecuteAsync(null);
        scan.QuantityText = "4";

        await scan.RecognizeCommand.ExecuteAsync(null);
        Assert.Equal("4", _app.Editor.QuantityText);
        await _app.Editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(4, Assert.Single((await _app.Api.GetQueueAsync(null)).Items).Quantity);
        Assert.False(scan.HasFront);
        Assert.Equal("1", scan.QuantityText);
    }

    [Fact]
    public async Task Batch_rejects_an_invalid_quantity_and_keeps_the_photo()
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();

        await AddPhotoToBatchAsync(scan, "0");

        Assert.Empty(scan.Batch);
        Assert.True(scan.HasFront);
        Assert.Equal("Vul een aantal in van 1 tot en met 999.", _app.Dialogs.Alerts.Single().Message);
    }

    [Fact]
    public async Task Opening_a_batch_result_asks_before_replacing_an_unsaved_direct_scan()
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        await AddPhotoToBatchAsync(scan, "1");
        await scan.BatchWork;
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        await scan.PickFrontCommand.ExecuteAsync(null);
        await scan.RecognizeCommand.ExecuteAsync(null); // direct herkend, nog niet opgeslagen
        _app.Dialogs.ConfirmAnswer = false;

        await scan.OpenBatchItemCommand.ExecuteAsync(scan.Batch[0]);

        Assert.Contains("nog niet in de wachtrij staat", _app.Dialogs.Confirms.Single());
        Assert.Equal("/cache/galerij.jpg", _app.Editor.OwnPhoto);

        // Een andere kaart uit de scanlijst vervangen mag zonder vragen (die blijft in de lijst staan).
        _app.Dialogs.ConfirmAnswer = true;
        await scan.OpenBatchItemCommand.ExecuteAsync(scan.Batch[0]);
        await scan.OpenBatchItemCommand.ExecuteAsync(scan.Batch[0]);
        Assert.Equal(2, _app.Dialogs.Confirms.Count);
    }

    // ---- Wachtrij ----

    [Fact]
    public async Task Queue_shows_totals_and_filters_by_status()
    {
        await ScanBoltAsync();
        _app.Editor.QuantityText = "3";
        await _app.Editor.SaveCommand.ExecuteAsync(null);
        var queue = _app.CreateQueue();

        await queue.RefreshCommand.ExecuteAsync(null);

        var row = Assert.Single(queue.Items);
        Assert.Equal("3 kaarten · totale waarde € 3,42", queue.TotalText);
        Assert.Equal("Lightning Bolt", row.Name);
        Assert.Equal("Magic 2010 (M10) #146", row.SetLine);
        Assert.Equal("EX · Engels", row.Details);
        Assert.Equal("3× € 1,14", row.QuantityAndPrice);
        Assert.Equal("In wachtrij", row.StatusText);
        Assert.False(queue.IsRefreshing);

        queue.SelectedFilter = queue.Filters.Single(f => f.Value == QueueStatus.Posted);
        await queue.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(queue.Items);
        Assert.Equal("Geen items met status Geplaatst.", queue.EmptyText);

        queue.SelectedFilter = queue.Filters.Single(f => f.Value == QueueStatus.Queued);
        await queue.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("In wachtrij", Assert.Single(queue.Items).StatusText);
    }

    [Fact]
    public void Queue_filters_use_the_same_dutch_status_text_as_the_list()
    {
        var queue = _app.CreateQueue();

        Assert.Equal(["Alle", "In wachtrij", "Wordt geplaatst", "Geplaatst", "Mislukt"], queue.Filters.Select(f => f.Label));
        Assert.Null(queue.Filters[0].Value);
        Assert.Equal(Enum.GetValues<QueueStatus>().Cast<QueueStatus?>(), queue.Filters.Skip(1).Select(f => f.Value));
        Assert.All(queue.Filters.Skip(1), f => Assert.Equal(Formatting.StatusLabel(f.Value!.Value), f.Label));
        Assert.Contains(queue.Filters, f => f.Value == QueueStatus.Posting);
        Assert.Same(queue.Filters[0], queue.SelectedFilter);
    }

    [Fact]
    public async Task Tapping_a_queued_item_edits_it_with_put()
    {
        await ScanBoltAsync();
        await _app.Editor.SaveCommand.ExecuteAsync(null);
        var queue = _app.CreateQueue();
        await queue.RefreshCommand.ExecuteAsync(null);

        _app.Dialogs.ChooseAnswers.Enqueue(QueueViewModel.EditAction);
        await queue.OpenItemCommand.ExecuteAsync(queue.Items[0]);
        var editor = _app.Editor;
        await editor.PendingWork;

        Assert.Equal(AppTab.Result, _app.Navigation.Visited.Last());
        Assert.True(editor.IsExistingItem);
        Assert.Equal("Opslaan", editor.SaveButtonText);
        Assert.Equal("1,14", editor.PriceText);

        editor.QuantityText = "4";
        editor.Comment = "hoekje";
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(AppTab.Queue, _app.Navigation.Visited.Last());
        var item = Assert.Single((await _app.Api.GetQueueAsync(null)).Items);
        Assert.Equal(4, item.Quantity);
        Assert.Equal("hoekje", item.Comment);
    }

    [Fact]
    public async Task Deleting_asks_for_confirmation()
    {
        await ScanBoltAsync();
        await _app.Editor.SaveCommand.ExecuteAsync(null);
        var queue = _app.CreateQueue();
        await queue.RefreshCommand.ExecuteAsync(null);

        _app.Dialogs.ConfirmAnswer = false;
        _app.Dialogs.ChooseAnswers.Enqueue(QueueViewModel.DeleteAction);
        await queue.OpenItemCommand.ExecuteAsync(queue.Items[0]);
        Assert.Single(queue.Items);

        _app.Dialogs.ConfirmAnswer = true;
        _app.Dialogs.ChooseAnswers.Enqueue(QueueViewModel.DeleteAction);
        await queue.OpenItemCommand.ExecuteAsync(queue.Items[0]);

        Assert.Empty(queue.Items);
        Assert.Equal("1× Lightning Bolt uit de wachtrij verwijderen?", _app.Dialogs.Confirms.Last());
        Assert.Equal("De wachtrij is leeg.", queue.EmptyText);
    }

    [Fact]
    public async Task Posted_items_cannot_be_edited()
    {
        await ScanBoltAsync();
        await _app.Editor.SaveCommand.ExecuteAsync(null);
        var id = (await _app.Api.GetQueueAsync(null)).Items[0].Id;
        using (var http = _app.Factory.CreateClient())
        {
            (await http.PostAsync($"/api/queue/{id}/posted", null)).EnsureSuccessStatusCode();
        }

        var queue = _app.CreateQueue();
        await queue.RefreshCommand.ExecuteAsync(null);
        await queue.OpenItemCommand.ExecuteAsync(queue.Items[0]);

        Assert.Contains("Alleen items die nog in de wachtrij staan", _app.Dialogs.Alerts.Last().Message);
        Assert.DoesNotContain(_app.Dialogs.Choices, c => c.Title == "Lightning Bolt");
    }

    [Fact]
    public async Task Unreachable_server_shows_an_error_on_the_queue()
    {
        _app.Settings.ServerUrl = "http://127.0.0.1:1";
        var api = new CardScannerApiClient(CardScannerApiClient.CreateHttpClient(), _app.Settings);
        var queue = new QueueViewModel(api, _app.Dialogs, _app.Navigation, _app.Editor);

        await queue.RefreshCommand.ExecuteAsync(null);

        Assert.Contains("niet bereikbaar", queue.ErrorMessage);
        Assert.False(queue.IsRefreshing);
    }

    // ---- Instellingen ----

    [Fact]
    public async Task Settings_validate_save_and_test_the_connection()
    {
        var settings = new SettingsViewModel(_app.Settings, _app.Api) { ServerUrl = "niet een url://" };
        Assert.False(settings.TrySave());
        Assert.Contains("geen geldige server-URL", settings.StatusText);
        Assert.Equal("http://localhost", _app.Settings.ServerUrl);

        settings.ServerUrl = " localhost/ ";
        await settings.TestConnectionCommand.ExecuteAsync(null);

        Assert.Equal("http://localhost", _app.Settings.ServerUrl);
        Assert.True(settings.IsConnected);
        Assert.StartsWith("Verbonden met de server.", settings.StatusText);

        settings.ResetToDefaultCommand.Execute(null);
        Assert.Equal("http://server:5090", _app.Settings.ServerUrl);
    }
}
