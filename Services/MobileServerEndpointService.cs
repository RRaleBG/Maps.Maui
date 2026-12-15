using Microsoft.Maui.Storage;
namespace Maps.Maui.Services;

public sealed class MobileServerEndpointService
{
    private const string Key = "promap_mobile_api_base_url_v1";

    public string DefaultBaseUrl => "https://promapcargo.rajcicrados.rs/";

    public string BaseUrl
    {
        get
        {
            var value = Preferences.Default.Get(Key, DefaultBaseUrl);
            if (Uri.TryCreate(value, UriKind.Absolute, out var saved) &&
                (saved.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                 saved.Host.Equals("10.0.2.2", StringComparison.OrdinalIgnoreCase)))
            {
                value = DefaultBaseUrl;
                Preferences.Default.Set(Key, value);
            }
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
