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
    private CancellationTokenSource? batchInspection;
    private List<QueueRow> previewScope = [];
    private int selectedCount;
    private bool instagramRateLimited;
    private string? m4aTargetQuality;
    private static string F(string key, params object[] values) => string.Format(Strings.Culture, T(key), values);

    private string SelectionSummary() => FormatSelection(rows.Count(r => r.Selected), allowance.GetStatus().Remaining);

    private string FormatSelection(int count, int? remaining) =>
        subscription.Active || remaining is not int left
            ? F("SelectedCount", count) : F("SelectedFree", count, left);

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
            StopBatchInspection();
            RefreshSelection();
            if (previewRow?.Selected != true)
                await InspectSelectionAsync(SelectedSettings);
            else
            {
                populating = true;
                try { ListQualities(Qualities.SelectedItem as string); }
                finally { populating = false; }
                StartBatchInspection();
            }
            UpdateControls();
        };
        await Navigation.PushModalAsync(page);
    }

    private async Task InspectSelectionAsync(DownloadSettings? preferred)
    {
        using var cts = new CancellationTokenSource();
        operation = cts;
        UpdateControls();
        try { await LoadPreviewAsync(cts.Token, preferred); }
        catch (OperationCanceledException) { SetNotice("Cancelled"); }
        catch (Exception) { SetNotice("InspectError", true); }
        finally { operation = null; UpdateControls(); }
    }

    private async Task LoadPreviewAsync(CancellationToken ct, DownloadSettings? preferred = null)
    {
        details = null;
        previewRow = null;
        OptionsCard.IsVisible = false;
        if (selectedCount == 0) { ClearNotice(); return; }
        SetNotice("Inspecting");
        for (var index = 0; index < previewScope.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var item = previewScope[index];
            if (item.NeedsPreview)
                await InspectRowAsync(item, ct, tolerateFailure: selectedCount > 1);
            if (item.Media is not { Options.Count: > 0 } media) continue;
            details = media;
            previewRow = item;
            PopulatePreview(preferred);
            ClearNotice();
            StartBatchInspection(previewScope.Skip(index + 1));
            return;
        }
        SetNotice(selectedCount > previewScope.Count || (instagramRateLimited && selectedCount > 1) ? "ChooseOtherPreviewItems" : "NoFormats", true);
    }

    private void RefreshSelection()
    {
        var selected = rows.Where(row => row.Selected).ToList();
        previewScope = BatchEstimate.AutomaticPreview(selected);
        selectedCount = selected.Count;
        QueueCount.Text = SelectionSummary();
        BatchFiles.ItemsSource = selectedCount > 1 ? selected : null;
        BatchFiles.IsVisible = selectedCount > 1;
    }

    private async Task InspectRowAsync(QueueRow row, CancellationToken ct, bool tolerateFailure)
    {
        if (tolerateFailure && instagramRateLimited && row.IsInstagram) return;
        MediaDetails? media;
        try { media = await Downloader.InspectDetailsAsync(row.Url, ct); }
        catch (HttpRequestException ex) when (tolerateFailure && !ct.IsCancellationRequested && row.IsInstagram &&
            ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests) { instagramRateLimited = true; media = null; }
        catch (Exception) when (tolerateFailure) { media = null; }
        ct.ThrowIfCancellationRequested();
        row.SetMedia(media);
    }

    private void StopBatchInspection()
    {
        batchInspection?.Cancel();
        batchInspection = null;
    }

    private void StartBatchInspection(IEnumerable<QueueRow>? candidates = null)
    {
        StopBatchInspection();
        if (selectedCount == 0 || (selectedCount == 1 && details is not null)) return;
        var pending = (candidates ?? previewScope).Where(row => row.NeedsPreview).ToArray();
        if (pending.Length == 0) return;
        var cts = new CancellationTokenSource();
        batchInspection = cts;
        _ = InspectBatchAsync(pending, cts);
    }

    private async Task InspectBatchAsync(QueueRow[] pending, CancellationTokenSource cts)
    {
        try
        {
            // Limit concurrent source requests. The selectors and download button stay usable during inspection.
            foreach (var group in pending.Chunk(3))
            {
                cts.Token.ThrowIfCancellationRequested();
                await Task.WhenAll(group.Select(row => InspectRowAsync(row, cts.Token, tolerateFailure: true)));
                cts.Token.ThrowIfCancellationRequested();
                if (details is null && group.FirstOrDefault(row => row.Selected && row.Media is { Options.Count: > 0 }) is { } first)
                {
                    previewRow = first;
                    details = first.Media;
                    PopulatePreview();
                    UpdateControls();
                }
                else UpdateSize(group);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        finally
        {
            if (batchInspection == cts) batchInspection = null;
            cts.Dispose();
        }
    }

    private void PopulatePreview(DownloadSettings? preferred = null)
    {
        if (details is null) return;
        previewCulture = Strings.Culture.Name;
        populating = true;
        try
        {
            preferred ??= retryJob?.Settings;
            var languages = details.AllAudioLanguages.Where(o => o.AudioLanguageCode != null).DistinctBy(o => o.AudioLanguageCode).ToList();
            languageCodes = [null, .. languages.Select(o => o.AudioLanguageCode)];
            AudioLanguages.ItemsSource = new[] { T("SourceDefault") }.Concat(languages.Select(o => o.AudioLanguageName)).ToList();
            AudioLanguages.SelectedIndex = Math.Max(0, languageCodes.IndexOf(preferred?.AudioLanguage));
            LanguagePanel.IsVisible = languages.Count > 0 && (rows.Count > 1 || languages.Count > 1 ||
                languages[0].AudioLanguageCode != details.Options[0].AudioLanguageCode);
            CaptionPicker.ItemsSource = new[] { T("CaptionOff") }.Concat(details.Captions.Select(x =>
                x.IsAutomatic ? F("AutoCaption", x.Name) : x.Name)).ToList();
            CaptionPicker.SelectedIndex = preferred?.CaptionCode is null ? 0 : 1 + details.Captions.ToList()
                .FindIndex(x => x.Code == preferred.CaptionCode && x.IsAutomatic == preferred.AutomaticCaption);
            CaptionPanel.IsVisible = kind == MediaKind.Video && details.Captions.Count > 0;
            SetFormats(preferred?.Format, preferred?.Quality);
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
        try { SetFormats(Formats.SelectedItem as string, Qualities.SelectedItem as string); }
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
        var isM4a = DownloadSettings.IsM4a(kind, format);
        if (isM4a) preferred = m4aTargetQuality ?? preferred;
        preferred ??= Preferences.Default.Get($"quality-{kind}-{format}", "");
        var (choices, selected) = DownloadSettings.QualityChoices(options, kind, format ?? "", preferred, selectedCount > 1);
        // A single-file picker displays the actual track. Keep the target for later batch selections.
        if (isM4a && selected is not null)
            m4aTargetQuality = selectedCount > 1 || preferred.Length == 0 ? selected : preferred;
        Qualities.ItemsSource = choices;
        Qualities.SelectedItem = selected;
        UpdateSize();
    }

    private void QualityChanged(object? sender, EventArgs e)
    {
        if (populating || Qualities.SelectedItem is not string quality) return;
        if (DownloadSettings.IsM4a(kind, Formats.SelectedItem as string)) m4aTargetQuality = quality;
        Preferences.Default.Set($"quality-{kind}-{Formats.SelectedItem}", quality);
        UpdateSize();
        UpdateControls();
    }

    private DownloadSettings? SelectedSettings
    {
        get
        {
            if (Formats.SelectedItem is not string format || Qualities.SelectedItem is not string quality) return null;
            var caption = CaptionPicker.SelectedIndex > 0 ? details?.Captions.ElementAtOrDefault(CaptionPicker.SelectedIndex - 1) : null;
            return new(kind, format.ToLowerInvariant(), quality, ChosenLanguage, caption?.Code, caption?.IsAutomatic ?? false);
        }
    }

    private void UpdateSize(IEnumerable<QueueRow>? changed = null)
    {
        if (details is null) return;
        var settings = SelectedSettings;
        foreach (var row in changed ?? rows)
        {
            var option = row.Estimate(settings, isBatch: selectedCount > 1);
            var parts = new List<string>();
            if (row.Media is { Author.Length: > 0 } media) parts.Add(media.Author);
            if (row.Duration is { } duration) parts.Add(FormatDuration(duration));
            if (option is not null) parts.Add(option.Quality);
            var unavailable = option is null && row.Media is not null ? "FormatUnavailable" : "SizeUnavailable";
            parts.Add(row.EstimatedBytes is long size ? FormatSize(size) : row.InspectedAt is null
                ? T(previewScope.Contains(row) ? "EstimatePending" : "SizeNotChecked") : T(unavailable));
            row.PreviewText = string.Join("  ·  ", parts);
        }
        if (selectedCount > 1)
        {
            var total = BatchEstimate.For(rows);
            MediaTitle.Text = T("SelectedFiles");
            var duration = FormatDuration(total.Duration);
            var durationLabel = total.KnownDurations == total.Count ? F("TotalDuration", duration) :
                total.KnownDurations > 0 ? F("PartialDuration", duration, total.KnownDurations, total.Count) : null;
            var hasSourceQuality = settings is not null && rows.Any(row => row.Selected &&
                row.Media?.Options.Any(o => o.Quality.Equals(settings.Format, StringComparison.OrdinalIgnoreCase)) == true);
            var hint = T(hasSourceQuality ? "BatchSourceQuality" :
                DownloadSettings.IsM4a(kind, settings?.Format) ? "BatchM4aQuality" : "BatchQuality");
            MediaByline.Text = durationLabel is null ? hint : durationLabel + "  ·  " + hint;
            PreviewSize.Text = total.KnownSizes == total.Count ? F("BatchSize", FormatSize(total.Bytes)) :
                total.KnownSizes > 0 ? F("PartialSize", FormatSize(total.Bytes), total.KnownSizes, total.Count) :
                T(previewScope.Any(row => row.InspectedAt is null) ? "EstimatePending" : "SizeUnavailable");
        }
        else
        {
            MediaTitle.Text = details.Title;
            var bits = new List<string> { details.Author };
            if (previewRow?.Duration is { } duration) bits.Add(FormatDuration(duration));
            if (details.Chapters.Count > 0 && kind == MediaKind.Audio) bits.Add(F("ChapterCount", details.Chapters.Count));
            MediaByline.Text = string.Join("  ·  ", bits);
            PreviewSize.Text = previewRow?.EstimatedBytes is long bytes ? F("EstimatedSize", FormatSize(bytes)) : "";
        }
        MediaByline.IsVisible = MediaByline.Text.Length > 0;
        PreviewSize.IsVisible = PreviewSize.Text.Length > 0;
    }

    private static string FormatSize(long bytes) => bytes >= 1_000_000_000
        ? string.Format(Strings.Culture, "{0:0.#} GB", bytes / 1_000_000_000d)
        : string.Format(Strings.Culture, "{0:0.#} MB", bytes / 1_000_000d);

    private static string FormatDuration(TimeSpan duration) => duration.TotalHours >= 1
        ? string.Format(Strings.Culture, "{0}:{1:00}:{2:00}", (long)duration.TotalHours, duration.Minutes, duration.Seconds)
        : duration.ToString(@"m\:ss", Strings.Culture);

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
            var remaining = allowance.GetStatus().Remaining;
            if (!subscription.Active && (remaining ?? 0) < selection.Count)
            { SetNotice(remaining is null ? "CounterError" : remaining == 0 ? "LimitReached" : "SelectFewer", true); return; }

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
                    // Only reuse recent manifests because signed stream URLs expire.
                    var media = row.Media is { } cached && DateTimeOffset.UtcNow - row.InspectedAt < TimeSpan.FromMinutes(5)
                        ? cached : await Downloader.InspectDetailsAsync(job.Url, cts.Token);
                    if (!ReferenceEquals(media, row.Media)) row.SetMedia(media);
                    error = "OptionsUnavailable";
                    var (option, caption, captionsMissing) = settings.SelectOptions(media, jobs.Count > 1)
                        ?? throw new InvalidOperationException();
                    error = "SaveError";
                    Directory.CreateDirectory(job.Folder);
                    var path = OutputFile.NewPath(job.Folder, media.SuggestedFileNameStem, option.Extension, caption is not null);
                    job = job with { Title = media.Title, State = JobState.Saving, Path = path,
                        Settings = settings with { Quality = option.Quality }, CaptionsMissing = captionsMissing };
                    history.Write(job);
                    var progress = new Progress<double>(value => { if (operation == cts && activeJob == job.Id) Transfer.Progress = value; });
                    activeJob = job.Id;
                    Task Save() => Downloader.SaveWithDetailsAsync(media, option, path, caption, progress, cts.Token);
                    var prior = FreeAllowance.Limit - (allowance.GetStatus().Remaining ?? FreeAllowance.Limit);
                    if (subscription.Active) await Save();
                    else if (!await allowance.TrySaveAsync(path, Save))
                    {
                        history.Write(job with { State = JobState.Cancelled, Path = null });
                        SetNotice("LimitReached", true);
                        return;
                    }
                    saved++;
                    if (captionsMissing) missingCaptions++;
                    row.Selected = false;
                    selectedCount--;
                    UpdateDownloadControls();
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
            RefreshSelection();
            if (rows.Count > 1)
            {
                previewRow = rows.FirstOrDefault(row => row.Selected && row.Media is { Options.Count: > 0 });
                details = previewRow?.Media;
                OptionsCard.IsVisible = details is not null;
                if (details is not null) PopulatePreview();
                StartBatchInspection();
            }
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
