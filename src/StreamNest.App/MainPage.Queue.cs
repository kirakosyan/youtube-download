using StreamNest.App.Services;
using StreamNest.Core;

namespace StreamNest.App;

public partial class MainPage
{
    private readonly DownloadLinks links = new();
    private readonly DownloadHistory history = new(FileSystem.AppDataDirectory);
    private readonly List<QueueRow> rows = [];
    private DownloadJob? retryJob;
    private QueueRow? previewRow;
    private List<string?> languageCodes = [];
    private bool populating;
    private string? previewCulture;
    private DateTimeOffset inspectedAt;
    private int selectedCount;
    private static string F(string key, params object[] values) => string.Format(Strings.Culture, T(key), values);

    private string SelectionSummary()
    {
        var count = rows.Count(r => r.Selected);
        return subscription.Active || allowance.Remaining() is not int left
            ? F("SelectedCount", count) : F("SelectedFree", count, left);
    }

    private async void HistoryClicked(object? sender, EventArgs e)
    {
        if (operation is null && Navigation.ModalStack.Count == 0)
            await Navigation.PushModalAsync(new HistoryPage(history, files, RetryAsync));
    }

    private async Task RetryAsync(DownloadJob job)
    {
        kind = job.Settings.Kind;
        LinkInput.Text = job.Url;
        retryJob = job;
        await InspectAsync();
    }

    private async void ChooseItemsClicked(object? sender, EventArgs e)
    {
        if (operation is not null || Navigation.ModalStack.Count > 0) return;
        var page = new SelectionPage(rows, SelectionSummary);
        page.Disappearing += async (_, _) =>
        {
            Rights.IsChecked = false;
            selectedCount = rows.Count(r => r.Selected);
            QueueCount.Text = SelectionSummary();
            if (previewRow?.Selected != true)
                await InspectSelectionAsync();
            else
                UpdateSize();
            UpdateControls();
        };
        await Navigation.PushModalAsync(page);
    }

    private async Task InspectSelectionAsync()
    {
        using var cts = new CancellationTokenSource();
        operation = cts;
        UpdateControls();
        try { await LoadPreviewAsync(cts.Token); }
        catch (OperationCanceledException) { SetNotice("Cancelled"); }
        catch (Exception) { SetNotice("InspectError", true); }
        finally { operation = null; UpdateControls(); }
    }

    private async Task LoadPreviewAsync(CancellationToken ct)
    {
        details = null;
        previewRow = null;
        OptionsCard.IsVisible = false;
        if (selectedCount == 0) { ClearNotice(); return; }
        SetNotice("Inspecting");
        foreach (var item in rows.Where(r => r.Selected))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var media = await Downloader.InspectDetailsAsync(item.Url, ct);
                if (media.Options.Count == 0) continue;
                details = media;
            }
            catch (Exception) when (!ct.IsCancellationRequested && selectedCount > 1) { continue; }
            previewRow = item;
            inspectedAt = DateTimeOffset.UtcNow;
            item.Title = details.Title;
            PopulatePreview();
            ClearNotice();
            return;
        }
        SetNotice("NoFormats", true);
    }

    private void PopulatePreview()
    {
        if (details is null) return;
        previewCulture = Strings.Culture.Name;
        populating = true;
        try
        {
            MediaTitle.Text = details.Title;
            var bits = new List<string> { details.Author };
            if (details.Duration is { } duration)
                bits.Add(duration.ToString(duration.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", Strings.Culture));
            if (details.Chapters.Count > 0 && kind == MediaKind.Audio) bits.Add(F("ChapterCount", details.Chapters.Count));
            MediaByline.Text = string.Join("  ·  ", bits);
            var languages = details.AllAudioLanguages.Where(o => o.AudioLanguageCode != null).DistinctBy(o => o.AudioLanguageCode).ToList();
            languageCodes = [null, .. languages.Select(o => o.AudioLanguageCode)];
            AudioLanguages.ItemsSource = new[] { T("SourceDefault") }.Concat(languages.Select(o => o.AudioLanguageName)).ToList();
            AudioLanguages.SelectedIndex = Math.Max(0, languageCodes.IndexOf(retryJob?.Settings.AudioLanguage));
            LanguagePanel.IsVisible = languages.Count > 0 && (rows.Count > 1 || languages.Count > 1 ||
                languages[0].AudioLanguageCode != details.Options[0].AudioLanguageCode);
            CaptionPicker.ItemsSource = new[] { T("CaptionOff") }.Concat(details.Captions.Select(x =>
                x.IsAutomatic ? F("AutoCaption", x.Name) : x.Name)).ToList();
            var retry = retryJob?.Settings;
            CaptionPicker.SelectedIndex = retry?.CaptionCode is null ? 0 : 1 + details.Captions.ToList()
                .FindIndex(x => x.Code == retry.CaptionCode && x.IsAutomatic == retry.AutomaticCaption);
            CaptionPanel.IsVisible = kind == MediaKind.Video && details.Captions.Count > 0;
            SetFormats(retry?.Format, retry?.Quality);
            OptionsCard.IsVisible = true;
        }
        finally { populating = false; }
    }

    private string? ChosenLanguage => AudioLanguages.SelectedIndex >= 0 && AudioLanguages.SelectedIndex < languageCodes.Count
        ? languageCodes[AudioLanguages.SelectedIndex] : null;
    private IEnumerable<DownloadOption> LanguageOptions => details is null ? [] : ChosenLanguage is { } code
        ? details.AllAudioLanguages.Where(x => x.AudioLanguageCode == code) : details.Options;

    private void SetFormats(string? preferredFormat, string? preferredQuality)
    {
        var formats = LanguageOptions.Select(o => o.Extension.ToUpperInvariant()).Distinct().ToList();
        var preferred = preferredFormat ?? Preferences.Default.Get("format-" + kind, kind == MediaKind.Audio ? "M4A" : "MP4");
        Formats.ItemsSource = formats;
        Formats.SelectedItem = formats.FirstOrDefault(x => x.Equals(preferred, StringComparison.OrdinalIgnoreCase)) ?? formats.FirstOrDefault();
        ListQualities(preferredQuality);
    }

    private void AudioLanguageChanged(object? sender, EventArgs e)
    {
        if (populating || details is null) return;
        populating = true;
        try { SetFormats(Formats.SelectedItem as string, (Qualities.SelectedItem as DownloadOption)?.Quality); }
        finally { populating = false; }
        UpdateControls();
    }

    private void FormatChanged(object? sender, EventArgs e)
    {
        if (populating || Formats.SelectedItem is not string format) return;
        Preferences.Default.Set("format-" + kind, format);
        populating = true;
        try { ListQualities(null); }
        finally { populating = false; }
        UpdateControls();
    }

    private void ListQualities(string? preferred)
    {
        var format = Formats.SelectedItem as string;
        var options = LanguageOptions.Where(o => o.Extension.Equals(format, StringComparison.OrdinalIgnoreCase)).ToList();
        preferred ??= Preferences.Default.Get($"quality-{kind}-{format}", "");
        Qualities.ItemsSource = options;
        Qualities.SelectedItem = DownloadSettings.MatchQuality(options, kind, format ?? "", preferred) ?? options.FirstOrDefault();
        UpdateSize();
    }

    private void QualityChanged(object? sender, EventArgs e)
    {
        if (populating || Qualities.SelectedItem is not DownloadOption option) return;
        Preferences.Default.Set($"quality-{kind}-{Formats.SelectedItem}", option.Quality);
        UpdateSize();
        UpdateControls();
    }

    private void UpdateSize()
    {
        var bytes = (Qualities.SelectedItem as DownloadOption)?.EstimateBytes(details?.Duration);
        var size = bytes switch
        {
            null => null,
            >= 1_000_000_000 => string.Format(Strings.Culture, "{0:0.#} GB", bytes / 1_000_000_000d),
            _ => string.Format(Strings.Culture, "{0:0.#} MB", bytes / 1_000_000d)
        };
        var estimate = size is null ? "" : F("EstimatedSize", size);
        PreviewSize.Text = selectedCount > 1 ? string.Join("  ·  ", new[] { estimate, T("BatchQuality") }.Where(x => x.Length > 0)) : estimate;
        PreviewSize.IsVisible = PreviewSize.Text.Length > 0;
    }

    private async Task ProcessQueueAsync(DownloadSettings settings, CancellationTokenSource cts)
    {
        var selection = rows.Where(r => r.Selected).ToList();
        var jobs = new List<(QueueRow Row, DownloadJob Job)>();
        var leases = new List<IDisposable>();
        int saved = 0, failed = 0, missingCaptions = 0, started = 0;
        bool offerRating = false;
        try
        {
            try { await subscription.RefreshLicenseAsync(Window!); } catch (Exception) { }
            cts.Token.ThrowIfCancellationRequested();
            if (!subscription.Active && (allowance.Remaining() ?? 0) < selection.Count)
            { SetNotice("SelectFewer", true); return; }

            foreach (var row in selection)
            {
                var previousId = row.UnfinishedJob ?? retryJob?.Id;
                var job = new DownloadJob(previousId ?? Guid.NewGuid(), DateTimeOffset.Now, row.Url, row.Title, settings, DestinationFolder);
                leases.Add(history.Lease(job.Id));
                if (previousId.HasValue && history.AlreadyCompleted(job.Id))
                { SetNotice("AlreadySaved"); return; }
                history.Write(job);
                row.UnfinishedJob = job.Id;
                jobs.Add((row, job));
            }

            foreach (var (row, queued) in jobs)
            {
                cts.Token.ThrowIfCancellationRequested();
                started++;
                var job = queued;
                var error = "InspectError";
                try
                {
                    Transfer.Progress = 0;
                    Notice.IsVisible = true;
                    Notice.Text = F("QueueProgress", saved + failed + 1, jobs.Count, job.Title);
                    // Other entries are inspected just before transfer so signed source URLs stay fresh.
                    var freshPreview = row == previewRow && DateTimeOffset.UtcNow - inspectedAt < TimeSpan.FromMinutes(5);
                    var media = freshPreview && details != null ? details : await Downloader.InspectDetailsAsync(job.Url, cts.Token);
                    error = "OptionsUnavailable";
                    var (option, caption, captionsMissing) = settings.SelectOptions(media, jobs.Count > 1)
                        ?? throw new InvalidOperationException();
                    error = "SaveError";
                    Directory.CreateDirectory(job.Folder);
                    var path = OutputFile.NewPath(job.Folder, media.Title, option.Extension, caption is not null);
                    job = job with { Title = media.Title, State = JobState.Saving, Path = path,
                        Settings = settings with { Quality = option.Quality }, CaptionsMissing = captionsMissing };
                    history.Write(job);
                    var progress = new Progress<double>(value => { if (operation == cts && activeJob == job.Id) Transfer.Progress = value; });
                    activeJob = job.Id;
                    Task Save() => Downloader.SaveWithDetailsAsync(media, option, path, caption, progress, cts.Token);
                    var prior = FreeAllowance.Limit - (allowance.Remaining() ?? FreeAllowance.Limit);
                    if (subscription.Active) await Save();
                    else if (!await allowance.TrySaveAsync(path, Save))
                    {
                        history.Write(job with { State = JobState.Cancelled, Path = null });
                        SetNotice("SelectFewer", true);
                        return;
                    }
                    saved++;
                    if (captionsMissing) missingCaptions++;
                    row.Selected = false;
                    row.UnfinishedJob = null;
                    offerRating |= rating.RecordSuccess(prior);
                    history.Write(job with { State = JobState.Saved });
                    if (jobs.Count == 1) await ShowSavedFileAsync(path);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                { history.Write(job with { State = JobState.Cancelled, Path = null }); throw; }
                catch (Exception) when (!row.Selected)
                {
                    // The file is already committed. The saving journal also recovers this entry.
                    SetNotice("HistoryError", true);
                }
                catch (Exception)
                {
                    failed++;
                    history.Write(job with { State = JobState.Failed, Path = null, ErrorKey = error });
                    if (jobs.Count == 1) SetNotice(error, true);
                }
                finally { activeJob = null; }
            }
            if (jobs.Count > 1)
            {
                Notice.Text = F("BatchResult", saved, failed);
                if (missingCaptions > 0) Notice.Text += " · " + F("BatchMissingCaptions", missingCaptions);
                noticeKey = null;
                Notice.IsVisible = true;
                SemanticScreenReader.Default.Announce(Notice.Text);
            }
        }
        finally
        {
            try { history.CancelUnstarted(jobs.Skip(started).Select(item => item.Job)); }
            finally { foreach (var lease in leases) lease.Dispose(); }
            retryJob = null;
            selectedCount = rows.Count(r => r.Selected);
            if (rows.Count > 1) QueueCount.Text = SelectionSummary();
            Rights.IsChecked = false;
            if (offerRating)
            {
                if (await DisplayAlertAsync(T("RateApp"), T("RatePrompt"), T("RateApp"), T("NotNow")))
                    await SettingsPage.RateAsync(this, storeFeatures);
            }
        }
    }

    private Guid? activeJob;
}
