using StreamNest.App.Services;

namespace StreamNest.App;

public partial class App : Application
{
    private readonly IServiceProvider services;

    public App(IServiceProvider services)
    {
        this.services = services;
        InitializeComponent();
        UserAppTheme = AppTheme.Light;
        Strings.Apply(Preferences.Default.Get("ui-language", ""));
    }

    protected override Window CreateWindow(IActivationState? activationState)
        => new(services.GetRequiredService<MainPage>()) { Title = "StreamNest", Width = 1000, Height = 840, MinimumWidth = 570, MinimumHeight = 540 };
}
