using Android.App;
using global::Android.Content;
using Android.OS;

namespace Maps.Maui.Platforms.Android;

[Service(Name = "rs.promapcargo.mobile.native.LocationForegroundService",
    Exported = false, ForegroundServiceType = global::Android.Content.PM.ForegroundService.TypeLocation)]
public sealed class LocationForegroundService : Service
{
    private const string ChannelId = "promap-location-tracking";
    private const int NotificationId = 4102;

    public override void OnCreate()
    {
        base.OnCreate();
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
        {
            var channel = new NotificationChannel(ChannelId, "ProMap Cargo GPS", NotificationImportance.Low)
            { Description = "GPS lokacija vozila u aplikaciji." };
            (GetSystemService(NotificationService) as NotificationManager)?.CreateNotificationChannel(channel);
        }
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var builder = Build.VERSION.SdkInt >= BuildVersionCodes.O
            ? new Notification.Builder(this, ChannelId) : new Notification.Builder(this);
        var notification = builder.SetContentTitle("ProMap Cargo")
            .SetContentText("GPS praćenje vozila je uključeno.")
            .SetSmallIcon(Resource.Drawable.ic_stat_tracking).SetOngoing(true).Build();
        StartForeground(NotificationId, notification);
        return StartCommandResult.Sticky;
    }

    public override IBinder? OnBind(Intent? intent) => null;
}