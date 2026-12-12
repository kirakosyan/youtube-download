using YoutubeExplode.Videos.Streams;

namespace StreamNest.Core;

public abstract partial class MediaDownloader
{
    /// <summary>Inspect preview metadata, alternative audio tracks and available video subtitles.</summary>
    public async Task<MediaDetails> InspectDetailsAsync(string link, CancellationToken cancellationToken = default)
    {
        if (TikTokLink.Parse(link) is { } post)
            return await TikTok.InspectAsync(post, kind, CanProcess, cancellationToken).ConfigureAwait(false);
        if (InstagramLink.Parse(link) is { } reel)
            return await Instagram.InspectAsync(reel, kind, CanProcess, cancellationToken).ConfigureAwait(false);
        var id = YouTubeLink.GetVideoId(link);
        var manifestTask = ReadManifestAsync(id, cancellationToken);
        var metadataTask = ReadDetailsAsync(id, cancellationToken);
        var captionsTask = kind == MediaKind.Video ? ReadCaptionsAsync(id, cancellationToken) :
            Task.FromResult<IReadOnlyList<CaptionChoice>>([]);
        await Task.WhenAll(manifestTask, metadataTask, captionsTask).ConfigureAwait(false);
        var manifest = await manifestTask.ConfigureAwait(false);
        var info = await metadataTask.ConfigureAwait(false);
        var defaults = GetOptions(manifest).ToArray();
        var languages = LanguageOptions(manifest);
        return info with { Options = defaults, AllAudioLanguages = languages.Count > 0 ? languages : defaults,
            Captions = await captionsTask.ConfigureAwait(false) };
    }

    internal IReadOnlyList<DownloadOption> LanguageOptions(StreamManifest manifest)
    {
        var languages = manifest.Streams.OfType<IAudioStreamInfo>()
            .Select(s => s.AudioLanguage?.Code).Where(code => code is not null).Distinct().ToArray();
        return languages.SelectMany(code => GetOptions(new StreamManifest(manifest.Streams
            .Where(s => s is not IAudioStreamInfo track || track.AudioLanguage?.Code == code).ToArray()))).ToArray();
    }

    private async Task<StreamManifest> ReadManifestAsync(string id, CancellationToken ct)
    {
        try { return await client.Videos.Streams.GetManifestAsync(id, ct).ConfigureAwait(false); }
        catch (HttpRequestException ex) when (!ct.IsCancellationRequested &&
            (ex.StatusCode == System.Net.HttpStatusCode.Forbidden || ex.StatusCode is null || (int)ex.StatusCode >= 500))
        {
            // A newly issued CDN URL can expire during the provider's size probe.
            await Task.Delay(400, ct).ConfigureAwait(false);
            return await client.Videos.Streams.GetManifestAsync(id, ct).ConfigureAwait(false);
        }
    }

    private async Task<MediaDetails> ReadDetailsAsync(string id, CancellationToken ct)
    {
        try
        {
            var video = await client.Videos.GetAsync(id, ct).ConfigureAwait(false);
            var covers = video.Thumbnails.OrderByDescending(t => t.Resolution.Width)
                .Select(t => Uri.TryCreate(t.Url, UriKind.Absolute, out var uri) ? uri : null)
                .OfType<Uri>().Distinct().ToArray();
            return new(video.Title, video.Author.ChannelTitle, [])
            {
                Duration = video.Duration,
                Chapters = VideoChapters.FromDescription(video.Description, video.Duration),
                Cover = covers.FirstOrDefault(),
                AlternateCovers = covers.Skip(1).ToArray()
            };
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Some public videos support streams and oEmbed even when watch-page details are unavailable.
            var fallback = await PublicVideoMetadata.GetAsync(MetadataHttp, id, GetWatchMetadataAsync, ct).ConfigureAwait(false);
            return new(fallback.Title, fallback.Author, []) { Cover = fallback.Thumbnail };
        }
    }

    private async Task<IReadOnlyList<CaptionChoice>> ReadCaptionsAsync(string id, CancellationToken ct)
    {
        try
        {
            var manifest = await client.Videos.ClosedCaptions.GetManifestAsync(id, ct).ConfigureAwait(false);
            return manifest.Tracks.Select(t => new CaptionChoice(t)).ToArray();
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return []; }
    }

    /// <summary>Save media with optional creator chapters/artwork or a selected SRT sidecar.</summary>
    public Task SaveWithDetailsAsync(MediaDetails details, DownloadOption option, string destination,
        CaptionChoice? caption = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        SaveJournaledAsync(details, option, destination, caption, progress, null, cancellationToken);

    internal async Task SaveJournaledAsync(MediaDetails details, DownloadOption option, string destination,
        CaptionChoice? caption, IProgress<double>? progress, Func<string, CancellationToken, Task>? beforeCommit,
        CancellationToken cancellationToken)
    {
        Validate(option);
        if (!details.Options.Contains(option) && !details.AllAudioLanguages.Contains(option))
            throw new ArgumentException("Select an option from these media details.", nameof(option));
        if (caption is not null && (kind != MediaKind.Video || !details.Captions.Contains(caption)))
            throw new ArgumentException("Select a caption from this video.", nameof(caption));
        if (caption?.WebSource is not null && processor is null)
            throw new InvalidOperationException("FFmpeg is required to convert WebVTT captions to SRT.");
        var tagAudio = kind == MediaKind.Audio && processor is not null && option.Extension is "m4a" or "mp3";
        if (!tagAudio && caption is null && beforeCommit is null)
        {
            await SaveAsync(option, destination, progress, cancellationToken).ConfigureAwait(false);
            return;
        }

        var path = Path.GetFullPath(destination);
        var sidecar = Path.ChangeExtension(path, ".srt");
        if (File.Exists(path) || (caption is not null && File.Exists(sidecar)))
            throw new IOException("The destination already exists.");
        var staging = Directory.CreateTempSubdirectory("streamnest-");
        // Stage final files beside the destination so publication is a same-volume rename.
        var prefix = Path.Combine(Path.GetDirectoryName(path)!, ".streamnest-" + Guid.NewGuid().ToString("N"));
        var media = prefix + "." + option.Extension;
        var subtitles = prefix + ".srt";
        var committedCaptions = false;
        var completed = false;
        try
        {
            var raw = tagAudio ? Path.Combine(staging.FullName, "audio." + option.Extension) : media;
            await WriteFileAsync(option, raw, new ScaledProgress(progress, 0, 0.94), cancellationToken).ConfigureAwait(false);
            if (tagAudio)
            {
                var cover = await FetchArtworkAsync(MetadataHttp, details, staging.FullName, cancellationToken,
                    option.WebSource is { } asset ? (url, ct) => asset.Client.OpenAssetAsync(asset with { Url = url }, HttpMethod.Get, ct) : null)
                    .ConfigureAwait(false);
                try
                {
                    await MediaProcessor.TagAudioAsync(processor!, raw, details, cover, media, staging.FullName, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (IOException) when (cover is not null && !cancellationToken.IsCancellationRequested)
                {
                    // A thumbnail endpoint can return a success response containing an unreadable image.
                    File.Delete(media);
                    await MediaProcessor.TagAudioAsync(processor!, raw, details, null, media, staging.FullName, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            if (caption is not null)
                await SaveCaptionsAsync(caption, subtitles, staging.FullName, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (beforeCommit is not null)
                await beforeCommit(media, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (caption is not null) { File.Move(subtitles, sidecar); committedCaptions = true; }
            File.Move(media, path);
            completed = true;
            committedCaptions = false;
            progress?.Report(1);
        }
        finally
        {
            if (committedCaptions) File.Delete(sidecar);
            File.Delete(media);
            File.Delete(subtitles);
            try { staging.Delete(true); }
            catch (IOException) when (completed) { /* Media and sidecar are already published. */ }
            catch (UnauthorizedAccessException) when (completed) { }
        }
    }

    private async Task SaveCaptionsAsync(CaptionChoice caption, string subtitles, string directory, CancellationToken ct)
    {
        if (caption.WebSource is { } asset)
        {
            var vtt = Path.Combine(directory, "captions.vtt");
            using var response = await asset.Client.OpenAssetAsync(asset, HttpMethod.Get, ct).ConfigureAwait(false);
            if (!await WriteSideFileAsync(response, vtt, ct).ConfigureAwait(false))
                throw new IOException("The selected captions could not be downloaded.");
            await MediaProcessor.ExecuteAsync(processor!, ["-f", "webvtt", "-i", vtt, "-c:s", "srt", subtitles], ct).ConfigureAwait(false);
            if (new FileInfo(subtitles).Length == 0) throw new IOException("The selected caption track is empty.");
        }
        else
        {
            var track = await client.Videos.ClosedCaptions.GetAsync(caption.Track!, ct).ConfigureAwait(false);
            await CaptionFile.WriteAsync(subtitles, track.Captions, ct).ConfigureAwait(false);
        }
    }

    internal static async Task<string?> FetchArtworkAsync(HttpClient http, MediaDetails details, string directory, CancellationToken ct,
        Func<Uri, CancellationToken, Task<HttpResponseMessage>>? openAsset = null)
    {
        ct.ThrowIfCancellationRequested();
        if (details.Cover is null) return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(10));
        foreach (var uri in details.AlternateCovers.Prepend(details.Cover).Distinct())
        {
            ct.ThrowIfCancellationRequested();
            if (budget.IsCancellationRequested) break;
            if (openAsset is null && (!uri.IsAbsoluteUri || uri.Scheme != "https" || !(uri.Host.EndsWith(".ytimg.com", StringComparison.OrdinalIgnoreCase) ||
                uri.Host == "img.youtube.com"))) continue;
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            attempt.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                using var response = openAsset is null
                    ? await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, attempt.Token).ConfigureAwait(false)
                    : await openAsset(uri, attempt.Token).ConfigureAwait(false);
                var path = Path.Combine(directory, "cover");
                if (await WriteSideFileAsync(response, path, attempt.Token).ConfigureAwait(false)) return path;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is
                HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException) { }
        }
        ct.ThrowIfCancellationRequested();
        return null;
    }

    private static async Task<bool> WriteSideFileAsync(HttpResponseMessage response, string path, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode) return false;
        const int maximumBytes = 8 * 1024 * 1024;
        if (response.Content.Headers.ContentLength > maximumBytes) return false;
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var output = File.Create(path);
        var buffer = new byte[81920];
        int read;
        while ((read = await NetworkRead.ReadAsync(input, buffer, ct).ConfigureAwait(false)) != 0)
        {
            if (output.Length + read > maximumBytes) return false;
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        return output.Length > 0;
    }
}
