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
    private readonly FreeAllowance allowance = new(FileSystem.AppDataDirectory);
    private MediaDetails? details;
    private MediaKind kind = MediaKind.Video;
    private CancellationTokenSource? operation;
    private string folder;
    private string? savedPath;
    private Uri? libroImport;
    private bool libroAvailable;
    private bool buying;
    private bool storeBusy;
    private static string T(string key) => Strings.Get(key);
    private MediaDownloader Downloader => kind == MediaKind.Audio ? audio : video;


    public MainPage(IAppSubscription subscription, IFileActions files)
    {
        this.subscription = subscription;
        this.files = files;
        folder = Preferences.Default.Get("destination", files.Downloads);
        InitializeComponent();
        Languages.ItemsSource = Strings.Names;
        Languages.SelectedIndex = Array.IndexOf(Strings.Codes, Strings.Culture.Name);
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

    private void LanguageChanged(object? sender, EventArgs e)
    {
        if (Languages.SelectedIndex < 0) return;
        var code = Strings.Codes[Languages.SelectedIndex];
        Preferences.Default.Set("ui-language", code);
        Strings.Apply(code);
        if (savedPath is null) ClearNotice(); else ShowSaved();
        UpdateControls();
    }

    private void UpdateControls()
    {
        var idle = operation is null && !buying;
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
        LinkInput.IsEnabled = Languages.IsEnabled = ChooseFolder.IsEnabled = idle;
        Formats.IsEnabled = Qualities.IsEnabled = Rights.IsEnabled = idle;
        VideoMode.IsEnabled = AudioMode.IsEnabled = idle;
        StyleMode(VideoMode, kind == MediaKind.Video);
        StyleMode(AudioMode, kind == MediaKind.Audio);
        CancelJob.IsVisible = operation is not null;
    }

    private static void StyleMode(Button button, bool selected)
    {
        button.BackgroundColor = Color.FromArgb(selected ? "#21574F" : "#EFF3F1");
        button.TextColor = selected ? Colors.White : Color.FromArgb("#39534D");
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
        SetNotice(T("Inspecting"));
        try
        {
            details = await Downloader.InspectAsync(LinkInput.Text ?? "", cts.Token);
            if (details.Options.Count == 0) { SetNotice(T("NoFormats"), true); return; }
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
        catch (ArgumentException) { SetNotice(T("BadLink"), true); }
        catch (OperationCanceledException) { SetNotice(T("Cancelled")); }
        catch (Exception) { SetNotice(T("InspectError"), true); }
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
        catch (Exception) { SetNotice(T("FolderError"), true); }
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
        SetNotice(T("Saving"));
        UpdateControls();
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
            if (subscription.Active) await SaveFile();
            else if (!await allowance.TrySaveAsync(path, SaveFile)) { SetNotice(T("LimitReached")); return; }
            Rights.IsChecked = false;
            await ShowSavedFileAsync(path);
        }
        catch (OperationCanceledException) { SetNotice(T("Cancelled")); }
        catch (Exception) { SetNotice(T("SaveError"), true); }
        finally { operation = null; Transfer.IsVisible = false; UpdateControls(); }
    }

    private async Task ShowSavedFileAsync(string path)
    {
        savedPath = path;
        libroImport = kind == MediaKind.Audio ? LibroNestImport.ForAudio(path) : null;
        libroAvailable = libroImport is not null && await CanOpenInLibroNestAsync(libroImport);
        ShowSaved();
    }

    private async Task<bool> CanOpenInLibroNestAsync(Uri import)
    {
        try { return await files.SupportsLibroNestImportAsync(import); }
        catch (Exception) { return false; } // Offer the Store link when Windows cannot resolve the protocol.
    }

    private void ShowSaved()
    {
        if (savedPath is null) return;
        SetNotice(string.Format(Strings.Culture, T("Saved"), Path.GetFileName(savedPath)));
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
        try { if (!await action(savedPath)) SetNotice(T("OpenError"), true); }
        catch (Exception) { SetNotice(T("OpenError"), true); }
    }

    private async void UpgradeClicked(object? sender, EventArgs e)
    {
        if (buying || operation is not null || storeBusy) return;
        buying = true;
        UpdateControls();
        try
        {
            var result = await subscription.PurchaseAsync(Window!);
            if (subscription.Active) SetNotice(T("Unlimited"));
            else if (result == PurchaseOutcome.Unavailable) SetNotice(T("StoreError"), true);
        }
        catch (Exception) { SetNotice(T("StoreError"), true); }
        finally { buying = false; UpdateControls(); }
    }

    private void SetNotice(string text, bool error = false)
    {
        Notice.Text = text;
        Notice.TextColor = Color.FromArgb(error ? "#9B382F" : "#155748");
        Notice.IsVisible = true;
        SemanticScreenReader.Default.Announce(text);
    }

    private void ClearNotice() { Notice.Text = ""; Notice.IsVisible = false; }
}
