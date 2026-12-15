using System.Collections.Generic;
using MapLibreNative.Maui.Handlers;
using Microsoft.Maui.Devices.Sensors;

namespace Maps.Maui.Views;

public partial class MainPage : ContentPage
{
    private bool _mapInitialized;

    public Location HomeLocation { get; } = new(44.8176, 20.4569);

    public Location DestinationLocation { get; } = new(44.8231, 20.4489);

    public List<Location> Route { get; } =
    [
        new(44.8176, 20.4569),
        new(44.8199, 20.4547),
        new(44.8218, 20.4512),
        new(44.8231, 20.4489)
    ];

    public List<Location> Area { get; } =
    [
        new(44.8204, 20.4535),
        new(44.8228, 20.4535),
        new(44.8228, 20.4501),
        new(44.8204, 20.4501)
    ];

    public MainPage()
    {
        InitializeComponent();
        HomePin.Location = HomeLocation;
        DestinationPin.Location = DestinationLocation;
        foreach (var location in Route)
        {
            RouteLine.Geopath.Add(location);
        }

        foreach (var location in Area)
        {
            DemoArea.Geopath.Add(location);
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (_mapInitialized)
        {
            return;
        }

        _mapInitialized = true;

        await LoadLocalStyleAsync();
        await EnableLocationAsync();
    }

    private async Task LoadLocalStyleAsync()
    {
        try
        {
            await using var stream = await FileSystem.OpenAppPackageFileAsync("map-style.json");
            using var reader = new StreamReader(stream);
            Map.StyleUrl = await reader.ReadToEndAsync();
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"MapLibre local style failed: {exception}");
        }
    }

    private async Task EnableLocationAsync()
    {
        var permission = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();

        if (permission != PermissionStatus.Granted)
        {
            permission = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
        }

        Map.MyLocationEnabled = permission == PermissionStatus.Granted;
    }
}
