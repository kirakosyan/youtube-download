using StreamNest.App.Services;

namespace StreamNest.App;

public partial class App : Application
{
    private readonly IServiceProvider services;

    public App(IServiceProvider services)
    {
        this.services = services;
        InitializeComponent();
        UserAppTheme = SavedTheme;
        Strings.Apply(Preferences.Default.Get("ui-language", ""));
    }

    internal static AppTheme SavedTheme => Preferences.Default.Get("theme", "system") switch
    {
        "light" => AppTheme.Light,
        "dark" => AppTheme.Dark,
        _ => AppTheme.Unspecified
    };

    internal static void SetTheme(AppTheme theme)
    {
        Preferences.Default.Set("theme", theme switch { AppTheme.Light => "light", AppTheme.Dark => "dark", _ => "system" });
        Current!.UserAppTheme = theme;
    }

    protected override Window CreateWindow(IActivationState? activationState)
        => new(services.GetRequiredService<MainPage>()) { Title = "StreamNest", Width = 1000, Height = 840, MinimumWidth = 570, MinimumHeight = 540 };
}
