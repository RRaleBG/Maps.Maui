using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Devices.Sensors;
namespace Maps.Maui.Services;

/// <summary>One foreground native GPS listener shared by map and trip telemetry UI.</summary>
public sealed class NativeGpsService
{
    public event EventHandler<Location>? LocationChanged;
    public Location? LastLocation { get; private set; }
    public bool IsRunning { get; private set; }

    public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        var permission = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
        if (permission != PermissionStatus.Granted)
            permission = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
        if (permission != PermissionStatus.Granted) return false;

        try
        {
            var current = await Geolocation.Default.GetLocationAsync(
                new GeolocationRequest(GeolocationAccuracy.Best, TimeSpan.FromSeconds(10)), cancellationToken);
            if (current is not null) Publish(current);
            if (!IsRunning)
            {
                Geolocation.Default.LocationChanged += OnLocationChanged;
                Geolocation.Default.ListeningFailed += OnListeningFailed;
                IsRunning = await Geolocation.Default.StartListeningForegroundAsync(
                    new GeolocationListeningRequest(GeolocationAccuracy.Best, TimeSpan.FromSeconds(1)));
                if (!IsRunning)
                {
                    Geolocation.Default.LocationChanged -= OnLocationChanged;
                    Geolocation.Default.ListeningFailed -= OnListeningFailed;
                }
#if ANDROID
                if (IsRunning)
                {
                    if (OperatingSystem.IsAndroidVersionAtLeast(33))
                    {
                        var notificationPermission = await Permissions.CheckStatusAsync<Permissions.PostNotifications>();
                        if (notificationPermission != PermissionStatus.Granted)
                            await Permissions.RequestAsync<Permissions.PostNotifications>();
                    }
                    StartAndroidForegroundService();
                }
#endif
            }
            return IsRunning;
        }
        catch (FeatureNotEnabledException)
        {
            throw new InvalidOperationException("Uključite GPS/lokaciju na uređaju.");
        }
    }

    public void Stop()
    {
        Geolocation.Default.LocationChanged -= OnLocationChanged;
        Geolocation.Default.ListeningFailed -= OnListeningFailed;
        if (IsRunning)
        {
            try { Geolocation.Default.StopListeningForeground(); } catch (Exception) { }
        }
        IsRunning = false;
#if ANDROID
        StopAndroidForegroundService();
#endif
    }

#if ANDROID
    private static void StartAndroidForegroundService()
    {
        var context = Android.App.Application.Context;
        var intent = new Android.Content.Intent(context, typeof(Maps.Maui.Platforms.Android.LocationForegroundService));
        if (Android.OS.Build.VERSION.SdkInt >= Android.OS.BuildVersionCodes.O) context.StartForegroundService(intent);
        else context.StartService(intent);
    }

    private static void StopAndroidForegroundService()
    {
        var context = Android.App.Application.Context;
        context.StopService(new Android.Content.Intent(context, typeof(Maps.Maui.Platforms.Android.LocationForegroundService)));
    }
#endif

    private void OnLocationChanged(object? sender, GeolocationLocationChangedEventArgs e) => Publish(e.Location);

    private void OnListeningFailed(object? sender, GeolocationListeningFailedEventArgs e)
    {
        IsRunning = false;
        Geolocation.Default.LocationChanged -= OnLocationChanged;
        Geolocation.Default.ListeningFailed -= OnListeningFailed;
#if ANDROID
        StopAndroidForegroundService();
#endif
    }

    private void Publish(Location location)
    {
        LastLocation = location;
        LocationChanged?.Invoke(this, location);
    }
}
