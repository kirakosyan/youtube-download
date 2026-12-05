using StreamNest.App.Services;

namespace StreamNest.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder().UseMauiApp<App>();
#if WINDOWS
        builder.Services.AddTransient<IAppSubscription, StoreSubscription>();
        builder.Services.AddSingleton<IFileActions, WindowsFiles>();
        builder.Services.AddSingleton<IStoreFeatures, WindowsStoreFeatures>();
#endif
        builder.Services.AddTransient<MainPage>();
        return builder.Build();
    }
}
