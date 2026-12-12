using StreamNest.App.Services;

namespace StreamNest.App;

public partial class SettingsPage : ContentPage
{
    private readonly IStoreFeatures store;
    private static readonly AppTheme[] ThemeValues = [AppTheme.Unspecified, AppTheme.Light, AppTheme.Dark];
    private bool refreshing;
    private bool busy;
    private static string T(string key) => Strings.Get(key);

    private readonly IAppSubscription subscription;
    private readonly IFileActions files;
    private readonly FreeAllowance allowance;
    private readonly DownloadHistory history;
    internal SettingsPage(IStoreFeatures store, IAppSubscription subscription, IFileActions files,
        FreeAllowance allowance, DownloadHistory history)
    {
        this.store = store;
        this.subscription = subscription;
        this.files = files;
        this.allowance = allowance;
        this.history = history;
        InitializeComponent();
        refreshing = true;
        VideoFormat.ItemsSource = new[] { "MP4", "WEBM" };
        AudioFormat.ItemsSource = new[] { "M4A", "MP3", "WEBM" };
        VideoFormat.SelectedItem = AppState.Get("format-Video", "MP4");
        AudioFormat.SelectedItem = AppState.Get("format-Audio", "M4A");
        Destination.Text = AppState.Get("destination", files.Downloads);
        RefreshLabels();
    }

    private void RefreshLabels()
    {
        refreshing = true;
        Languages.ItemsSource = new[] { T("SystemTheme") }.Concat(Strings.Names).ToList();
        Languages.SelectedIndex = Array.IndexOf(Strings.Codes, AppState.Get("ui-language", "")) + 1;
        DisplayPlan();
        LoadQualities(VideoQuality, "Video", VideoFormat);
        LoadQualities(AudioQuality, "Audio", AudioFormat);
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

    private void DisplayPlan()
    {
        var status = allowance.GetStatus();
        Plan.Text = subscription.Active ? T("Unlimited") : status.Remaining is int remaining
            ? string.Format(Strings.Regional, T("Allowance"), remaining, FreeAllowance.Limit) + " · " +
                string.Format(Strings.Regional, T("AllowanceReset"), status.ResetsOn) : T("CounterError");
        Buy.IsVisible = !subscription.Active && !string.IsNullOrWhiteSpace(subscription.Price);
        if (Buy.IsVisible) Buy.Text = string.Format(Strings.Regional, T("UpgradePrice"), subscription.Price);
    }

    private async Task RefreshPlanAsync(bool purchase)
    {
        if (busy) return;
        SetBusy(true);
        try
        {
            if (purchase)
            {
                if (await subscription.PurchaseAsync(Window!) == PurchaseOutcome.Unavailable)
                    await DisplayAlertAsync(T("Subscription"), T("StoreError"), T("Done"));
            }
            else
            {
                await subscription.RefreshAsync(Window!);
                await DisplayAlertAsync(T("Subscription"), T(subscription.Active ? "Unlimited" :
                    string.IsNullOrWhiteSpace(subscription.Price) ? "StoreError" : "NoSubscription"), T("Done"));
            }
        }
        catch (Exception) { await DisplayAlertAsync(T("Subscription"), T("StoreError"), T("Done")); }
        finally { DisplayPlan(); SetBusy(false); }
    }

    private async void BuyClicked(object? sender, EventArgs e) => await RefreshPlanAsync(true);
    private async void RestoreClicked(object? sender, EventArgs e) => await RefreshPlanAsync(false);

    private async Task OpenLinkAsync(string url)
    {
        try { if (await Launcher.Default.OpenAsync(new Uri(url))) return; }
        catch (Exception) { }
        await DisplayAlertAsync(T("Settings"), T("OpenError"), T("Done"));
    }

    private async void ManageClicked(object? sender, EventArgs e) => await OpenLinkAsync("https://account.microsoft.com/services");
    private async void PrivacyClicked(object? sender, EventArgs e) => await OpenLinkAsync("https://github.com/kirakosyan/youtube-download/blob/main/PRIVACY.md");
    private async void SupportClicked(object? sender, EventArgs e) => await OpenLinkAsync("https://github.com/kirakosyan/youtube-download/blob/main/SUPPORT.md");

    private async void FolderClicked(object? sender, EventArgs e)
    {
        try
        {
            var path = await files.PickFolderAsync(Window!);
            if (path is null) return;
            AppState.Set("destination", path);
            Destination.Text = path;
        }
        catch (Exception) { await DisplayAlertAsync(T("Destination"), T("FolderError"), T("Done")); }
    }

    private async void ClearClicked(object? sender, EventArgs e)
    {
        if (!await DisplayAlertAsync(T("ClearHistory"), T("ClearPrompt"), T("ClearHistory"), T("Cancel"))) return;
        try { history.Clear(history.Read()); }
        catch (Exception) { await DisplayAlertAsync(T("ClearHistory"), T("HistoryError"), T("Done")); }
    }

    private static void LoadQualities(Picker picker, string kind, Picker format)
    {
        var current = AppState.Get($"quality-{kind}-{format.SelectedItem}", "");
        var values = new List<string> { T("Automatic") };
        values.AddRange(kind == "Video" ? ["2160p", "1080p", "720p", "480p", "360p"] :
            format.SelectedItem as string == "MP3" ? ["192 kb/s", "128 kb/s", "96 kb/s"] :
            ["160 kb/s", "128 kb/s", "96 kb/s", "64 kb/s"]);
        if (current.Length > 0 && !values.Contains(current) && current != format.SelectedItem as string) values.Add(current);
        picker.ItemsSource = values;
        picker.SelectedIndex = Math.Max(0, values.IndexOf(current));
    }

    private void DefaultChanged(object? sender, EventArgs e)
    {
        if (refreshing || sender is not Picker format || format.SelectedItem is not string value) return;
        var video = sender == VideoFormat;
        var kind = video ? "Video" : "Audio";
        AppState.Set("format-" + kind, value);
        refreshing = true;
        LoadQualities(video ? VideoQuality : AudioQuality, kind, format);
        refreshing = false;
    }

    private void QualityChanged(object? sender, EventArgs e)
    {
        if (refreshing || sender is not Picker quality || quality.SelectedIndex < 0) return;
        var video = sender == VideoQuality;
        var kind = video ? "Video" : "Audio";
        var format = video ? VideoFormat : AudioFormat;
        AppState.Set($"quality-{kind}-{format.SelectedItem}", quality.SelectedIndex == 0 ? "" : quality.SelectedItem.ToString()!);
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
        var code = Languages.SelectedIndex == 0 ? "" : Strings.Codes[Languages.SelectedIndex - 1];
        AppState.Set("ui-language", code);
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
        try { await RateAsync(this, store); }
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
