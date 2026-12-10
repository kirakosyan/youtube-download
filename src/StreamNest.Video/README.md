# StreamNest.Video

Download public YouTube videos, TikTok videos, and Instagram Reels from a .NET application. `VideoDownloader` inspects a link, lists the available formats and qualities, and saves the selected video to a file or stream.

## Save an MP4

```sh
dotnet add package StreamNest.Video
```

Use this as `Program.cs` in a console app. Pass a public video URL as the first argument and, optionally, an absolute path to FFmpeg as the second.

```csharp
using System;
using System.Linq;
using StreamNest.Video;

if (args.Length == 0)
{
    Console.WriteLine("Pass a video URL and optionally the path to FFmpeg.");
    return;
}

var video = new VideoDownloader(ffmpegPath: args.ElementAtOrDefault(1));
var media = await video.InspectDetailsAsync(args[0]);
var mp4 = media.Options.FirstOrDefault(o => o.Extension == "mp4");
if (mp4 is null)
{
    Console.WriteLine("This link has no available MP4.");
    return;
}

await video.SaveAsync(mp4, "video.mp4");
Console.WriteLine($"Saved {media.Title} as video.mp4 ({mp4.Quality}).");
```

Choose an unused destination path. For an open stream, use `CopyToAsync(mp4, destinationStream)`. To save subtitles, choose a track from `media.Captions` and pass it to `SaveWithDetailsAsync(media, mp4, path, caption: track)`. This writes an SRT file alongside the video.

## Formats and FFmpeg

- YouTube options can include MP4 and WebM. Videos that already include audio can be saved directly. FFmpeg enables additional qualities by combining separate video and audio tracks.
- TikTok posts and public Instagram Reels can be saved directly as MP4 when the source offers a file. Instagram support uses the signed-out public player.
- The portable `net8.0` build works with .NET 8 and later, including .NET 10 and 11. Windows x64 projects targeting `net8.0-windows10.0.19041.0` or a compatible later Windows target receive bundled FFmpeg. On other desktop targets, pass the absolute path to an FFmpeg executable for your OS and architecture when combining tracks.
