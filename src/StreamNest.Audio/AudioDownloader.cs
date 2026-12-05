using StreamNest.Core;
using YoutubeExplode.Videos.Streams;

namespace StreamNest.Audio;

public sealed class AudioDownloader(string? ffmpegPath = null) : MediaDownloader(MediaKind.Audio, ffmpegPath)
{
    protected override IEnumerable<DownloadOption> GetOptions(StreamManifest manifest)
    {
        var tracks = AudioStreams(manifest).ToList();
        foreach (var track in tracks.DistinctBy(s => (s.Container.Name, Math.Round(s.Bitrate.KiloBitsPerSecond))))
        {
            var ext = track.Container.Name == "mp4" ? "m4a" : track.Container.Name;
            yield return Option(ext, $"{Math.Round(track.Bitrate.KiloBitsPerSecond)} kb/s", track);
        }
        if (CanProcess && tracks.Count > 0)
            foreach (var rate in new[] { 192, 128, 96 })
                yield return Option("mp3", $"{rate} kb/s", tracks[0], mp3Kbps: rate);
    }
}
