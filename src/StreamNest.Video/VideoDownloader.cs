using StreamNest.Core;
using YoutubeExplode.Videos.Streams;

namespace StreamNest.Video;

public sealed class VideoDownloader(string? ffmpegPath = null) : MediaDownloader(MediaKind.Video, ffmpegPath)
{
    protected override IEnumerable<DownloadOption> GetOptions(StreamManifest manifest)
    {
        var audio = AudioStreams(manifest).ToList();
        var options = new List<(int Height, int Rate, DownloadOption Option)>();
        if (CanProcess)
        {
            foreach (var track in manifest.GetVideoOnlyStreams().OrderByDescending(s => s.Bitrate.BitsPerSecond))
            {
                var sound = audio.FirstOrDefault(s => s.Container == track.Container);
                if (sound is not null)
                    options.Add((track.VideoQuality.MaxHeight, track.VideoQuality.Framerate,
                        Option(track.Container.Name, track.VideoQuality.Label, track, sound)));
            }
        }
        foreach (var muxed in manifest.GetMuxedStreams())
            options.Add((muxed.VideoQuality.MaxHeight, muxed.VideoQuality.Framerate,
                Option(muxed.Container.Name, muxed.VideoQuality.Label, muxed)));
        return options.OrderByDescending(x => x.Height).ThenByDescending(x => x.Rate)
            .ThenBy(x => x.Option.Extension == "mp4" ? 0 : 1)
            .Select(x => x.Option).DistinctBy(o => (o.Extension, o.Quality));
    }
}
