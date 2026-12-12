using YoutubeExplode;
using YoutubeExplode.Videos.Streams;

namespace StreamNest.Core;

public abstract partial class MediaDownloader
{
    private static readonly HttpClient MetadataHttp = new();
    private readonly YoutubeClient client;
    private readonly string? processor;
    private readonly MediaKind kind;
    internal TikTokClient TikTok { get; init; } = TikTokClient.Shared;

    internal InstagramClient Instagram { get; init; } = InstagramClient.Shared;

    protected MediaDownloader(MediaKind kind, string? ffmpegPath)
    {
        this.kind = kind;
        client = new YoutubeClient();
        processor = MediaProcessor.Locate(ffmpegPath);
    }

    protected bool CanProcess => processor is not null;
    protected abstract IEnumerable<DownloadOption> GetOptions(StreamManifest manifest);

    protected DownloadOption Option(string extension, string quality, IStreamInfo source,
        IStreamInfo? soundtrack = null, int? mp3Kbps = null)
        => new(kind, extension, quality, source, soundtrack, mp3Kbps);

    protected static IEnumerable<AudioOnlyStreamInfo> AudioStreams(StreamManifest manifest)
    {
        var tracks = manifest.GetAudioOnlyStreams().ToList();
        var defaults = tracks.Where(s => s.IsAudioLanguageDefault == true).ToList();
        return (defaults.Count > 0 ? defaults : tracks).OrderByDescending(s => s.Bitrate.BitsPerSecond);
    }

    internal void InvalidatePreview(string link)
    {
        if (TikTokLink.Parse(link)?.VideoId is { } videoId) TikTok.Invalidate(videoId);
        if (InstagramLink.Parse(link)?.Shortcode is { } shortcode) Instagram.Invalidate(shortcode);
    }

    public async Task<MediaDetails> InspectAsync(string link, CancellationToken cancellationToken = default)
    {
        if (TikTokLink.Parse(link) is { } post)
            return await TikTok.InspectAsync(post, kind, CanProcess, cancellationToken).ConfigureAwait(false);
        if (InstagramLink.Parse(link) is { } reel)
            return await Instagram.InspectAsync(reel, kind, CanProcess, cancellationToken).ConfigureAwait(false);
        var id = YouTubeLink.GetVideoId(link);
        var metadata = PublicVideoMetadata.GetAsync(MetadataHttp, id, GetWatchMetadataAsync, cancellationToken);
        var streams = client.Videos.Streams.GetManifestAsync(id, cancellationToken).AsTask();
        await Task.WhenAll(metadata, streams).ConfigureAwait(false);
        var video = await metadata.ConfigureAwait(false);
        var manifest = await streams.ConfigureAwait(false);
        return new(video.Title, video.Author, GetOptions(manifest).ToArray());
    }

    private async Task<PublicVideoMetadata> GetWatchMetadataAsync(string id, CancellationToken cancellationToken)
    {
        var video = await client.Videos.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return new(video.Title, video.Author.ChannelTitle);
    }

    public async Task SaveAsync(DownloadOption option, string destination, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Validate(option);
        var path = Path.GetFullPath(destination);
        if (File.Exists(path)) throw new IOException("The destination already exists.");
        var staging = Path.Combine(Path.GetDirectoryName(path)!, $".streamnest-{Guid.NewGuid():N}.{option.Extension}");
        try
        {
            await WriteFileAsync(option, staging, progress, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staging, path);
        }
        finally { File.Delete(staging); }
    }

    public async Task CopyToAsync(DownloadOption option, Stream destination, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Validate(option);
        if (!destination.CanWrite) throw new ArgumentException("A writable stream is required.", nameof(destination));
        if (!option.RequiresProcessing)
        {
            await CopySourceAsync(option, destination, progress, cancellationToken).ConfigureAwait(false);
            return;
        }
        var path = Path.Combine(Path.GetTempPath(), $"streamnest-{Guid.NewGuid():N}.{option.Extension}");
        try
        {
            await WriteFileAsync(option, path, progress, cancellationToken).ConfigureAwait(false);
            await using var file = File.OpenRead(path);
            await file.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        }
        finally { File.Delete(path); }
    }

    private void Validate(DownloadOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (option.Kind != kind) throw new ArgumentException("Use a matching downloader.", nameof(option));
        if (option.RequiresProcessing && processor is null) throw new InvalidOperationException("FFmpeg is required.");
    }

    private async Task WriteFileAsync(DownloadOption option, string path, IProgress<double>? progress, CancellationToken ct)
    {
        if (!option.RequiresProcessing)
        {
            await using var output = File.Create(path);
            await CopySourceAsync(option, output, progress, ct).ConfigureAwait(false);
            return;
        }

        var dir = Directory.CreateTempSubdirectory("streamnest-");
        try
        {
            var first = Path.Combine(dir.FullName, "source." + (option.Source?.Container.Name ?? "mp4"));
            var second = option.Soundtrack is null ? null : Path.Combine(dir.FullName, "sound." + option.Soundtrack.Container.Name);
            var sourceSize = option.SourceBytes.GetValueOrDefault();
            var total = (double)sourceSize + (option.Soundtrack?.Size.Bytes ?? 0);
            var share = second is null ? 0.9 : total > 0 ? 0.9 * sourceSize / total : 0.45;
            await using (var output = File.Create(first))
                await CopySourceAsync(option, output, new ScaledProgress(progress, 0, share), ct).ConfigureAwait(false);
            if (second is not null)
                await client.Videos.Streams.DownloadAsync(option.Soundtrack!, second, new ScaledProgress(progress, share, 0.9 - share), ct).ConfigureAwait(false);
            await MediaProcessor.RunAsync(processor!, first, second, path, option.AudioKbps, ct).ConfigureAwait(false);
            progress?.Report(1);
        }
        finally { dir.Delete(true); }
    }

    private async Task CopySourceAsync(DownloadOption option, Stream output, IProgress<double>? progress, CancellationToken ct)
    {
        if (option.WebSource is { } media)
            await media.Client.CopyVideoAsync(media, output, progress, ct).ConfigureAwait(false);
        else
            await client.Videos.Streams.CopyToAsync(option.Source!, output, progress, ct).ConfigureAwait(false);
    }

    private sealed class ScaledProgress(IProgress<double>? target, double start, double span) : IProgress<double>
    {
        public void Report(double value) => target?.Report(start + span * Math.Clamp(value, 0, 1));
    }
}
