using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using MapLibreNative.Maui.Handlers;
using SkiaSharp.Views.Maui.Controls.Hosting;

namespace Maps.Maui
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder.UseMauiApp<App, MainWindow, MainPage>()
                   .UseSkiaSharp()   
                   .ConfigureMauiHandlers(handlers =>
                   {
                       handlers.AddHandler(typeof(MapLibreMap), typeof(MapLibreMapHandler));
                   })
                   .ConfigureFonts(fonts =>
                   {
                       fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                       fonts.AddFont("OpenSans-SemiBold.ttf", "OpenSansSemiBold");
                   });

#if DEBUG
            builder.Logging.AddDebug();
#endif

#if WINDOWS
            // Launch the app window maximized on Windows
            builder.ConfigureLifecycleEvents(events =>
            {
                events.AddWindows(app =>
                {
                    app.OnWindowCreated(window =>
                    {
                        window.ExtendsContentIntoTitleBar = false;

                        if (window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
                        {
                            //presenter.SetBorderAndTitleBar(false, false);
                            presenter.Maximize();
                        }
                    });
                });
            });
#endif

            return builder.Build();
        }
    }
}
