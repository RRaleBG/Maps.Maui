using Microsoft.Maui.Devices;
using Microsoft.Maui.Storage;
namespace Maps.Maui.Services;

public sealed class MobileServerEndpointService
{
    private const string Key = "promap_mobile_api_base_url_v1";

    public string DefaultBaseUrl => DeviceInfo.Platform == DevicePlatform.Android
        ? DeviceInfo.DeviceType == DeviceType.Virtual ? "http://10.0.2.2:8090/" : "http://localhost:8090/"
        : "http://localhost:8090/";

    public string BaseUrl
    {
        get
        {
            var value = Preferences.Default.Get(Key, DefaultBaseUrl);
            return Normalize(value);
        }
        set => Preferences.Default.Set(Key, Normalize(value));
    }

    public Uri CreateUri(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Uri.TryCreate(path, UriKind.Absolute, out var absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
            return absolute;
        return new Uri(new Uri(BaseUrl), path.TrimStart('/'));
    }

    public static string Normalize(string value)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
            throw new ArgumentException("Unesite validnu HTTP ili HTTPS adresu servera.");

        return uri.AbsoluteUri.EndsWith('/') ? uri.AbsoluteUri : uri.AbsoluteUri + "/";
    }
}
