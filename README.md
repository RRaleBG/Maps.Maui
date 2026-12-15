# ProMap Cargo Mobile

Standalone native .NET MAUI client for ProMap Cargo. The application uses MapLibre Native directly; it does **not** embed the web application and contains no WebView.

## Requirements

- .NET 10 SDK
- .NET MAUI workload
- Android SDK (API 23+; target SDK 36)
- JDK 21
- Access to a ProMap Cargo server for authenticated features

## Build

On Windows with .NET 10 and the MAUI workload installed:

```powershell
dotnet workload install maui-android
dotnet restore Maps.Maui.slnx
dotnet build Maps.Maui/Maps.Maui.csproj -f net10.0-android -c Debug
```

GitHub Actions workflows are intentionally not used in this repository. Run the build locally with the commands above.

## Server configuration

The default API base URL is `https://promapcargo.rajcicrados.rs/`. It is prefilled on the sign-in screen and can be changed for another ProMap Cargo environment. The URL is saved locally on the device. Use HTTPS; do not use `localhost` on a physical phone.

The mobile client currently calls these server routes:

- Authentication: the mobile login and refresh endpoints
- Driver portal, profile, history, trips and dispatch actions: `api/driver/*`
- Business dashboard, trips and orders: `api/business/*`
- Chat: `api/chat/me`
- GPS telemetry: `api/navigation/gps`
- Truck routing and geocoding: `api/routing/route`, `api/geocode`
- Truck driving bans: `api/truck-bans`
- Offline routing bundle catalog/downloads: `api/offline-routing-bundles`
- Offline map catalog/downloads: the map package endpoints used by `OfflineMapService`

The signed-in account must have the corresponding server role and policy. A successful login alone does not grant access to every business or driver endpoint.

## Architecture

- **Map:** MapLibre Native MAUI 4.5.1, native map view, local style and native overlays.
- **Location:** MAUI native geolocation listener; Android foreground service for persistent trip tracking.
- **Navigation:** online truck-aware server routing first, installed native offline Contraction Hierarchies graph as fallback; native maneuver and speed-limit guidance, optional text-to-speech.
- **Offline map display:** separately managed PMTiles downloads and local style. Offline map tiles do not calculate routes.
- **Offline route calculation:** separate graph and place-index packages. A route is attempted only when one installed graph package covers both endpoints.
- **Driver operations:** portal, profile and document expiry, trip history, dispatch alerts, stop actions, proof-of-delivery photo capture, expenses and authenticated receipt viewing.
- **Dispatch operations:** create and assign transport orders, fleet/driver management, expense approval, user/role administration and driver conversations.
- **Compliance:** EES / Schengen 90-180 day reports for drivers and fleet, plus local-time truck driving-ban summaries. No RMPD or SENT module is included.
- **Resilience:** per-account queued expenses, stop actions and GPS telemetry; atomic queue persistence and local offline package manifests.
- **Live updates:** SignalR connection with automatic reconnect and private-message updates.
- **UI:** native MAUI XAML and C# pages; no WebView.

## Offline routing safety

The offline graph reports detected height, width, length and gross-weight violations after route calculation. The app surfaces these warnings, but the offline graph does not have live closures and does not guarantee that every current truck restriction is avoided. Treat offline routing as an aid, verify warnings and road signs, and prefer online server routing when available.

## Project layout

- `Maps.Maui/Views` — native pages
- `Maps.Maui/Services` — API, authentication, GPS, telemetry, SignalR, routing and offline services
- `Maps.Maui/Models` — API and local persistence models
- `Maps.Maui/OfflineRouting` — shared native offline graph/router implementation
- `Maps.Maui/Platforms/Android` — Android manifest, activity and location foreground service
- `Maps.Maui/Resources/Raw` — packaged MapLibre styles

## Validation status

GitHub Actions are intentionally disabled for this repository. The Android target must be built locally, then verified on a physical Android device. No successful build or device verification is claimed by this repository documentation.
