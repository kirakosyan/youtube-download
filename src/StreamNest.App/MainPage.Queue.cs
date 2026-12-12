using StreamNest.App.Services;
using StreamNest.Core;

namespace StreamNest.App;

public partial class MainPage
{
    private readonly DownloadLinks links = new();
    private readonly DownloadHistory history = new(AppState.Directory);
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
    private List<string> qualityValues = [];
    private string? QualityValue => qualityValues.ElementAtOrDefault(Qualities.SelectedIndex);
    private static string F(string key, params object[] values) => string.Format(Strings.Regional, T(key), values);

    private string SelectionSummary()
    {
        var estimate = BatchEstimate.For(rows);
        var count = FormatSelection(estimate.Count, allowance.GetStatus().Remaining);
        if (estimate.KnownSizes == 0) return count;
        return count + "  ·  " + (estimate.KnownSizes == estimate.Count ? F("BatchSize", FormatSize(estimate.Bytes)) :
            F("PartialSize", FormatSize(estimate.Bytes), estimate.KnownSizes, estimate.Count));
    }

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
        StopBatchInspection();
        using var lookup = new CancellationTokenSource();
        operation = lookup;
        UpdateControls();
        try
        {
            var saved = await Task.Run(() => history.Read().Where(j => j.Settings.Kind == kind && j.Completed && File.Exists(j.Path))
                .Select(j => j.Url).ToHashSet());
            foreach (var row in rows) row.PreviouslySaved = saved.Contains(row.Url);
        }
        catch (Exception) { SetNotice("HistoryError", true); }
        finally { operation = null; UpdateControls(); }
        if (lookup.IsCancellationRequested) { StartBatchInspection(); return; }
        var page = new SelectionPage(rows, SelectionSummary, subscription.Active ? null : allowance.GetStatus().Remaining);
        page.Disappearing += async (_, _) =>
        {
            Rights.IsChecked = false;
            StopBatchInspection();
            RefreshSelection();
            await InspectSelectionAsync(SelectedSettings);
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
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { SetNotice("Cancelled"); }
        catch (Exception ex) { SetNotice(TransferPolicy.ErrorKey(ex, "InspectError"), true); }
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
        try
        {
            try { media = await Downloader.InspectDetailsAsync(row.Url, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested && TransferPolicy.Transient(ex))
            {
                Downloader.InvalidatePreview(row.Url);
                await Task.Delay(1200, ct);
                media = await Downloader.InspectDetailsAsync(row.Url, ct);
            }
        }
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
                else if (details is not null)
                {
                    var choice = SelectedSettings;
                    if (choice is not null && choice.Format.Equals(choice.Quality, StringComparison.OrdinalIgnoreCase) &&
                        !qualityExplicit) choice = choice with { Quality = "" };
                    PopulatePreview(choice);
                    UpdateControls();
                }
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
        details = BatchEstimate.Combine(previewRow?.Media ?? details, rows);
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
            Tracks.IsVisible = LanguagePanel.IsVisible || CaptionPanel.IsVisible;
            Grid.SetColumn(CaptionPanel, LanguagePanel.IsVisible ? 1 : 0);
            Grid.SetColumnSpan(CaptionPanel, LanguagePanel.IsVisible ? 1 : 2);
            Grid.SetColumnSpan(LanguagePanel, CaptionPanel.IsVisible ? 1 : 2);
            var cover = selectedCount == 1 ? details.Cover : null;
            Artwork.IsVisible = cover is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 } &&
                (previewRow?.Provider != "YouTube" || cover.Host.EndsWith(".ytimg.com", StringComparison.Ordinal) ||
                cover.Host is "img.youtube.com" or "ytimg.com");
            if (!Artwork.IsVisible) Cover.Source = null;
            else if ((Cover.Source as UriImageSource)?.Uri != cover)
                Cover.Source = new UriImageSource { Uri = cover, CachingEnabled = false };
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
        var preferred = preferredFormat ?? AppState.Get("format-" + kind, kind == MediaKind.Audio ? "M4A" : "MP4");
        Formats.ItemsSource = formats;
        Formats.SelectedItem = formats.FirstOrDefault(x => x.Equals(preferred, StringComparison.OrdinalIgnoreCase)) ?? formats.FirstOrDefault();
        ListQualities(preferredQuality);
    }

    private void AudioLanguageChanged(object? sender, EventArgs e)
    {
        if (populating || details is null) return;
        populating = true;
        try { SetFormats(Formats.SelectedItem as string, QualityValue); }
        finally { populating = false; }
        UpdateControls();
    }

    private void FormatChanged(object? sender, EventArgs e)
    {
        if (populating || Formats.SelectedItem is not string format) return;
        AppState.Set("format-" + kind, format);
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
        if (isM4a && m4aTargetQuality is not null && !m4aTargetQuality.Equals("m4a", StringComparison.OrdinalIgnoreCase))
            preferred = m4aTargetQuality;
        preferred ??= AppState.Get($"quality-{kind}-{format}", "");
        var (choices, selected) = DownloadSettings.QualityChoices(options, kind, format ?? "", preferred, selectedCount > 1);
        // A single-file picker displays the actual track. Keep the target for later batch selections.
        if (isM4a && selected is not null)
            m4aTargetQuality = selectedCount > 1 || preferred.Length == 0 ? selected : preferred;
        qualityValues = choices;
        Qualities.ItemsSource = choices.Select(value =>
            value.Equals(format, StringComparison.OrdinalIgnoreCase) ? T("Original") : value).ToList();
        Qualities.SelectedIndex = selected is null ? -1 : choices.IndexOf(selected);
        UpdateSize();
    }

    private bool qualityExplicit;

    private void QualityChanged(object? sender, EventArgs e)
    {
        if (populating || QualityValue is not string quality) return;
        qualityExplicit = true;
        if (DownloadSettings.IsM4a(kind, Formats.SelectedItem as string)) m4aTargetQuality = quality;
        AppState.Set($"quality-{kind}-{Formats.SelectedItem}", quality);
        UpdateSize();
        UpdateControls();
    }

    private DownloadSettings? SelectedSettings
    {
        get
        {
            if (Formats.SelectedItem is not string format || QualityValue is not string quality) return null;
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
            var parts = new List<string> { row.Provider };
            if (row.Media is { Author.Length: > 0 } media) parts.Add(media.Author);
            if (row.Duration is { } duration) parts.Add(FormatDuration(duration));
            if (option is not null) parts.Add(option.Quality.Equals(option.Extension, StringComparison.OrdinalIgnoreCase) ? T("Original") : option.Quality);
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
            var bits = new List<string> { previewRow?.Provider ?? "", details.Author };
            if (previewRow?.Duration is { } duration) bits.Add(FormatDuration(duration));
            if (details.Chapters.Count > 0 && kind == MediaKind.Audio) bits.Add(F("ChapterCount", details.Chapters.Count));
            MediaByline.Text = string.Join("  ·  ", bits);
            PreviewSize.Text = previewRow?.EstimatedBytes is long bytes ? F("EstimatedSize", FormatSize(bytes)) : "";
        }
        MediaByline.IsVisible = MediaByline.Text.Length > 0;
        PreviewSize.IsVisible = PreviewSize.Text.Length > 0;
    }

    private static string FormatSize(long bytes) => bytes >= 1_000_000_000
        ? string.Format(Strings.Regional, "{0:0.#} GB", bytes / 1_000_000_000d)
        : string.Format(Strings.Regional, "{0:0.#} MB", bytes / 1_000_000d);

    private static string FormatDuration(TimeSpan duration) => duration.TotalHours >= 1
        ? string.Format(Strings.Regional, "{0}:{1:00}:{2:00}", (long)duration.TotalHours, duration.Minutes, duration.Seconds)
        : duration.ToString(@"m\:ss", Strings.Regional);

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

            var existing = await Task.Run(() => history.Read().Where(job =>
                TransferPolicy.SavedInFormat(job, settings)).Select(j => j.Url).ToHashSet());
            var duplicates = selection.Count(row => existing.Contains(row.Url));
            if (duplicates > 0 && !await DisplayAlertAsync(T("AlreadySaved"), F("Duplicates", duplicates),
                T("Again"), T("Cancel"))) return;
            cts.Token.ThrowIfCancellationRequested();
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
                    TransferDetail.IsVisible = true;
                    TransferDetail.Text = T("Inspecting");
                    var prior = FreeAllowance.Limit - (allowance.GetStatus().Remaining ?? FreeAllowance.Limit);
                    for (var attempt = 0; ; attempt++)
                    {
                        try
                        {
                            error = "InspectError";
                            var media = attempt == 0 && row.Media is { } cached &&
                                DateTimeOffset.UtcNow - row.InspectedAt < TimeSpan.FromMinutes(5)
                                ? cached : await Downloader.InspectDetailsAsync(job.Url, cts.Token);
                            if (!ReferenceEquals(media, row.Media)) row.SetMedia(media);
                            error = "OptionsUnavailable";
                            var (option, caption, missing) = settings.SelectOptions(media, jobs.Count > 1)
                                ?? throw new InvalidOperationException();
                            error = "SaveError";
                            Directory.CreateDirectory(job.Folder);
                            var path = OutputFile.NewPath(job.Folder, media.SuggestedFileNameStem, option.Extension, caption is not null);
                            job = job with { Title = media.Title, State = JobState.Saving, Path = path, Receipt = null,
                                Settings = settings with { Quality = option.Quality }, CaptionsMissing = missing };
                            history.Write(job);
                            var run = Guid.NewGuid();
                            activeJob = run;
                            Task Save(Action<FileReceipt>? record) => SaveFileAsync(media, option, caption, path, run, receipt =>
                            {
                                job = job with { Receipt = receipt };
                                history.Write(job);
                                record?.Invoke(receipt);
                            }, cts.Token);
                            if (subscription.Active) await Save(null);
                            else if (!await allowance.TrySaveAsync(path, Save))
                            {
                                history.Write(job with { State = JobState.Cancelled, Path = null });
                                SetNotice("LimitReached", true);
                                return;
                            }
                            break;
                        }
                        catch (Exception ex) when (attempt == 0 && !cts.IsCancellationRequested && TransferPolicy.Transient(ex))
                        {
                            activeJob = null;
                            Transfer.Progress = 0;
                            Downloader.InvalidatePreview(job.Url);
                            TransferDetail.Text = T("Retrying");
                            await Task.Delay(1200, cts.Token);
                        }
                    }
                    saved++;
                    if (job.CaptionsMissing) missingCaptions++;
                    row.Selected = false;
                    selectedCount--;
                    UpdateDownloadControls();
                    row.UnfinishedJob = null;
                    offerRating |= rating.RecordSuccess(prior);
                    history.Write(job with { State = JobState.Saved });
                    if (jobs.Count == 1) await ShowSavedFileAsync(job.Path!);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                { history.Write(job with { State = JobState.Cancelled, Path = null }); throw; }
                catch (Exception) when (!row.Selected)
                {
                    // The file is already committed. The saving journal also recovers this entry.
                    SetNotice("HistoryError", true);
                }
                catch (Exception ex)
                {
                    error = TransferPolicy.ErrorKey(ex, error);
                    failed++;
                    history.Write(job with { State = JobState.Failed, Path = null, ErrorKey = error });
                    if (jobs.Count == 1) SetNotice(error, true);
                }
                finally { activeJob = null; }
            }
            if (jobs.Count > 1)
            {
                result = (saved, failed, missingCaptions);
                ShowResult();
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
                if (details is not null) PopulatePreview(settings);
                StartBatchInspection();
            }
            Rights.IsChecked = false;
            if (offerRating && failed == 0 && missingCaptions == 0 && saved == selection.Count && !cts.IsCancellationRequested)
            {
                if (await DisplayAlertAsync(T("RateApp"), T("RatePrompt"), T("RateApp"), T("NotNow")))
                    await SettingsPage.RateAsync(this, storeFeatures);
            }
        }
    }

    private async Task SaveFileAsync(MediaDetails media, DownloadOption option, CaptionChoice? caption, string path,
        Guid run, Action<FileReceipt> record, CancellationToken token)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var total = option.SourceBytes + (option.Soundtrack?.Size.Bytes ?? 0);
        var limit = option.RequiresProcessing ? 0.94 * 0.9 : 0.94;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        idle.CancelAfter(TimeSpan.FromSeconds(60));
        long lastUpdate = -200;
        var progress = new TransferProgress(value =>
        {
            // Conversion and hashing are local operations with no network deadline.
            idle.CancelAfter(value >= limit - 0.000001 ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(60));
            var ms = watch.ElapsedMilliseconds;
            if (ms - lastUpdate < 150 && value < limit) return;
            lastUpdate = ms;
            Dispatcher.Dispatch(() =>
            {
                if (activeJob != run) return;
                Transfer.Progress = value;
                var fraction = Math.Min(1, value / limit);
                TransferDetail.Text = value >= 0.94 ? T("Finalizing") : value >= limit - 0.000001 ? T("Converting") :
                    total > 0 ? fraction.ToString("P0", Strings.Regional) : T("Saving");
                if (value < limit && total > 0 && fraction > 0 && ms > 500)
                {
                    var bytes = (long)(total.Value * fraction);
                    var remaining = TimeSpan.FromSeconds(Math.Min(864000, ms * (1 / fraction - 1) / 1000));
                    TransferDetail.Text += $"  ·  {FormatSize(bytes)} / {FormatSize(total.Value)}  ·  " +
                        $"{FormatSize((long)(bytes * 1000d / ms))}/s  ·  ~{FormatDuration(remaining)}";
                }
            });
        });
        try
        {
            await Downloader.SaveJournaledAsync(media, option, path, caption, progress, async (stage, ct) =>
            {
                progress.Report(0.96);
                record(await FileReceipt.CaptureAsync(stage, ct).ConfigureAwait(false));
            }, idle.Token);
        }
        catch (OperationCanceledException ex) when (idle.IsCancellationRequested && !token.IsCancellationRequested)
        { throw new TimeoutException("Transfer stalled.", ex); }
    }

    private sealed class TransferProgress(Action<double> update) : IProgress<double>
    {
        public void Report(double value) => update(value);
    }

    private void ShowResult()
    {
        if (result is not { } summary) return;
        noticeKey = null;
        Notice.Text = F("BatchResult", summary.Saved, summary.Failed);
        if (summary.Missing > 0) Notice.Text += " · " + F("BatchMissingCaptions", summary.Missing);
        Notice.SetDynamicResource(Label.TextColorProperty, summary.Failed > 0 ? "ErrorInk" : "NoticeInk");
        Notice.IsVisible = true;
    }

    private Guid? activeJob;
}
