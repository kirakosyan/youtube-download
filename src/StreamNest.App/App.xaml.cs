using StreamNest.App.Services;

namespace StreamNest.App;

public partial class App : Application
{
    private readonly IServiceProvider services;
    internal ColorTheme SelectedColorTheme { get; private set; }

    public App(IServiceProvider services)
    {
        this.services = services;
        InitializeComponent();
        SelectedColorTheme = Preferences.Default.Get("color-theme", "green") == "glossy-red" ? ColorTheme.GlossyRed : ColorTheme.Green;
        UserAppTheme = SavedTheme;
        ApplyPalette();
        RequestedThemeChanged += (_, _) => ApplyPalette();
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
        var app = (App)Current!;
        app.UserAppTheme = theme;
        app.ApplyPalette();
    }

    internal void SetColorTheme(ColorTheme theme)
    {
        if (SelectedColorTheme == theme) return;
        SelectedColorTheme = theme;
        Preferences.Default.Set("color-theme", theme == ColorTheme.GlossyRed ? "glossy-red" : "green");
        ApplyPalette();
    }

    private void ApplyPalette() => ColorPalette.Apply(Resources, SelectedColorTheme, RequestedTheme);

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var page = services.GetRequiredService<MainPage>();
        var window = new Window(page) { Title = "StreamNest", Width = 1000, Height = 840, MinimumWidth = 570, MinimumHeight = 540 };
        window.Activated += page.WindowActivated;
        return window;
    }
}
