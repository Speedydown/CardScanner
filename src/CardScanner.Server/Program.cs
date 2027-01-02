using CardScanner.Server.Agent;
using CardScanner.Core;
using CardScanner.Server.CardTrader;
using CardScanner.Server.Catalog;
using CardScanner.Server.Configuration;
using CardScanner.Server.Conversations;
using CardScanner.Server.Data;
using CardScanner.Server.Ebay;
using CardScanner.Server.Health;
using CardScanner.Server.Listings;
using CardScanner.Server.Network;
using CardScanner.Server.Pricing;
using CardScanner.Server.Queue;
using CardScanner.Server.Recognition;
using CardScanner.Server.Sales;
using CardScanner.Server.Scanning;
using Serilog;

// Als Windows-service is de werkmap System32: zet de content root op de map van de exe.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Host.UseWindowsService(o => o.ServiceName = "CardScanner");

builder.Configuration.AddCardScannerSecrets();
builder.Logging.AddCardScannerFileLog(builder.Configuration);

builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.SectionName));
builder.Services.Configure<NetworkOptions>(builder.Configuration.GetSection(NetworkOptions.SectionName));
builder.Services.ConfigureHttpJsonOptions(o => CardScannerJson.Configure(o.SerializerOptions));
builder.Services.AddProblemDetails();
builder.Services.AddCardScannerDatabase(builder.Configuration);
builder.Services.AddCardCatalog(builder.Configuration);
builder.Services.AddCardRecognition(builder.Configuration);
builder.Services.AddSingleton<PhotoStore>();
builder.Services.AddScoped<ScanService>();
builder.Services.AddTransient<CandidatePicker>();
builder.Services.AddHttpClient(CandidatePicker.HttpClientName, http =>
{
    http.Timeout = TimeSpan.FromSeconds(15);
    // Scryfall wil een User-Agent en Accept-header.
    http.DefaultRequestHeaders.UserAgent.ParseAdd("CardScanner/1.0");
    http.DefaultRequestHeaders.Accept.ParseAdd("image/*");
});
builder.Services.AddScoped<QueueService>();
builder.Services.Configure<CardmarketMailOptions>(builder.Configuration.GetSection(CardmarketMailOptions.SectionName));
builder.Services.AddScoped<CardmarketSaleBooker>();
builder.Services.AddScoped<CardmarketOrderService>();
builder.Services.AddScoped<CardmarketStockImport>();
builder.Services.AddScoped<CardmarketTaskService>();
builder.Services.AddScoped<IInventoryListener>(sp => sp.GetRequiredService<CardmarketTaskService>());
builder.Services.AddSingleton<ICardmarketMailSource, ImapCardmarketMailSource>();
builder.Services.AddSingleton<CardmarketMailSync>();
builder.Services.AddHostedService<CardmarketMailWatcher>();
builder.Services.AddCardTrader(builder.Configuration);
builder.Services.AddEbay(builder.Configuration);

var app = builder.Build();

// Op de dev-pc wijst de connectionstring naar de echte database op server: daar niet automatisch migreren.
if (app.Configuration.GetValue("Database:MigrateOnStartup", defaultValue: true))
{
    app.Services.MigrateCardScannerDatabase();
}

app.UseExceptionHandler();

// Dan het netwerkfilter: verzoeken van buiten het LAN komen nergens anders.
app.UseMiddleware<LanFilterMiddleware>();
app.UseStatusCodePages();

app.MapHealthEndpoints();
app.MapCardCatalogEndpoints();
app.MapPriceEndpoints();
app.MapScanEndpoints();
app.MapQueueEndpoints();
app.MapCardmarketMailEndpoints();
app.MapCardmarketTaskEndpoints();
app.MapCardTraderEndpoints();
app.MapEbayEndpoints();
app.MapManualListingEndpoints();
app.MapConversationEndpoints();
app.MapAgentRunEndpoints();

app.Run();

public partial class Program;
