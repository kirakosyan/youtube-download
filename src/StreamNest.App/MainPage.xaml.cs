using System.Diagnostics;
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
    private readonly DownloadRating rating = new(AppState.Directory);
    private readonly FreeAllowance allowance = new(AppState.Directory);
    private MediaDetails? details;
    private MediaKind kind = MediaKind.Video;
    private CancellationTokenSource? operation;
    private string preferredFolder;
    private string DestinationFolder => retryJob?.Folder ?? preferredFolder;
    private string? savedPath;
    private string? noticeKey;
    private (int Saved, int Failed, int Missing)? result;
    private string[] rejected = [];
    private PlaylistFailure[] partlyLoaded = [];
    private Uri? libroImport;
    private bool libroAvailable;
    private bool buying;
    private bool storeBusy;
    private long? lastStoreRefresh;
    private static string T(string key) => Strings.Get(key);
    private MediaDownloader Downloader => kind == MediaKind.Audio ? audio : video;


    public MainPage(IAppSubscription subscription, IFileActions files, IStoreFeatures storeFeatures)
    {
        this.subscription = subscription;
        this.files = files;
        this.storeFeatures = storeFeatures;
        preferredFolder = AppState.Get("destination", files.Downloads);
        InitializeComponent();
        UpdateControls();
        var quotaTimer = Dispatcher.CreateTimer();
        quotaTimer.Interval = TimeSpan.FromMinutes(1);
        quotaTimer.Tick += async (_, _) =>
        {
            UpdateDownloadControls();
            if (!subscription.Active && string.IsNullOrWhiteSpace(subscription.Price))
                await RefreshStoreIfDueAsync(Window);
        };
#if !STREAMNEST_UI_TESTS
        Loaded += (_, _) => quotaTimer.Start();
#endif
        Unloaded += (_, _) => quotaTimer.Stop();
    }

    internal async void WindowActivated(object? sender, EventArgs e)
    {
        UpdateDownloadControls();
        await RefreshStoreIfDueAsync(sender as Window);
    }

    private async Task RefreshStoreIfDueAsync(Window? owner)
    {
        if (owner is null || buying || storeBusy || operation is not null) return;
        if (lastStoreRefresh is long previous && Stopwatch.GetElapsedTime(previous) < TimeSpan.FromMinutes(3)) return;
        lastStoreRefresh = Stopwatch.GetTimestamp();
        storeBusy = true;
        UpdateDownloadControls();
        try { await subscription.RefreshAsync(owner); }
        catch (Exception) { /* Store services can be offline or have no product for a development identity. */ }
        finally { storeBusy = false; UpdateDownloadControls(); }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        preferredFolder = AppState.Get("destination", files.Downloads);
        if (previewCulture != Strings.Culture.Name && details is not null)
            PopulatePreview(SelectedSettings);
        ShowRejected();
        if (result is not null) ShowResult();
        if (noticeKey is not null) Notice.Text = LocalizedNotice(noticeKey);
        if (savedPath is not null) UpdateSavedActions();
        UpdateControls();
    }

    private async void SettingsClicked(object? sender, EventArgs e)
    {
        if (!SettingsButton.IsEnabled || Navigation.ModalStack.Count > 0) return;
        await Navigation.PushModalAsync(new SettingsPage(storeFeatures, subscription, files, allowance, history));
    }

    private void UpdateDownloadControls()
    {
        var idle = operation is null && !buying;
        var status = allowance.GetStatus();
        var remaining = status.Remaining;
        var active = subscription.Active;
        Allowance.Text = active ? T("Unlimited") : remaining is null ? T("CounterError") :
            F("Allowance", remaining.Value, FreeAllowance.Limit);
        ResetDate.IsVisible = !active && remaining.HasValue;
        if (ResetDate.IsVisible) ResetDate.Text = F("AllowanceReset", status.ResetsOn);
        if (QueueBar.IsVisible) QueueCount.Text = FormatSelection(selectedCount, remaining);
        var withinAllowance = active || selectedCount <= remaining;
        QuotaHint.IsVisible = !active && remaining > 0 && selectedCount > remaining;
        var price = subscription.Price;
        Upgrade.IsVisible = idle && details is not null && status.CanOfferUpgrade(selectedCount, active, price);
        Upgrade.IsEnabled = !storeBusy;
        if (Upgrade.IsVisible) Upgrade.Text = F("UpgradePrice", price!);
        Save.IsVisible = operation is null && !Upgrade.IsVisible;
        RightsPanel.IsVisible = idle && selectedCount > 0 && details is not null && !Upgrade.IsVisible;
        Save.IsEnabled = idle && details is not null && selectedCount > 0 && withinAllowance &&
            Rights.IsChecked && SelectedSettings is not null;
    }

    private void UpdateControls()
    {
        UpdateDownloadControls();
        FolderLabel.Text = DestinationFolder;
        GettingStarted.IsVisible = rows.Count == 0 && operation is null;
        var idle = operation is null && !buying;
        Inspect.IsEnabled = idle && !string.IsNullOrWhiteSpace(LinkInput.Text);
        LinkInput.IsEnabled = SettingsButton.IsEnabled = HistoryButton.IsEnabled = ChooseFolder.IsEnabled = idle;
        ChooseItems.IsEnabled = AudioLanguages.IsEnabled = CaptionPicker.IsEnabled = idle;
        PasteButton.IsEnabled = IncludePlaylist.IsEnabled = idle;
        Formats.IsEnabled = Qualities.IsEnabled = Rights.IsEnabled = idle;
        VideoMode.IsEnabled = AudioMode.IsEnabled = idle;
        StyleMode(VideoMode, kind == MediaKind.Video);
        StyleMode(AudioMode, kind == MediaKind.Audio);
        CancelJob.IsVisible = operation is not null;
    }

    private static void StyleMode(Button button, bool selected)
    {
        button.SetDynamicResource(VisualElement.BackgroundProperty, selected ? "ModeSelectedBrush" : "ModeIdleBrush");
        button.SetDynamicResource(Button.TextColorProperty, selected ? "OnPrimaryInk" : "ModeIdleInk");
        button.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
    }

    private async void PasteClicked(object? sender, EventArgs e)
    {
        try
        {
            var content = await Clipboard.Default.GetTextAsync();
            if (!string.IsNullOrWhiteSpace(content) && operation is null) LinkInput.Text = content.Trim();
            else SetNotice("BadLink", true);
        }
        catch (Exception) { SetNotice("BadLink", true); }
    }

    private void ShowRejected()
    {
        InvalidLinks.IsVisible = rejected.Length > 0;
        if (InvalidLinks.IsVisible) InvalidLinks.Text = F("SkippedLinks", rejected.Length, string.Join(" · ", rejected.Take(3)));
        // These playlists added selected videos before failing, so they must not read as skipped.
        PartialPlaylists.IsVisible = partlyLoaded.Length > 0;
        if (PartialPlaylists.IsVisible) PartialPlaylists.Text = F("PartialPlaylist", partlyLoaded.Sum(x => x.Added),
            string.Join(" · ", partlyLoaded.Take(3).Select(x => x.Link)));
    }

    private void LinkChanged(object? sender, TextChangedEventArgs e)
    {
        retryJob = null;
        IncludePlaylist.IsChecked = false;
        PlaylistContext.IsVisible = (e.NewTextValue ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Any(link => DownloadLinks.GetPlaylistId(link) is null && DownloadLinks.GetPlaylistId(link, true) is not null);
        ResetSelection();
    }
    private void PlaylistChanged(object? sender, CheckedChangedEventArgs e) => ResetSelection();
    private void ResetSelection()
    {
        StopBatchInspection();
        details = null;
        Cover.Source = null;
        savedPath = null;
        previewRow = null;
        selectedCount = 0;
        m4aTargetQuality = null;
        qualityExplicit = false;
        rejected = [];
        partlyLoaded = [];
        ShowRejected();
        previewScope.Clear();
        rows.Clear();
        instagramRateLimited = false;
        BatchFiles.ItemsSource = null;
        BatchFiles.IsVisible = false;
        QueueBar.IsVisible = false;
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
        StopBatchInspection();
        // A successful single save deselects its row. It remains a new choice in the other mode.
        if (rows.Count == 1 && savedPath is not null) rows[0].Selected = true;
        kind = next;
        retryJob = null;
        m4aTargetQuality = null;
        qualityExplicit = false;
        savedPath = null;
        Actions.IsVisible = false;
        ClearNotice();
        foreach (var row in rows) row.ChangeMode();
        RefreshSelection();
        if (rows.Count > 0) await InspectSelectionAsync(null);
        else UpdateControls();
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
            var input = DownloadLinks.ValidateInput(LinkInput.Text ?? "", IncludePlaylist.IsChecked);
            rejected = input.Rejected;
            ShowRejected();
            if (input.Accepted.Length == 0) { SetNotice("BadLink", true); return; }
            var failures = new List<PlaylistFailure>();
            await foreach (var item in links.ExpandAsync(input.Accepted, IncludePlaylist.IsChecked, failures.Add, cts.Token))
                rows.Add(new QueueRow(item));
            rejected = [.. rejected, .. failures.Where(x => x.Added == 0).Select(x => x.Link)];
            partlyLoaded = failures.Where(x => x.Added > 0).ToArray();
            ShowRejected();
            instagramRateLimited = rows.Any(row => row.IsRateLimited);
            QueueBar.IsVisible = rows.Count > 1;
            RefreshSelection();
            if (rows.Count == 0)
            {
                SetNotice(failures.Count == 0 ? "EmptyPlaylist" : TransferPolicy.ErrorKey(failures[^1].Error, "InspectError"), true);
                return;
            }
            await LoadPreviewAsync(cts.Token);
        }
        catch (ArgumentException) { SetNotice("BadLink", true); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { ResetSelection(); SetNotice("Cancelled"); }
        catch (Exception ex) { ResetSelection(); SetNotice(TransferPolicy.ErrorKey(ex, "InspectError"), true); }
        finally { operation = null; UpdateControls(); }
    }

    private void RightsChanged(object? sender, CheckedChangedEventArgs e) => UpdateControls();
    private void RightsTapped(object? sender, TappedEventArgs e) { if (Rights.IsEnabled) Rights.IsChecked = !Rights.IsChecked; }
    private void CancelClicked(object? sender, EventArgs e) => operation?.Cancel();

    private async void OpenFolderClicked(object? sender, EventArgs e)
    {
        OpenFolder.IsEnabled = false;
        bool opened;
        try { opened = await files.OpenFolderAsync(DestinationFolder); }
        catch (Exception) { opened = false; }
        finally { OpenFolder.IsEnabled = true; }
        if (!opened) await DisplayAlertAsync(T("OpenFolder"), T("OpenFolderError"), T("Done"));
    }

    private async void FolderClicked(object? sender, EventArgs e)
    {
        try
        {
            var selected = await files.PickFolderAsync(Window!);
            if (selected is null) return;
            if (retryJob is not null) retryJob = retryJob with { Folder = selected };
            else
            {
                preferredFolder = selected;
                AppState.Set("destination", selected);
            }
            FolderLabel.Text = DestinationFolder;
        }
        catch (Exception) { SetNotice("FolderError", true); }
    }

    private async void SaveClicked(object? sender, EventArgs e)
    {
        if (operation is not null || buying || !Rights.IsChecked || details is null || SelectedSettings is not { } selected) return;
        StopBatchInspection();
        using var cts = new CancellationTokenSource();
        operation = cts;
        savedPath = null;
        Actions.IsVisible = false;
        Transfer.Progress = 0;
        Transfer.IsVisible = true;
        SetNotice("Saving");
        UpdateControls();
        try
        {
            await ProcessQueueAsync(selected, cts);
        }
        catch (OperationCanceledException) { SetNotice("Cancelled"); }
        catch (Exception) { SetNotice("SaveError", true); }
        finally { operation = null; Transfer.IsVisible = TransferDetail.IsVisible = false; UpdateControls(); }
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
        if (details is null || !allowance.GetStatus().CanOfferUpgrade(selectedCount, subscription.Active, subscription.Price))
        {
            UpdateDownloadControls();
            return;
        }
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
        ? string.Format(Strings.Regional, T(key), Path.GetFileName(savedPath)) : T(key);

    private void SetNotice(string key, bool error = false)
    {
        result = null;
        noticeKey = key;
        Notice.Text = LocalizedNotice(key);
        Notice.SetDynamicResource(Label.TextColorProperty, error ? "ErrorInk" : "NoticeInk");
        Notice.IsVisible = true;
        SemanticScreenReader.Default.Announce(Notice.Text);
    }

    private void ClearNotice()
    {
        result = null;
        noticeKey = null;
        Notice.Text = "";
        Notice.IsVisible = false;
    }
}
