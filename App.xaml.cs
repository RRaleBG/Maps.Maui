using System.Reflection;

namespace Maps.Maui
{
    public partial class App : Application
    {
        public App()
        {
            InitializeComponent();
            UserAppTheme = PlatformAppTheme;
        }

        public static string MauiVersion
        {
            get
            {
                return field ??= GetVersion();

                static string GetVersion()
                {
                    var version = typeof(MauiApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
                    var buildConfig =
#if DEBUG
                    "Debug";
#elif RELEASE
                    "Release";
#else
                    "Custom";
#endif
                    return $".NET MAUI ver. {version[..version.IndexOf('+')]} ({buildConfig})";
                }
            }
        }
    }
}
