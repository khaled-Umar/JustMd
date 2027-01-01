namespace JustMd.Mobile;

/// <summary>Builds the MAUI app and registers the one <see cref="ViewerHost"/> of the process.</summary>
public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        MauiAppBuilder builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.ConfigureMauiHandlers(handlers => handlers.AddHandler<HybridWebView, ViewerWebViewHandler>());
        builder.Services.AddSingleton<ViewerHost>();
        return builder.Build();
    }
}
