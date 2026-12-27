using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.App;
using CardScanner.App.Services;

namespace CardScanner.App;

/// <summary>
/// Foreground service (type dataSync) die draait zolang de scanwachtrij foto's heeft die wachten of herkend worden. Zo
/// laat Android het proces en het netwerk met rust terwijl de camera openstaat bij Snel scannen. De service doet zelf
/// niets: het werk blijft in <see cref="ViewModels.ScanQueue"/>; hij houdt alleen de melding bij.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class ScanForegroundService : Service
{
    private const string ChannelId = "scanqueue";
    private const int NotificationId = 4201;
    // Alles hieronder draait op de main thread (ScanQueue en de service-callbacks), dus zonder locks.

    /// <summary>Het actuele aantal foto's dat wacht of herkend wordt (gezet door <see cref="AndroidBackgroundWork"/>).</summary>
    internal static int Pending { get; set; }

    /// <summary>StartForegroundService is aangeroepen, maar OnStartCommand nog niet.</summary>
    internal static bool IsStarting { get; set; }

    /// <summary>True tussen OnStartCommand en OnDestroy.</summary>
    internal static bool IsRunning { get; private set; }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        // Altijd eerst StartForeground: na StartForegroundService eist Android dat, ook als er intussen niets meer te doen is.
        var notification = BuildNotification(this, Math.Max(Pending, 1));
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            StartForeground(NotificationId, notification, ForegroundService.TypeDataSync);
        }
        else
        {
            StartForeground(NotificationId, notification);
        }

        IsStarting = false;
        IsRunning = true;
        if (Pending <= 0)
        {
            StopSelf(); // de wachtrij was al leeg voordat de service startte
        }

        return StartCommandResult.NotSticky; // na een crash is de wachtrij (in het geheugen) toch weg
    }

    // Android 15+: dataSync heeft een dagelijkse tijdslimiet; dan netjes stoppen in plaats van te crashen.
    public override void OnTimeout(int startId, ForegroundService fgsType) => StopSelf();

    public override void OnDestroy()
    {
        IsRunning = false;
        IsStarting = false;
        base.OnDestroy();
    }

    /// <summary>Werkt de tekst van de melding bij zonder de service opnieuw te starten.</summary>
    internal static void UpdateNotification(Context context, int pending) =>
        NotificationManagerCompat.From(context)!.Notify(NotificationId, BuildNotification(context, pending));

    private static Notification BuildNotification(Context context, int pending)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(26)
            && context.GetSystemService(NotificationService) is NotificationManager manager
            && manager.GetNotificationChannel(ChannelId) is null)
        {
            manager.CreateNotificationChannel(
                new NotificationChannel(ChannelId, "Scanwachtrij", NotificationImportance.Low)
                {
                    Description = "Zichtbaar terwijl Claude de gescande kaarten herkent",
                });
        }

        var open = context.PackageManager?.GetLaunchIntentForPackage(context.PackageName!);
        var builder = new NotificationCompat.Builder(context, ChannelId);
        builder.SetContentTitle(Formatting.RecognizingNotice(pending));
        builder.SetContentText("Je kunt gewoon doorscannen; de resultaten staan straks in de scanwachtrij.");
        builder.SetSmallIcon(Android.Resource.Drawable.StatNotifySync);
        builder.SetOngoing(true);
        builder.SetOnlyAlertOnce(true);
        builder.SetCategory(NotificationCompat.CategoryProgress);
        builder.SetForegroundServiceBehavior(NotificationCompat.ForegroundServiceImmediate);
        if (open is not null)
        {
            builder.SetContentIntent(PendingIntent.GetActivity(context, 0, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent));
        }

        return builder.Build()!;
    }
}

/// <summary>Start, werkt bij en stopt <see cref="ScanForegroundService"/> naar het aantal foto's in de scanwachtrij.</summary>
public sealed class AndroidBackgroundWork : IBackgroundWork
{
    public void Update(int pending)
    {
        ScanForegroundService.Pending = pending;
        var context = Platform.AppContext;
        var intent = new Intent(context, typeof(ScanForegroundService));
        try
        {
            if (ScanForegroundService.IsStarting)
            {
                // Nog niet gestart: OnStartCommand pakt het actuele aantal op (en stopt zelf bij 0). Nu StopService
                // aanroepen zou de app laten crashen ("did not then call Service.startForeground").
            }
            else if (ScanForegroundService.IsRunning)
            {
                if (pending <= 0)
                {
                    context.StopService(intent);
                }
                else
                {
                    ScanForegroundService.UpdateNotification(context, pending);
                }
            }
            else if (pending > 0)
            {
                ScanForegroundService.IsStarting = true;
                if (OperatingSystem.IsAndroidVersionAtLeast(26))
                {
                    context.StartForegroundService(intent);
                }
                else
                {
                    context.StartService(intent);
                }
            }
        }
        catch (Exception ex)
        {
            ScanForegroundService.IsStarting = false;
            // Bv. ForegroundServiceStartNotAllowedException als de app al op de achtergrond staat. De scanwachtrij werkt
            // dan gewoon door; een verbindingsfout wordt na hervatten opnieuw geprobeerd.
            Android.Util.Log.Warn("CardScanner", $"Foreground service niet gestart/bijgewerkt: {ex.Message}");
        }
    }
}
