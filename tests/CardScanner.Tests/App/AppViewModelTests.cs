using CardScanner.App.Services;
using CardScanner.App.ViewModels;
using CardScanner.Core;
using CommunityToolkit.Mvvm.Messaging;
using NSubstitute;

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
    public async Task Release_build_goes_straight_to_the_camera_without_asking()
    {
        var scan = _app.CreateScan();
        _app.Photos.IsGalleryChoiceAllowed = false;
        _app.Photos.PhotosLeft = 1;

        await scan.PickFrontCommand.ExecuteAsync(null);
        await scan.QuickScanCommand.ExecuteAsync(null);

        Assert.Equal(["camera", "camera"], _app.Photos.Calls);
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

    [Theory]
    [InlineData("1,25", "1.25")]
    [InlineData("1.25", "1.25")]
    [InlineData("0,02", "0.02")]
    [InlineData("12", "12")]
    public async Task Price_with_comma_or_dot_gives_the_same_decimal(string text, string expected)
    {
        await ScanBoltAsync();
        _app.Editor.PriceText = text;

        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), _app.Editor.BuildRequest()!.Price);
    }

    [Fact]
    public async Task Price_typed_with_a_dot_is_queued()
    {
        await ScanBoltAsync();
        _app.Editor.PriceText = "1.25";

        await _app.Editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(1.25m, Assert.Single((await _app.Api.GetQueueAsync(null)).Items).Price);
        Assert.Empty(_app.Dialogs.Confirms);
    }

    [Fact]
    public async Task Implausibly_high_price_asks_before_queueing()
    {
        await ScanBoltAsync(); // trend € 1,34
        var editor = _app.Editor;
        editor.PriceText = "134";
        _app.Dialogs.ConfirmAnswer = false;

        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Contains("meer dan 20× de trendprijs (€ 1,34)", _app.Dialogs.Confirms.Last());
        Assert.Empty((await _app.Api.GetQueueAsync(null)).Items);
        Assert.True(editor.HasCard); // terug om aan te passen

        _app.Dialogs.ConfirmAnswer = true;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(134m, Assert.Single((await _app.Api.GetQueueAsync(null)).Items).Price);
    }

    // ---- Scanwachtrij op het toestel ----

    [Fact]
    public void Quick_scan_takes_photo_then_quantity_in_a_row_while_claude_works_in_the_background() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        var queue = scan.Queue;
        _app.Photos.PhotosLeft = 2; // daarna annuleert de gebruiker de camera
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Camera);
        _app.Dialogs.PromptAnswers.Enqueue("1");
        _app.Dialogs.PromptAnswers.Enqueue("1");
        var callsBefore = _app.Factory.Recognizer.Calls;

        await scan.QuickScanCommand.ExecuteAsync(null);

        // Foto, aantal, foto, aantal: niet gewacht op Claude, beide foto's staan erin met hun aantal.
        Assert.Equal(["camera", "camera", "camera"], _app.Photos.Calls);
        Assert.Equal([1, 1], queue.Jobs.Select(j => j.Quantity));
        Assert.Equal(["Foto 1: aantal", "Foto 2: aantal"], _app.Dialogs.Prompts.Select(p => p.Title));
        Assert.NotEqual(ScanJobStatus.Done, queue.Jobs[1].Status);
        Assert.Empty(_app.Navigation.Visited);

        await queue.Idle;
        Assert.All(queue.Jobs, j => Assert.Equal(ScanJobStatus.Done, j.Status));
        Assert.Equal(callsBefore + 2, _app.Factory.Recognizer.Calls);
        Assert.Equal("Lightning Bolt", queue.Jobs[0].Title);
        Assert.Equal("2 klaar om te bekijken", queue.SummaryText);

        await scan.ReviewNextCommand.ExecuteAsync(null);
        Assert.Equal(AppTab.Result, _app.Navigation.Visited.Last());
        Assert.Equal("1", _app.Editor.QuantityText);
        Assert.Equal("/appdata/scanqueue/1.jpg", _app.Editor.OwnPhoto); // de bewaarde kopie, niet de cache

        await _app.Editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(AppTab.Scan, _app.Navigation.Visited.Last());
        var job = Assert.Single(queue.Jobs); // de opgeslagen foto is weg
        Assert.Equal(1, Assert.Single((await _app.Api.GetQueueAsync(null)).Items).Quantity);

        // Tweede resultaat: dezelfde kaart, de server voegt samen.
        await scan.OpenJobCommand.ExecuteAsync(job);
        await _app.Editor.SaveCommand.ExecuteAsync(null);
        Assert.Empty(queue.Jobs);
        Assert.False(queue.HasJobs);
        Assert.Equal(2, Assert.Single((await _app.Api.GetQueueAsync(null)).Items).Quantity);
    });

    [Fact]
    public void Quick_scan_asks_the_quantity_per_photo_and_saves_it_to_the_server_queue() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        var queue = scan.Queue;
        _app.Photos.PhotosLeft = 5;
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        _app.Dialogs.PromptAnswers.Enqueue("4");
        _app.Dialogs.PromptAnswers.Enqueue("0"); // ongeldig: opnieuw gevraagd
        _app.Dialogs.PromptAnswers.Enqueue("2");
        _app.Dialogs.PromptAnswers.Enqueue(null); // terugknop: de foto blijft (aantal 1), de camera niet meer open

        await scan.QuickScanCommand.ExecuteAsync(null);

        Assert.Equal(["galerij", "galerij", "galerij"], _app.Photos.Calls);
        Assert.Equal([4, 2, 1], queue.Jobs.Select(j => j.Quantity));
        Assert.Equal(["4×", "2×", "1×"], queue.Jobs.Select(j => j.QuantityText));
        Assert.Equal(["Foto 1: aantal", "Foto 2: aantal", "Foto 2: aantal", "Foto 3: aantal"], _app.Dialogs.Prompts.Select(p => p.Title));
        Assert.Equal("Vul een aantal in van 1 tot en met 999.", _app.Dialogs.Prompts[2].Message);
        Assert.Empty(_app.Dialogs.Alerts);
        Assert.Equal([4, 2, 1], _app.ScanStore.Jobs.Select(j => j.Quantity)); // bewaard op het toestel

        await queue.Idle;
        await scan.ReviewNextCommand.ExecuteAsync(null);
        Assert.Equal("4", _app.Editor.QuantityText);
        await _app.Editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(4, Assert.Single((await _app.Api.GetQueueAsync(null)).Items).Quantity);
    });

    [Fact]
    public void Quick_scan_stop_keeps_the_entered_quantity_and_ends_the_series() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        var queue = scan.Queue;
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Camera);
        _app.Dialogs.QuantityAnswers.Enqueue(new QuantityAnswer("3", Stop: true));

        await scan.QuickScanCommand.ExecuteAsync(null);

        Assert.Equal(["camera"], _app.Photos.Calls); // geen nieuwe camera/kiezer na Stoppen
        Assert.Single(_app.Dialogs.Choices); // alleen de bronkeuze aan het begin
        var job = Assert.Single(queue.Jobs);
        Assert.Equal(3, job.Quantity);
        Assert.Equal(3, Assert.Single(_app.ScanStore.Jobs).Quantity);

        await queue.Idle;
        await scan.ReviewNextCommand.ExecuteAsync(null);
        Assert.Equal("3", _app.Editor.QuantityText);
        await _app.Editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(3, Assert.Single((await _app.Api.GetQueueAsync(null)).Items).Quantity);
    });

    [Fact]
    public void Quick_scan_stop_with_an_invalid_quantity_asks_again_and_auto_queues_with_the_final_quantity() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var recognized = _app.Factory.Recognizer.Result;
        recognized.Condition = Condition.LP; // onder de € 1 en zeker: automatisch naar de server, maar pas na het aantal
        recognized.ConditionConfidence = 0.9;
        var scan = _app.CreateScan();
        var queue = scan.Queue;
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Camera);
        _app.Dialogs.QuantityAnswers.Enqueue(new QuantityAnswer("0", Stop: true)); // ongeldig: opnieuw gevraagd
        _app.Dialogs.QuantityAnswers.Enqueue(new QuantityAnswer("", Stop: true)); // leeg: ook opnieuw
        _app.Dialogs.QuantityAnswers.Enqueue(new QuantityAnswer("2", Stop: true));

        await scan.QuickScanCommand.ExecuteAsync(null);

        Assert.Equal(["camera"], _app.Photos.Calls);
        Assert.Equal(["Foto 1: aantal", "Foto 1: aantal", "Foto 1: aantal"], _app.Dialogs.Prompts.Select(p => p.Title));
        Assert.Equal("Vul een aantal in van 1 tot en met 999.", _app.Dialogs.Prompts[1].Message);

        await queue.Idle;
        Assert.Empty(queue.Jobs);
        Assert.Equal(1, queue.AutoQueuedCount);
        Assert.Equal(2, Assert.Single((await _app.Api.GetQueueAsync(null)).Items).Quantity);
    });

    [Fact]
    public void Cheap_sure_card_waits_for_the_quantity_before_it_goes_into_the_server_queue() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var recognized = _app.Factory.Recognizer.Result;
        recognized.Condition = Condition.LP; // onder de € 1 en zeker: normaal meteen naar de server
        recognized.ConditionConfidence = 0.9;
        var queue = _app.CreateScan().Queue;

        var job = queue.Add(new PhotoFile("/cache/a.jpg", FakePhotos.Jpeg), 1, null);
        queue.BeginQuantityChange(job); // de vraag naar het aantal staat nog open
        await queue.Idle;

        Assert.Same(job, Assert.Single(queue.Jobs));
        Assert.Equal(ScanJobStatus.Done, job.Status);
        Assert.Empty((await _app.Api.GetQueueAsync(null)).Items);

        Assert.True(await queue.EndQuantityChangeAsync(job, 3));
        Assert.Empty(queue.Jobs);
        Assert.Equal(1, queue.AutoQueuedCount);
        Assert.Equal(3, Assert.Single((await _app.Api.GetQueueAsync(null)).Items).Quantity);
        Assert.False(await queue.EndQuantityChangeAsync(job, 5)); // staat niet meer in de scanlijst
    });

    /// <summary>Tik op een foto die nog herkend wordt; de herkenning (goedkoop en zeker) wordt klaar terwijl het menu openstaat.</summary>
    private async Task<(ScanViewModel Scan, ScanJob Job)> OpenMenuWhileCheapSureCardIsRecognizedAsync(string? choice, string? quantity = null)
    {
        await _app.Factory.LoadCatalogAsync();
        var recognized = _app.Factory.Recognizer.Result;
        recognized.Condition = Condition.LP; // onder de € 1 en zeker: normaal meteen naar de server
        recognized.ConditionConfidence = 0.9;
        var scan = _app.CreateScan();
        var queue = scan.Queue;
        var job = queue.Add(new PhotoFile("/cache/a.jpg", FakePhotos.Jpeg), 1, null);
        Assert.NotEqual(ScanJobStatus.Done, job.Status);

        _app.Dialogs.WhileChoosing = async () =>
        {
            await queue.Idle;
            Assert.Same(job, Assert.Single(queue.Jobs)); // het menu staat open: nog niet naar de server
            Assert.Equal(ScanJobStatus.Done, job.Status);
            Assert.Empty((await _app.Api.GetQueueAsync(null)).Items);
        };
        _app.Dialogs.ChooseAnswers.Enqueue(choice);
        if (quantity is not null)
        {
            _app.Dialogs.PromptAnswers.Enqueue(quantity);
        }

        await scan.OpenJobCommand.ExecuteAsync(job);
        Assert.Null(_app.Dialogs.WhileChoosing); // het menu is echt tijdens de herkenning getoond
        return (scan, job);
    }

    [Fact]
    public void Quantity_changed_from_the_menu_while_recognizing_goes_into_the_server_queue_with_the_new_quantity() => UiThread.Run(async () =>
    {
        var (scan, _) = await OpenMenuWhileCheapSureCardIsRecognizedAsync(ScanViewModel.ChangeQuantityAction, "4");

        Assert.Empty(scan.Queue.Jobs);
        Assert.Equal(1, scan.Queue.AutoQueuedCount);
        Assert.Equal(4, Assert.Single((await _app.Api.GetQueueAsync(null)).Items).Quantity);
        Assert.Empty(_app.Dialogs.Alerts);
    });

    [Fact]
    public void Cancelled_menu_while_recognizing_still_puts_the_card_into_the_server_queue_with_the_old_quantity() => UiThread.Run(async () =>
    {
        var (scan, _) = await OpenMenuWhileCheapSureCardIsRecognizedAsync(null);

        Assert.Empty(scan.Queue.Jobs);
        Assert.Equal(1, scan.Queue.AutoQueuedCount);
        Assert.Equal(1, Assert.Single((await _app.Api.GetQueueAsync(null)).Items).Quantity);
    });

    [Fact]
    public void Photo_removed_from_the_menu_while_recognizing_does_not_go_into_the_server_queue() => UiThread.Run(async () =>
    {
        var (scan, _) = await OpenMenuWhileCheapSureCardIsRecognizedAsync(ScanViewModel.RemoveJobAction);

        Assert.Empty(scan.Queue.Jobs);
        Assert.Equal(0, scan.Queue.AutoQueuedCount);
        Assert.Empty((await _app.Api.GetQueueAsync(null)).Items);
    });

    [Fact]
    public void Quantity_of_a_scanned_photo_can_be_changed_later() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        var queue = scan.Queue;
        var job = queue.Add(new PhotoFile("/cache/a.jpg", FakePhotos.Jpeg), 1, null);

        // Nog in de wachtrij: via tikken op de foto.
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.ChangeQuantityAction);
        _app.Dialogs.PromptAnswers.Enqueue("3");
        await scan.OpenJobCommand.ExecuteAsync(job);
        Assert.Equal(3, job.Quantity);
        Assert.Equal("3×", job.QuantityText);
        Assert.Equal(3, Assert.Single(_app.ScanStore.Jobs).Quantity);

        // Herkend en al open op Resultaat: via het menu (✕); het Resultaat-scherm krijgt het nieuwe aantal.
        await queue.Idle;
        await scan.OpenJobCommand.ExecuteAsync(job);
        Assert.Equal("3", _app.Editor.QuantityText);
        _app.Editor.QuantityText = "7"; // op Resultaat aangepast, nog niet opgeslagen
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.ChangeQuantityAction);
        _app.Dialogs.PromptAnswers.Enqueue("5");
        await scan.RemoveJobCommand.ExecuteAsync(job);
        Assert.Equal("7", _app.Dialogs.Prompts.Last().Initial); // de vraag begint bij het aantal op Resultaat
        Assert.Same(job, Assert.Single(queue.Jobs));
        Assert.Equal(5, job.Quantity);
        Assert.Equal("5", _app.Editor.QuantityText);

        // Annuleren laat het aantal staan.
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.ChangeQuantityAction);
        await scan.RemoveJobCommand.ExecuteAsync(job);
        Assert.Equal(5, job.Quantity);

        await _app.Editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(5, Assert.Single((await _app.Api.GetQueueAsync(null)).Items).Quantity);
        Assert.Empty(queue.Jobs);
    });

    [Fact]
    public void Cheap_card_with_a_sure_condition_goes_straight_into_the_server_queue() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var recognized = _app.Factory.Recognizer.Result;
        recognized.Condition = Condition.LP; // € 1,34 × 0,6: onder de € 1
        recognized.ConditionConfidence = 0.9;
        var scan = _app.CreateScan();

        var job = scan.Queue.Add(new PhotoFile("/cache/a.jpg", FakePhotos.Jpeg), 1, null);
        await scan.Queue.Idle;

        Assert.Empty(scan.Queue.Jobs);
        Assert.Empty(_app.ScanStore.Photos);
        Assert.Equal(1, scan.Queue.AutoQueuedCount);
        Assert.Equal("1 automatisch in de wachtrij", scan.Queue.SummaryText);
        Assert.True(scan.Queue.HasJobs); // de samenvatting blijft zichtbaar
        var item = Assert.Single((await _app.Api.GetQueueAsync(null)).Items);
        Assert.Equal(job.Result!.ScanId, item.ScanId);
        Assert.Equal(Condition.LP, item.Condition);
        Assert.Equal(1, item.Quantity);
        Assert.Equal(job.Result.SuggestedPrice, item.Price);
        Assert.InRange(item.Price, 0.02m, ScanRules.AutoQueueMaxPrice);
        Assert.Equal(1.34m, item.TrendSnapshot);
        Assert.Equal(21192, item.IdProduct);
    });

    [Fact]
    public void Cheap_card_with_an_unsure_condition_waits_to_be_reviewed() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var recognized = _app.Factory.Recognizer.Result;
        recognized.Condition = Condition.LP;
        recognized.ConditionConfidence = 0.6;
        var scan = _app.CreateScan();

        var job = scan.Queue.Add(new PhotoFile("/cache/a.jpg", FakePhotos.Jpeg), 1, null);
        await scan.Queue.Idle;

        Assert.Equal(ScanJobStatus.Done, job.Status);
        Assert.Equal(0, scan.Queue.AutoQueuedCount);
        Assert.Empty((await _app.Api.GetQueueAsync(null)).Items);
    });

    [Fact]
    public void Valuable_card_with_an_unsure_condition_asks_for_the_back_and_is_recognized_again() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var recognized = _app.Factory.Recognizer.Result;
        recognized.IsFoil = true; // foil-trend € 5,73
        recognized.ConditionConfidence = 0.5;
        var scan = _app.CreateScan();
        var job = scan.Queue.Add(new PhotoFile("/cache/a.jpg", FakePhotos.Jpeg), 1, null);
        await scan.Queue.Idle;

        Assert.Equal(ScanJobStatus.NeedsBack, job.Status);
        Assert.Equal(1, scan.Queue.NeedsBackCount);
        Assert.Contains("€ 5,73", job.StatusText);
        Assert.Contains("achterkant", job.StatusText);
        Assert.Equal("1 achterkant nodig", scan.Queue.SummaryText);
        Assert.Empty((await _app.Api.GetQueueAsync(null)).Items);

        // Bewaard en na een herstart nog steeds "achterkant nodig".
        var restored = new ScanQueue(_app.Api, new StrongReferenceMessenger(), _app.ScanStore);
        restored.Restore();
        Assert.Equal(ScanJobStatus.NeedsBack, Assert.Single(restored.Jobs).Status);

        var calls = _app.Factory.Recognizer.Calls;
        recognized.ConditionConfidence = 0.9; // met de achterkant is Claude zeker
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Camera);
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.TakeBackAction);
        await scan.TakeBackPhotosCommand.ExecuteAsync(null);
        await scan.Queue.Idle;

        // Voor de camera opengaat zie je welke kaart je moet pakken (naam, set, prijs), met de keuze om over te slaan.
        var prompt = _app.Dialogs.CardPrompts.Single();
        Assert.Equal(job.Photo.LocalPath, prompt.PhotoPath);
        Assert.Contains("€", prompt.Details);
        Assert.Equal([ScanViewModel.TakeBackAction, ScanViewModel.SkipBackAction], _app.Dialogs.Choices.Last().Options);

        Assert.Equal(["camera"], _app.Photos.Calls); // alleen de ene achterkant
        Assert.NotNull(job.Back);
        Assert.Equal(calls + 1, _app.Factory.Recognizer.Calls);
        Assert.Equal(ScanJobStatus.Done, job.Status); // waardevol: niet automatisch, wel bekijken
        Assert.Equal(0, scan.Queue.NeedsBackCount);
        Assert.Equal("1 klaar om te bekijken", scan.Queue.SummaryText);
    });

    [Fact]
    public void A_card_that_asks_for_the_back_can_be_reviewed_without_it() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        _app.Factory.Recognizer.Result.IsFoil = true;
        var scan = _app.CreateScan();
        var job = scan.Queue.Add(new PhotoFile("/cache/a.jpg", FakePhotos.Jpeg), 1, null);
        await scan.Queue.Idle;
        Assert.Equal(ScanJobStatus.NeedsBack, job.Status); // geen conditie-zekerheid opgegeven = onzeker

        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.SkipBackAction);
        await scan.OpenJobCommand.ExecuteAsync(job);

        Assert.Equal([ScanViewModel.TakeBackAction, ScanViewModel.SkipBackAction, ScanViewModel.RemoveJobAction],
            _app.Dialogs.Choices.Last().Options);
        Assert.Equal(ScanJobStatus.Done, job.Status);
        Assert.Equal(AppTab.Result, _app.Navigation.Visited.Last());
        Assert.True(_app.Editor.HasCard);
    });

    [Fact]
    public void Result_page_can_add_a_back_photo_and_the_card_is_recognized_again() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        var job = scan.Queue.Add(Photo(), 1, null);
        await scan.Queue.Idle;
        await scan.OpenJobCommand.ExecuteAsync(job);
        Assert.True(_app.Editor.HasUnsavedScan);
        var calls = _app.Factory.Recognizer.Calls;

        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Camera);
        _app.Editor.AddBackPhotoCommand.Execute(null);
        await scan.PendingPhotoChange;
        await scan.Queue.Idle;

        Assert.NotNull(job.Back);
        Assert.Equal(calls + 1, _app.Factory.Recognizer.Calls);
        Assert.Equal(ScanJobStatus.Done, job.Status);
        Assert.False(_app.Editor.HasCard); // terug naar de scanlijst, het nieuwe resultaat staat daar klaar
        Assert.Equal(AppTab.Scan, _app.Navigation.Visited.Last());
    });

    [Fact]
    public void Result_page_can_retake_the_front_photo() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        var job = scan.Queue.Add(Photo(), 1, null);
        await scan.Queue.Idle;
        await scan.OpenJobCommand.ExecuteAsync(job);
        var oldPhoto = job.Photo;
        var calls = _app.Factory.Recognizer.Calls;

        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Camera);
        _app.Editor.RetakePhotoCommand.Execute(null);
        await scan.PendingPhotoChange;
        await scan.Queue.Idle;

        Assert.NotSame(oldPhoto, job.Photo);
        Assert.Null(job.Back);
        Assert.Equal(calls + 1, _app.Factory.Recognizer.Calls);
        Assert.Equal(ScanJobStatus.Done, job.Status);
    });

    [Fact]
    public void Cancelling_the_camera_from_the_result_page_keeps_the_result() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        var job = scan.Queue.Add(Photo(), 1, null);
        await scan.Queue.Idle;
        await scan.OpenJobCommand.ExecuteAsync(job);
        var calls = _app.Factory.Recognizer.Calls;

        _app.Dialogs.ChooseAnswers.Enqueue(null!); // camera/galerij-keuze geannuleerd
        _app.Editor.AddBackPhotoCommand.Execute(null);
        await scan.PendingPhotoChange;

        Assert.Null(job.Back);
        Assert.Equal(calls, _app.Factory.Recognizer.Calls);
        Assert.True(_app.Editor.HasUnsavedScan);
    });

    [Fact]
    public void Failed_recognition_stays_in_the_scan_queue_and_can_be_retried() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        _app.Factory.Recognizer.Fail = true;
        var scan = _app.CreateScan();
        var job = scan.Queue.Add(new PhotoFile("/cache/a.jpg", FakePhotos.Jpeg), 1, null);
        await scan.Queue.Idle;

        Assert.Equal(ScanJobStatus.Failed, job.Status);
        Assert.Contains("De kaart kon niet worden herkend", job.Error);
        Assert.Equal("1 mislukt", scan.Queue.SummaryText);
        Assert.Empty(_app.Dialogs.Alerts); // geen popup midden in het scannen

        _app.Factory.Recognizer.Fail = false;
        await scan.OpenJobCommand.ExecuteAsync(job); // tikken = opnieuw proberen
        await scan.Queue.Idle;
        Assert.Equal(ScanJobStatus.Done, job.Status);
        Assert.Null(job.Error);
    });

    // ---- Scanwachtrij terwijl de camera openstaat (app op de achtergrond) ----

    /// <summary>
    /// De echte API, maar met een netwerkfout (zoals de client die maakt van een HttpRequestException) bij de aanroepen
    /// waarvoor <paramref name="fail"/> true geeft. De fout komt pas na een Task.Yield, zoals bij een echte HTTP-aanroep.
    /// </summary>
    private ICardScannerApi FlakyApi(Func<int, bool> fail, Func<ApiException>? error = null)
    {
        error ??= () => new ApiException("De server is niet bereikbaar.", inner: new HttpRequestException("network down"));
        var calls = 0;
        var api = Substitute.For<ICardScannerApi>();
        api.ScanAsync(default!, default, default, default).ReturnsForAnyArgs(async ci =>
        {
            await Task.Yield();
            if (fail(++calls))
            {
                throw error();
            }

            return await _app.Api.ScanAsync(ci.ArgAt<byte[]>(0), ci.ArgAt<byte[]?>(1), ci.ArgAt<Game?>(2));
        });
        return api;
    }

    private static PhotoFile Photo(string name = "a") => new($"/cache/{name}.jpg", FakePhotos.Jpeg);

    [Fact]
    public void Connection_error_while_in_the_background_is_retried_automatically_after_resuming() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var work = new FakeBackgroundWork();
        var queue = new ScanQueue(FlakyApi(call => call == 1), _app.Messenger, new FakeScanQueueStore(), work);

        queue.EnterBackground(); // camera open
        var job = queue.Add(Photo(), 2, null);
        var second = queue.Add(Photo("b"), 1, null);
        await queue.Idle;

        // Niet Mislukt: terug naar Wachten tot de app weer actief is; de volgende foto ging wel gewoon door.
        Assert.Equal(ScanJobStatus.Waiting, job.Status);
        Assert.Equal(1, job.ConnectionRetries);
        Assert.Null(job.Error);
        Assert.Contains("opnieuw geprobeerd", job.StatusText);
        Assert.Equal(ScanJobStatus.Done, second.Status);
        Assert.Equal(0, queue.FailedCount);
        Assert.Equal(0, work.Updates.Last()); // niets dat nu kan lopen: de foreground service stopt
        var calls = _app.Factory.Recognizer.Calls;

        queue.ReturnToForeground();
        await queue.Idle;

        Assert.Equal(ScanJobStatus.Done, job.Status);
        Assert.Equal("Lightning Bolt", job.Title);
        Assert.Equal(calls + 1, _app.Factory.Recognizer.Calls);
        // 1 foto, 2 erbij, 1 uitgesteld, de tweede klaar; na hervatten weer 1 en dan klaar.
        Assert.Equal([1, 2, 1, 0, 1, 0], work.Updates);
    });

    [Fact]
    public void Timeout_in_the_background_is_not_retried_automatically() => UiThread.Run(async () =>
    {
        // Bij een time-out is de server waarschijnlijk nog met Claude bezig: niet nog eens dezelfde foto sturen.
        var queue = new ScanQueue(
            FlakyApi(_ => true, () => new ApiException("De server gaf binnen 180 seconden geen antwoord.", inner: new TaskCanceledException())),
            _app.Messenger, new FakeScanQueueStore());

        queue.EnterBackground();
        var job = queue.Add(Photo(), 1, null);
        await queue.Idle;

        Assert.Equal(ScanJobStatus.Failed, job.Status);
        Assert.Equal(0, job.ConnectionRetries);
    });

    [Fact]
    public void Connection_error_after_going_to_the_background_mid_recognition_is_retried_at_most_max_times() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var queue = new ScanQueue(FlakyApi(_ => true), _app.Messenger, new FakeScanQueueStore()) { Delay = _ => new TaskCompletionSource().Task };

        // De herkenning start op de voorgrond; de camera gaat open voordat de server antwoordt.
        var job = queue.Add(Photo(), 1, null);
        for (var attempt = 1; attempt <= ScanQueue.MaxConnectionRetries; attempt++)
        {
            queue.EnterBackground();
            await queue.Idle;
            Assert.Equal(ScanJobStatus.Waiting, job.Status);
            Assert.Equal(attempt, job.ConnectionRetries);

            queue.ReturnToForeground(); // start de volgende poging meteen
            Assert.Equal(ScanJobStatus.Recognizing, job.Status);
        }

        queue.EnterBackground();
        await queue.Idle;

        Assert.Equal(ScanJobStatus.Failed, job.Status);
        Assert.Equal("De server is niet bereikbaar.", job.Error);
        Assert.Equal(1, queue.FailedCount);

        // Handmatig opnieuw proberen begint weer bij nul.
        queue.ReturnToForeground();
        queue.Retry(job);
        Assert.Equal(0, job.ConnectionRetries);
        await queue.Idle;
        Assert.Equal(ScanJobStatus.Waiting, job.Status); // op de voorgrond: wachten op de server, niet Mislukt
        Assert.True(queue.IsWaitingForServer);
    });

    [Fact]
    public void Server_unreachable_in_the_foreground_keeps_all_photos_waiting_and_retries_later() => UiThread.Run(async () =>
    {
        // Server even weg (herstart): niet alle wachtende foto's in één keer Mislukt, maar wachten en opnieuw proberen.
        await _app.Factory.LoadCatalogAsync();
        var down = true;
        var retry = new TaskCompletionSource();
        var queue = new ScanQueue(FlakyApi(_ => down), _app.Messenger, new FakeScanQueueStore()) { Delay = _ => retry.Task };
        var jobs = Enumerable.Range(1, 3).Select(i => queue.Add(Photo($"p{i}"), 1, null)).ToList();
        await queue.Idle;

        Assert.All(jobs, j => Assert.Equal(ScanJobStatus.Waiting, j.Status));
        Assert.Equal(0, queue.FailedCount);
        Assert.True(queue.IsWaitingForServer);
        Assert.Contains("server niet bereikbaar", queue.SummaryText);

        down = false;
        retry.SetResult(); // de 30 seconden zijn om
        await Task.Yield();
        await queue.Idle;

        Assert.All(jobs, j => Assert.Equal(ScanJobStatus.Done, j.Status));
        Assert.False(queue.IsWaitingForServer);
    });

    [Fact]
    public void Server_still_starting_up_gives_no_failures() => UiThread.Run(async () =>
    {
        // Catalogus nog niet geladen: de server antwoordt 503 en herkent niets; de foto blijft wachten.
        var queue = new ScanQueue(_app.Api, _app.Messenger, new FakeScanQueueStore()) { Delay = _ => new TaskCompletionSource().Task };
        var job = queue.Add(Photo(), 1, null);
        await queue.Idle;

        Assert.Equal(ScanJobStatus.Waiting, job.Status);
        Assert.True(queue.IsWaitingForServer);
        Assert.Equal(0, _app.Factory.Recognizer.Calls);
    });

    [Fact]
    public void Real_server_error_in_the_background_stays_failed_after_resuming() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        _app.Factory.Recognizer.Fail = true;
        var queue = _app.ScanQueue;

        queue.EnterBackground();
        var job = queue.Add(Photo(), 1, null);
        await queue.Idle;
        var calls = _app.Factory.Recognizer.Calls;

        queue.ReturnToForeground();
        await queue.Idle;

        Assert.Equal(ScanJobStatus.Failed, job.Status);
        Assert.Contains("De kaart kon niet worden herkend", job.Error);
        Assert.Equal(0, job.ConnectionRetries);
        Assert.Equal(calls, _app.Factory.Recognizer.Calls); // geen automatische nieuwe poging
    });

    [Theory]
    [InlineData(1, "CardScanner herkent 1 kaart")]
    [InlineData(3, "CardScanner herkent 3 kaarten")]
    public void Foreground_service_notification_counts_the_cards(int pending, string expected) =>
        Assert.Equal(expected, Formatting.RecognizingNotice(pending));

    [Fact]
    public void Removing_a_recognized_photo_asks_first_and_can_recognize_it_again() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        var job = scan.Queue.Add(new PhotoFile("/cache/a.jpg", FakePhotos.Jpeg), 1, null);
        await scan.Queue.Idle;
        var firstScan = job.Result!.ScanId;
        var calls = _app.Factory.Recognizer.Calls;

        await scan.RemoveJobCommand.ExecuteAsync(job); // annuleren
        Assert.Single(scan.Queue.Jobs);
        Assert.Equal([ScanViewModel.RecognizeAgainAction, ScanViewModel.ChangeQuantityAction, ScanViewModel.RemoveJobAction], _app.Dialogs.Choices.Last().Options);

        // Opnieuw herkennen: dezelfde foto, een nieuw resultaat.
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.RecognizeAgainAction);
        await scan.RemoveJobCommand.ExecuteAsync(job);
        Assert.NotEqual(ScanJobStatus.Done, job.Status);
        await scan.Queue.Idle;
        Assert.Equal(ScanJobStatus.Done, job.Status);
        Assert.Equal(calls + 1, _app.Factory.Recognizer.Calls);
        Assert.NotEqual(firstScan, job.Result!.ScanId);
        Assert.Single(scan.Queue.Jobs);

        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.RemoveJobAction);
        await scan.RemoveJobCommand.ExecuteAsync(job);
        Assert.Empty(scan.Queue.Jobs);
    });

    [Fact]
    public void Single_scan_and_scan_queue_results_do_not_silently_replace_each_other() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        var job = scan.Queue.Add(new PhotoFile("/cache/a.jpg", FakePhotos.Jpeg), 4, null);
        await scan.Queue.Idle;

        // Losse scan staat open; een resultaat uit de scanwachtrij openen vraagt eerst en maakt het Scan-scherm leeg.
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        await scan.PickFrontCommand.ExecuteAsync(null);
        await scan.RecognizeCommand.ExecuteAsync(null);
        Assert.Equal("1", _app.Editor.QuantityText);
        await scan.OpenJobCommand.ExecuteAsync(job);
        Assert.Contains("nog een kaart open", _app.Dialogs.Confirms.Last());
        Assert.Equal("4", _app.Editor.QuantityText);
        Assert.False(scan.HasFront);

        // Nu staat het wachtrij-resultaat open: Herkennen vraagt eerst, en weigeren laat het staan.
        _app.Editor.PriceText = "3,00";
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        await scan.PickFrontCommand.ExecuteAsync(null);
        _app.Dialogs.ConfirmAnswer = false;
        var calls = _app.Factory.Recognizer.Calls;
        await scan.RecognizeCommand.ExecuteAsync(null);

        Assert.Contains("kaart uit de scanwachtrij open", _app.Dialogs.Confirms.Last());
        Assert.Equal(calls, _app.Factory.Recognizer.Calls);
        Assert.Equal("3,00", _app.Editor.PriceText);
        Assert.Equal("4", _app.Editor.QuantityText);
    });
    [Fact]
    public async Task Saving_a_scan_queue_result_does_not_clear_the_single_scan_form()
    {
        var scan = await ScanBoltAsync();
        await _app.Editor.SaveCommand.ExecuteAsync(null);
        Assert.False(scan.HasFront);

        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        await scan.PickFrontCommand.ExecuteAsync(null);
        _app.Messenger.Send(new ScannedCardQueuedMessage(Guid.NewGuid())); // een andere scan opgeslagen

        Assert.True(scan.HasFront);
    }

    // ---- Scanlijst: één kaart met achterkant en aantal (Aantal-veld) in de scanwachtrij ----

    private async Task AddPhotoToBatchAsync(ScanViewModel scan, string quantity, bool withBack = false)
    {
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Camera);
        await scan.PickFrontCommand.ExecuteAsync(null);
        if (withBack)
        {
            _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
            await scan.PickBackCommand.ExecuteAsync(null);
        }

        scan.QuantityText = quantity;
        await scan.AddToBatchCommand.ExecuteAsync(null);
    }

    [Fact]
    public void Add_to_scan_list_takes_photo_and_quantity_without_waiting_and_recognizes_in_the_background() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        Assert.False(scan.AddToBatchCommand.CanExecute(null));
        Assert.False(scan.Queue.HasJobs);
        var callsBefore = _app.Factory.Recognizer.Calls;

        await AddPhotoToBatchAsync(scan, "3", withBack: true);
        // Meteen klaar voor de volgende kaart: geen foto's meer, aantal terug op 1, niet naar Resultaat.
        Assert.False(scan.HasFront);
        Assert.False(scan.HasBack);
        Assert.Equal("1", scan.QuantityText);
        await AddPhotoToBatchAsync(scan, "1");
        Assert.Empty(_app.Navigation.Visited);

        await scan.Queue.Idle;

        var jobs = scan.Queue.Jobs;
        Assert.Equal(2, jobs.Count);
        Assert.All(jobs, j => Assert.Equal(ScanJobStatus.Done, j.Status));
        Assert.Equal(callsBefore + 2, _app.Factory.Recognizer.Calls);
        Assert.Equal("2 klaar om te bekijken", scan.Queue.SummaryText);
        var first = jobs[0];
        Assert.Equal("/appdata/scanqueue/2.jpg", first.Back?.LocalPath); // achterkant gaat mee naar Claude
        Assert.Null(jobs[1].Back);
        Assert.Equal("Lightning Bolt", first.Title);
        Assert.StartsWith("Magic 2010 (M10) #146", first.Subtitle);
        Assert.Equal("3×", first.QuantityText);
        Assert.Equal("Klaar: tik om te bekijken", first.StatusText);

        // Later bekijken: het resultaat opent met het aantal van de foto.
        await scan.OpenJobCommand.ExecuteAsync(first);
        Assert.Equal([AppTab.Result], _app.Navigation.Visited);
        Assert.Equal("Lightning Bolt", _app.Editor.Name);
        Assert.Equal("3", _app.Editor.QuantityText);
        Assert.Equal("/appdata/scanqueue/1.jpg", _app.Editor.OwnPhoto);

        // Een half gemaakte volgende scan blijft staan als een kaart uit de scanwachtrij in de wachtrij gaat.
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.Gallery);
        await scan.PickFrontCommand.ExecuteAsync(null);
        scan.QuantityText = "4";
        await _app.Editor.SaveCommand.ExecuteAsync(null);

        Assert.DoesNotContain(first, scan.Queue.Jobs);
        Assert.Single(scan.Queue.Jobs);
        Assert.True(scan.HasFront);
        Assert.Equal("4", scan.QuantityText);
        Assert.Equal("1 klaar om te bekijken", scan.Queue.SummaryText);
        Assert.Equal(3, Assert.Single((await _app.Api.GetQueueAsync(null)).Items).Quantity);
    });

    [Fact]
    public void Add_to_scan_list_rejects_an_invalid_quantity_and_keeps_the_photo() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();

        await AddPhotoToBatchAsync(scan, "0");

        Assert.Empty(scan.Queue.Jobs);
        Assert.True(scan.HasFront);
        Assert.Equal("Vul een aantal in van 1 tot en met 999.", _app.Dialogs.Alerts.Single().Message);
    });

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

    // ---- Scanwachtrij bewaren op het toestel ----

    [Fact]
    public void Scan_queue_survives_a_new_instance_with_the_same_store() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var queue = _app.ScanQueue;
        queue.Add(new PhotoFile("/cache/a.jpg", FakePhotos.Jpeg), new PhotoFile("/cache/b.jpg", FakePhotos.Jpeg), 3, Game.Magic);
        queue.Add(new PhotoFile("/cache/c.jpg", FakePhotos.Jpeg), 2, null);
        await queue.Idle;
        var callsBefore = _app.Factory.Recognizer.Calls;

        // "App opnieuw gestart": een nieuwe scanwachtrij met dezelfde opslag.
        var restarted = new ScanQueue(_app.Api, new StrongReferenceMessenger(), _app.ScanStore);
        restarted.Restore();
        await restarted.Idle;

        Assert.Equal([1, 2], restarted.Jobs.Select(j => j.Number));
        Assert.Equal([3, 2], restarted.Jobs.Select(j => j.Quantity));
        Assert.Equal([Game.Magic, null], restarted.Jobs.Select(j => j.GameHint));
        Assert.All(restarted.Jobs, j => Assert.Equal(ScanJobStatus.Done, j.Status));
        Assert.Equal(queue.Jobs.Select(j => j.Result!.ScanId), restarted.Jobs.Select(j => j.Result!.ScanId));
        Assert.Equal("Lightning Bolt", restarted.Jobs[0].Title);
        Assert.Equal(FakePhotos.Jpeg, restarted.Jobs[0].Photo.Jpeg);
        Assert.Equal(FakePhotos.Jpeg, restarted.Jobs[0].Back?.Jpeg);
        Assert.Equal("/appdata/scanqueue/2.jpg", restarted.Jobs[0].Back?.LocalPath);
        Assert.Null(restarted.Jobs[1].Back);
        Assert.StartsWith("/appdata/", restarted.Jobs[0].Thumbnail);
        Assert.Equal("2 klaar om te bekijken", restarted.SummaryText);
        Assert.Equal(3, restarted.NextNumber);
        Assert.Equal(callsBefore, _app.Factory.Recognizer.Calls); // herkende foto's niet opnieuw naar Claude
    });

    [Fact]
    public void A_job_that_was_recognizing_is_waiting_again_after_loading_and_gets_recognized() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var store = _app.ScanStore;
        var photo = store.SavePhoto(FakePhotos.Jpeg);
        // De app stopte terwijl Claude met deze foto bezig was.
        store.Save([new StoredScanJob(7, 4, null, photo, null, nameof(ScanJobStatus.Recognizing), null, null)]);
        var callsBefore = _app.Factory.Recognizer.Calls;

        var queue = new ScanQueue(_app.Api, new StrongReferenceMessenger(), store);
        queue.Restore();
        await queue.Idle;

        var job = Assert.Single(queue.Jobs);
        Assert.Equal(7, job.Number);
        Assert.Equal(4, job.Quantity);
        Assert.Equal(8, queue.NextNumber);
        Assert.Equal(ScanJobStatus.Done, job.Status);
        Assert.Equal("Lightning Bolt", job.Title);
        Assert.Equal(callsBefore + 1, _app.Factory.Recognizer.Calls);
        var saved = Assert.Single(store.Jobs);
        Assert.Equal(nameof(ScanJobStatus.Done), saved.Status);
        Assert.Equal(job.Result!.ScanId, saved.Result?.ScanId);
    });

    [Fact]
    public void Restoring_resets_recognizing_to_waiting_before_processing() => UiThread.Run(async () =>
    {
        var store = _app.ScanStore;
        store.Save(
        [
            new StoredScanJob(1, 1, null, store.SavePhoto(FakePhotos.Jpeg), null, nameof(ScanJobStatus.Failed), null, "Kapot."),
            new StoredScanJob(2, 1, null, store.SavePhoto(FakePhotos.Jpeg), null, nameof(ScanJobStatus.Recognizing), null, null),
            new StoredScanJob(3, 1, null, "/appdata/scanqueue/weg.jpg", null, nameof(ScanJobStatus.Waiting), null, null),
        ]);
        var api = Substitute.For<ICardScannerApi>();
        api.ScanAsync(Arg.Any<byte[]>(), Arg.Any<byte[]?>(), Arg.Any<Game?>(), Arg.Any<CancellationToken>())
            .Returns(new TaskCompletionSource<ScanResult>().Task); // Claude blijft bezig

        var queue = new ScanQueue(api, new StrongReferenceMessenger(), store);
        queue.Restore();

        // Foto 3 is kwijt en valt weg; foto 2 is weer aan de beurt (de enige die wachtte), foto 1 blijft mislukt.
        Assert.Equal([1, 2], queue.Jobs.Select(j => j.Number));
        Assert.Equal(ScanJobStatus.Failed, queue.Jobs[0].Status);
        Assert.Contains("Kapot.", queue.Jobs[0].StatusText);
        Assert.Equal(ScanJobStatus.Recognizing, queue.Jobs[1].Status);
        await api.Received(1).ScanAsync(Arg.Any<byte[]>(), Arg.Any<byte[]?>(), Arg.Any<Game?>(), Arg.Any<CancellationToken>());
        Assert.Equal(2, store.Jobs.Count);
    });

    [Fact]
    public void A_saved_or_removed_job_disappears_from_the_store_with_its_photos() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var scan = _app.CreateScan();
        var store = _app.ScanStore;
        var saved = scan.Queue.Add(new PhotoFile("/cache/a.jpg", FakePhotos.Jpeg), new PhotoFile("/cache/b.jpg", FakePhotos.Jpeg), 1, null);
        var removed = scan.Queue.Add(new PhotoFile("/cache/c.jpg", FakePhotos.Jpeg), 1, null);
        await scan.Queue.Idle;
        Assert.Equal(2, store.Jobs.Count);
        Assert.Equal(3, store.Photos.Count);

        // Opgeslagen in de wachtrij op de server.
        await scan.OpenJobCommand.ExecuteAsync(saved);
        await _app.Editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal([removed.Number], store.Jobs.Select(j => j.Number));
        Assert.Equal([removed.Photo.LocalPath], store.Photos.Keys);

        // Weggehaald.
        _app.Dialogs.ChooseAnswers.Enqueue(ScanViewModel.RemoveJobAction);
        await scan.RemoveJobCommand.ExecuteAsync(removed);
        Assert.Empty(store.Jobs);
        Assert.Empty(store.Photos);

        var restarted = new ScanQueue(_app.Api, new StrongReferenceMessenger(), store);
        restarted.Restore();
        Assert.Empty(restarted.Jobs);
        Assert.False(restarted.HasJobs);
    });

    [Fact]
    public void File_store_keeps_the_scan_queue_in_json_and_cleans_up() => UiThread.Run(async () =>
    {
        await _app.Factory.LoadCatalogAsync();
        var dir = Path.Combine(Path.GetTempPath(), "cardscanner-scanqueue-" + Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new ScanQueue(_app.Api, new StrongReferenceMessenger(), new FileScanQueueStore(dir));
            var job = queue.Add(new PhotoFile("/cache/a.jpg", FakePhotos.Jpeg), 2, Game.Magic);
            await queue.Idle;
            var json = Path.Combine(dir, "scanqueue.json");
            Assert.True(File.Exists(json));
            Assert.StartsWith(Path.Combine(dir, "scanqueue"), job.Photo.LocalPath);
            Assert.Equal(FakePhotos.Jpeg, File.ReadAllBytes(job.Photo.LocalPath));

            var restarted = new ScanQueue(_app.Api, new StrongReferenceMessenger(), new FileScanQueueStore(dir));
            restarted.Restore();
            var loaded = Assert.Single(restarted.Jobs);
            Assert.Equal(ScanJobStatus.Done, loaded.Status);
            Assert.Equal("Lightning Bolt", loaded.Title);
            Assert.Equal(job.Subtitle, loaded.Subtitle);
            Assert.Equal(Game.Magic, loaded.GameHint);

            restarted.Remove(loaded);
            Assert.False(File.Exists(json));
            Assert.False(File.Exists(job.Photo.LocalPath));

            // Een kapot bestand laat de app niet vallen; een pad buiten de store wordt niet verwijderd.
            File.WriteAllText(json, "{ kapot");
            var store = new FileScanQueueStore(dir);
            Assert.Empty(store.Load());
            Assert.True(File.Exists(json + ".bad")); // opzij gezet, niet stil overschreven

            // Een losse foto zonder bewaarde scan wordt bij het laden opgeruimd.
            var orphan = store.SavePhoto(FakePhotos.Jpeg);
            Assert.Empty(store.Load());
            Assert.False(File.Exists(orphan));
            var outside = Path.Combine(dir, "buiten.jpg");
            File.WriteAllBytes(outside, FakePhotos.Jpeg);
            store.DeletePhoto(outside);
            Assert.True(File.Exists(outside));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    });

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

        Assert.Equal(["Alle", "In wachtrij", "Wordt geplaatst", "Geplaatst", "Mislukt", "Verkocht"], queue.Filters.Select(f => f.Label));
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

        // Geplaatst: niet bewerken of verwijderen, alleen als verkocht melden (hier geannuleerd).
        var choice = _app.Dialogs.Choices.Last();
        Assert.Equal("Lightning Bolt: Geplaatst", choice.Title);
        Assert.Equal([QueueViewModel.SoldAction], choice.Options);
        Assert.Equal(QueueStatus.Posted, (await _app.Api.GetQueueAsync(null)).Items[0].Status);
    }

    [Fact]
    public async Task Selling_elsewhere_takes_the_card_out_of_the_inventory()
    {
        await ScanBoltAsync();
        await _app.Editor.SaveCommand.ExecuteAsync(null);
        var queue = _app.CreateQueue();
        await queue.RefreshCommand.ExecuteAsync(null);

        _app.Dialogs.ChooseAnswers.Enqueue(QueueViewModel.SoldAction);
        await queue.OpenItemCommand.ExecuteAsync(queue.Items[0]);

        Assert.Equal("Lightning Bolt is elders verkocht en gaat uit de voorraad?", _app.Dialogs.Confirms.Last());
        Assert.Equal("Verkocht en uit de voorraad", _app.Dialogs.Toasts.Last());
        var row = Assert.Single(queue.Items);
        Assert.Equal(QueueStatus.Sold, row.Item.Status);
        Assert.StartsWith("Verkocht via Elders op ", row.StatusText);
        Assert.False(row.CanSell);
        Assert.StartsWith("0 kaarten", queue.TotalText);

        // Verkocht: tikken geeft alleen een melding.
        await queue.OpenItemCommand.ExecuteAsync(row);
        Assert.Contains("Alleen items die nog in de wachtrij staan", _app.Dialogs.Alerts.Last().Message);
    }

    [Fact]
    public async Task Selling_part_of_a_stack_asks_how_many()
    {
        await ScanBoltAsync();
        _app.Editor.QuantityText = "3";
        await _app.Editor.SaveCommand.ExecuteAsync(null);
        var queue = _app.CreateQueue();
        await queue.RefreshCommand.ExecuteAsync(null);

        _app.Dialogs.ChooseAnswers.Enqueue(QueueViewModel.SoldAction);
        _app.Dialogs.PromptAnswers.Enqueue("5");
        await queue.OpenItemCommand.ExecuteAsync(queue.Items[0]);
        Assert.Equal("Vul een aantal van 1 tot en met 3 in.", _app.Dialogs.Alerts.Last().Message);

        _app.Dialogs.ChooseAnswers.Enqueue(QueueViewModel.SoldAction);
        _app.Dialogs.PromptAnswers.Enqueue("2");
        await queue.OpenItemCommand.ExecuteAsync(queue.Items[0]);

        var row = Assert.Single(queue.Items);
        Assert.Equal(QueueStatus.Queued, row.Item.Status);
        Assert.Equal(1, row.Item.Quantity);
        Assert.Equal("Hoeveel van de 3 zijn verkocht?", _app.Dialogs.Prompts.Last().Message);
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
