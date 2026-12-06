using StreamNest.App.Services;

namespace StreamNest.App;

public partial class SettingsPage : ContentPage
{
    private readonly IStoreFeatures store;
    private static readonly AppTheme[] ThemeValues = [AppTheme.Unspecified, AppTheme.Light, AppTheme.Dark];
    private bool refreshing;
    private bool busy;
    private static string T(string key) => Strings.Get(key);

    public SettingsPage(IStoreFeatures store)
    {
        this.store = store;
        InitializeComponent();
        Languages.ItemsSource = Strings.Names;
        RefreshLabels();
    }

    private void RefreshLabels()
    {
        refreshing = true;
        Languages.SelectedIndex = Array.IndexOf(Strings.Codes, Strings.Culture.Name);
        Themes.ItemsSource = new[] { T("SystemTheme"), T("LightTheme"), T("DarkTheme") };
        Themes.SelectedIndex = Array.IndexOf(ThemeValues, App.SavedTheme);
        var red = ((App)Application.Current!).SelectedColorTheme == ColorTheme.GlossyRed;
        GreenChoice.IsChecked = !red;
        RedChoice.IsChecked = red;
        SetCardOutlines(red);
        VersionInfo.Text = string.Format(Strings.Culture, T("VersionInfo"), AppInfo.Current.VersionString);
        UpdateMessage.IsVisible = false;
        refreshing = false;
    }

    private void GreenTapped(object? sender, TappedEventArgs e) => GreenChoice.IsChecked = true;
    private void RedTapped(object? sender, TappedEventArgs e) => RedChoice.IsChecked = true;

    private void ColorChanged(object? sender, CheckedChangedEventArgs e)
    {
        if (refreshing || !e.Value) return;
        var red = sender == RedChoice;
        ((App)Application.Current!).SetColorTheme(red ? ColorTheme.GlossyRed : ColorTheme.Green);
        SetCardOutlines(red);
    }

    private void SetCardOutlines(bool red)
    {
        GreenCard.SetDynamicResource(Border.StrokeProperty, red ? "OutlineBrush" : "AccentOutlineBrush");
        RedCard.SetDynamicResource(Border.StrokeProperty, red ? "AccentOutlineBrush" : "OutlineBrush");
    }

    private void ThemeChanged(object? sender, EventArgs e)
    {
        if (!refreshing && Themes.SelectedIndex >= 0) App.SetTheme(ThemeValues[Themes.SelectedIndex]);
    }

    private void LanguageChanged(object? sender, EventArgs e)
    {
        if (refreshing || Languages.SelectedIndex < 0) return;
        var code = Strings.Codes[Languages.SelectedIndex];
        Preferences.Default.Set("ui-language", code);
        Strings.Apply(code);
        RefreshLabels();
    }

    private async void CloseClicked(object? sender, EventArgs e)
    {
        if (!busy) await Navigation.PopModalAsync();
    }

    protected override bool OnBackButtonPressed() => busy || base.OnBackButtonPressed();

    private void SetBusy(bool value)
    {
        busy = value;
        Options.IsEnabled = Done.IsEnabled = !value;
    }

    private void Status(string key)
    {
        UpdateMessage.Text = T(key);
        UpdateMessage.IsVisible = true;
        SemanticScreenReader.Default.Announce(UpdateMessage.Text);
    }

    private async void UpdateClicked(object? sender, EventArgs e)
    {
        if (busy) return;
        SetBusy(true);
        try
        {
            Status("CheckingUpdates");
            var result = await store.CheckAsync(Window!);
            if (result != UpdateStatus.Available)
            {
                Status(result switch { UpdateStatus.Current => "UpToDate", UpdateStatus.OtherInstance => "OtherWindow", _ => "UpdateUnavailable" });
                return;
            }
            UpdateMessage.IsVisible = false;
            if (!await DisplayAlertAsync(T("UpdateAvailable"), T("UpdatePrompt"), T("CloseForUpdate"), T("Cancel"))) return;
            // Opening the listing does not install anything. The Store owns installation after we exit.
            var handoff = await store.OpenUpdatePageAsync();
            if (handoff == UpdatePageResult.Opened) Application.Current!.Quit();
            else Status(handoff == UpdatePageResult.OtherInstance ? "OtherWindow" : "UpdateUnavailable");
        }
        catch (Exception) { Status("UpdateUnavailable"); }
        finally { SetBusy(false); }
    }

    private async void FeedbackClicked(object? sender, EventArgs e)
    {
        if (busy) return;
        SetBusy(true);
        try
        {
            var action = await DisplayActionSheetAsync(T("Feedback"), T("Cancel"), null, T("RateApp"), T("FeedbackGitHub"));
            if (action == T("RateApp")) await RateAsync(this, store);
            if (action == T("FeedbackGitHub") && !await Launcher.Default.OpenAsync(new Uri("https://github.com/kirakosyan/youtube-download/issues/new")))
                Status("OpenError");
        }
        catch (Exception) { Status("OpenError"); }
        finally { SetBusy(false); }
    }

    internal static async Task RateAsync(Page page, IStoreFeatures store)
    {
        bool opened;
        try { opened = await store.RateAsync(page.Window!); }
        catch (Exception) { opened = false; }
        if (!opened) await page.DisplayAlertAsync(T("RateApp"), T("ReviewUnavailable"), T("Done"));
    }
}
