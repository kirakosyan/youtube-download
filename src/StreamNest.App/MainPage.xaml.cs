using StreamNest.App.Services;
using StreamNest.Audio;
using StreamNest.Video;
using StreamNest.Core;

namespace StreamNest.App;

public partial class MainPage : ContentPage
{
    private readonly AudioDownloader audio = new();
    private readonly VideoDownloader video = new();
    private readonly IAppSubscription subscription;
    private readonly IFileActions files;
    private readonly IStoreFeatures storeFeatures;
    private readonly DownloadRating rating = new(FileSystem.AppDataDirectory);
    private readonly FreeAllowance allowance = new(FileSystem.AppDataDirectory);
    private MediaDetails? details;
    private MediaKind kind = MediaKind.Video;
    private CancellationTokenSource? operation;
    private string folder;
    private string? savedPath;
    private string? noticeKey;
    private Uri? libroImport;
    private bool libroAvailable;
    private bool buying;
    private bool storeBusy;
    private bool reviewing;
    private static string T(string key) => Strings.Get(key);
    private MediaDownloader Downloader => kind == MediaKind.Audio ? audio : video;


    public MainPage(IAppSubscription subscription, IFileActions files, IStoreFeatures storeFeatures)
    {
        this.subscription = subscription;
        this.files = files;
        this.storeFeatures = storeFeatures;
        folder = Preferences.Default.Get("destination", files.Downloads);
        InitializeComponent();
        FolderLabel.Text = folder;
        UpdateControls();
        Loaded += async (_, _) =>
        {
            storeBusy = true;
            try { await subscription.RefreshAsync(Window!); }
            catch (Exception) { /* Store services can be offline or have no product for a development identity. */ }
            finally { storeBusy = false; UpdateControls(); }
        };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (noticeKey is not null) Notice.Text = LocalizedNotice(noticeKey);
        if (savedPath is not null) UpdateSavedActions();
        UpdateControls();
    }

    private async void SettingsClicked(object? sender, EventArgs e)
    {
        if (!SettingsButton.IsEnabled || Navigation.ModalStack.Count > 0) return;
        await Navigation.PushModalAsync(new SettingsPage(storeFeatures));
    }

    private void UpdateControls()
    {
        var idle = operation is null && !buying && !reviewing;
        var remaining = allowance.Remaining();
        Allowance.Text = subscription.Active ? T("Unlimited") : remaining is null ? T("CounterError") :
            string.Format(Strings.Culture, T("Allowance"), remaining, FreeAllowance.Limit);
        Upgrade.IsVisible = !subscription.Active;
        Upgrade.Text = subscription.Price is { Length: > 0 } price ?
            string.Format(Strings.Culture, T("SubscribePrice"), price) : T("Subscribe");
        Upgrade.IsEnabled = idle && !storeBusy;
        Inspect.IsEnabled = idle && !string.IsNullOrWhiteSpace(LinkInput.Text);
        Save.IsEnabled = idle && Rights.IsChecked && Qualities.SelectedItem is DownloadOption &&
            (subscription.Active || remaining > 0);
        LinkInput.IsEnabled = SettingsButton.IsEnabled = ChooseFolder.IsEnabled = idle;
        Formats.IsEnabled = Qualities.IsEnabled = Rights.IsEnabled = idle;
        VideoMode.IsEnabled = AudioMode.IsEnabled = idle;
        StyleMode(VideoMode, kind == MediaKind.Video);
        StyleMode(AudioMode, kind == MediaKind.Audio);
        CancelJob.IsVisible = operation is not null;
    }

    private static void StyleMode(Button button, bool selected)
    {
        button.SetAppThemeColor(Button.BackgroundColorProperty, Color.FromArgb(selected ? "#21574F" : "#EFF3F1"),
            Color.FromArgb(selected ? "#356D60" : "#293C37"));
        button.SetAppThemeColor(Button.TextColorProperty, selected ? Colors.White : Color.FromArgb("#39534D"), Colors.White);
        button.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
    }

    private void LinkChanged(object? sender, TextChangedEventArgs e) => ResetSelection();
    private void ResetSelection()
    {
        details = null;
        savedPath = null;
        OptionsCard.IsVisible = Actions.IsVisible = false;
        Qualities.ItemsSource = null;
        Rights.IsChecked = false;
        ClearNotice();
        UpdateControls();
    }

    private async void VideoClicked(object? sender, EventArgs e) => await SwitchMode(MediaKind.Video);
    private async void AudioClicked(object? sender, EventArgs e) => await SwitchMode(MediaKind.Audio);
    private async Task SwitchMode(MediaKind next)
    {
        if (kind == next || operation is not null) return;
        var inspected = details is not null;
        kind = next;
        ResetSelection();
        if (inspected) await InspectAsync();
    }

    private async void InspectClicked(object? sender, EventArgs e) => await InspectAsync();
    private async Task InspectAsync()
    {
        if (operation is not null || buying) return;
        ResetSelection();
        using var cts = new CancellationTokenSource();
        operation = cts;
        UpdateControls();
        SetNotice("Inspecting");
        try
        {
            details = await Downloader.InspectAsync(LinkInput.Text ?? "", cts.Token);
            if (details.Options.Count == 0) { SetNotice("NoFormats", true); return; }
            MediaTitle.Text = details.Title;
            MediaByline.Text = details.Author;
            OptionsCard.IsVisible = true;
            var formats = details.Options.Select(o => o.Extension.ToUpperInvariant()).Distinct().ToList();
            Formats.ItemsSource = formats;
            var preferred = Preferences.Default.Get("format-" + kind, kind == MediaKind.Audio ? "M4A" : "MP4");
            Formats.SelectedItem = formats.Contains(preferred) ? preferred : formats[0];
            ListQualities();
            ClearNotice();
        }
        catch (ArgumentException) { SetNotice("BadLink", true); }
        catch (OperationCanceledException) { SetNotice("Cancelled"); }
        catch (Exception) { SetNotice("InspectError", true); }
        finally { operation = null; UpdateControls(); }
    }

    private void FormatChanged(object? sender, EventArgs e)
    {
        if (Formats.SelectedItem is string format) Preferences.Default.Set("format-" + kind, format);
        ListQualities();
        UpdateControls();
    }
    private void ListQualities()
    {
        var options = details?.Options.Where(o => string.Equals(o.Extension, Formats.SelectedItem as string,
            StringComparison.OrdinalIgnoreCase)).ToList();
        Qualities.ItemsSource = options;
        if (options is { Count: > 0 }) Qualities.SelectedIndex = 0;
    }

    private void RightsChanged(object? sender, CheckedChangedEventArgs e) => UpdateControls();
    private void RightsTapped(object? sender, TappedEventArgs e) { if (Rights.IsEnabled) Rights.IsChecked = !Rights.IsChecked; }
    private void CancelClicked(object? sender, EventArgs e) => operation?.Cancel();

    private async void FolderClicked(object? sender, EventArgs e)
    {
        try
        {
            var selected = await files.PickFolderAsync(Window!);
            if (selected is null) return;
            folder = selected;
            Preferences.Default.Set("destination", folder);
            FolderLabel.Text = folder;
        }
        catch (Exception) { SetNotice("FolderError", true); }
    }

    private async void SaveClicked(object? sender, EventArgs e)
    {
        if (operation is not null || buying || !Rights.IsChecked || details is null || Qualities.SelectedItem is not DownloadOption selected) return;
        using var cts = new CancellationTokenSource();
        operation = cts;
        savedPath = null;
        Actions.IsVisible = false;
        Transfer.Progress = 0;
        Transfer.IsVisible = true;
        SetNotice("Saving");
        UpdateControls();
        bool offerRating = false;
        try
        {
            Directory.CreateDirectory(folder);
            var path = OutputFile.NewPath(folder, details.Title, selected.Extension);
            var progress = new Progress<double>(p => { if (operation == cts) Transfer.Progress = p; });
            Task SaveFile() => Downloader.SaveAsync(selected, path, progress, cts.Token);
            // Refresh the Store license before charging the local allowance, including renewals.
            try { await subscription.RefreshLicenseAsync(Window!); }
            catch (Exception) { /* Keep any unexpired cached license when Store services are offline. */ }
            cts.Token.ThrowIfCancellationRequested();
            int priorFreeDownloads = FreeAllowance.Limit - (allowance.Remaining() ?? FreeAllowance.Limit);
            if (subscription.Active) await SaveFile();
            else if (!await allowance.TrySaveAsync(path, SaveFile)) { SetNotice("LimitReached"); return; }
            offerRating = rating.RecordSuccess(priorFreeDownloads);
            Rights.IsChecked = false;
            await ShowSavedFileAsync(path);
        }
        catch (OperationCanceledException) { SetNotice("Cancelled"); }
        catch (Exception) { SetNotice("SaveError", true); }
        finally { operation = null; Transfer.IsVisible = false; UpdateControls(); }
        if (offerRating)
        {
            reviewing = true;
            UpdateControls();
            try
            {
                if (await DisplayAlertAsync(T("RateApp"), T("RatePrompt"), T("RateApp"), T("NotNow")))
                    await SettingsPage.RateAsync(this, storeFeatures);
            }
            finally { reviewing = false; UpdateControls(); }
        }
    }

    private async Task ShowSavedFileAsync(string path)
    {
        savedPath = path;
        libroImport = kind == MediaKind.Audio ? LibroNestImport.ForAudio(path) : null;
        libroAvailable = libroImport is not null && await CanOpenInLibroNestAsync(libroImport);
        SetNotice("Saved");
        UpdateSavedActions();
    }

    private async Task<bool> CanOpenInLibroNestAsync(Uri import)
    {
        try { return await files.SupportsLibroNestImportAsync(import); }
        catch (Exception) { return false; } // Offer the Store link when Windows cannot resolve the protocol.
    }

    private void UpdateSavedActions()
    {
        OpenMedia.Text = T(kind == MediaKind.Audio ? "OpenAudio" : "OpenVideo");
        Libro.IsVisible = libroImport is not null;
        Libro.Text = T(libroAvailable ? "OpenLibro" : "GetLibro");
        Actions.IsVisible = true;
    }

    private async void OpenClicked(object? sender, EventArgs e) => await LaunchAsync(files.OpenAsync);
    private async void ShowFolderClicked(object? sender, EventArgs e) => await LaunchAsync(files.ShowFolderAsync);
    private async void LibroClicked(object? sender, EventArgs e) => await LaunchAsync(async path =>
    {
        var import = libroImport;
        if (import is null) return false;
        if (!libroAvailable)
        {
            var available = await CanOpenInLibroNestAsync(import);
            if (savedPath != path) return true; // The user has moved on to another result.
            if (!available) return await files.GetLibroNestAsync();
            libroAvailable = true;
            Libro.Text = T("OpenLibro");
        }
        return File.Exists(path) && await files.OpenInLibroNestAsync(import, Window!);
    });

    private async Task LaunchAsync(Func<string, Task<bool>> action)
    {
        if (savedPath is null) return;
        try { if (!await action(savedPath)) SetNotice("OpenError", true); }
        catch (Exception) { SetNotice("OpenError", true); }
    }

    private async void UpgradeClicked(object? sender, EventArgs e)
    {
        if (buying || operation is not null || storeBusy) return;
        buying = true;
        UpdateControls();
        try
        {
            var result = await subscription.PurchaseAsync(Window!);
            if (subscription.Active) SetNotice("Unlimited");
            else if (result == PurchaseOutcome.Unavailable) SetNotice("StoreError", true);
        }
        catch (Exception) { SetNotice("StoreError", true); }
        finally { buying = false; UpdateControls(); }
    }

    private string LocalizedNotice(string key) => key == "Saved"
        ? string.Format(Strings.Culture, T(key), Path.GetFileName(savedPath)) : T(key);

    private void SetNotice(string key, bool error = false)
    {
        noticeKey = key;
        Notice.Text = LocalizedNotice(key);
        Notice.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb(error ? "#9B382F" : "#155748"),
            Color.FromArgb(error ? "#FFB4AA" : "#9ADBC7"));
        Notice.IsVisible = true;
        SemanticScreenReader.Default.Announce(Notice.Text);
    }

    private void ClearNotice()
    {
        noticeKey = null;
        Notice.Text = "";
        Notice.IsVisible = false;
    }
}
