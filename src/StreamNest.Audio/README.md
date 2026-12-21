# StreamNest.Audio

Inspect and download audio from public YouTube videos, TikTok videos, and Instagram Reels in .NET. `AudioDownloader` lists the formats and quality levels available for each link. Use it to save a native audio track or export MP3 at 96, 128, or 192 kb/s.

## Save an audio file

```sh
dotnet add package StreamNest.Audio
```

Use this as `Program.cs` in a console app. Pass a public video URL as the first argument and, optionally, an absolute path to FFmpeg as the second.

```csharp
using System;
using System.Linq;
using StreamNest.Audio;

if (args.Length == 0)
{
    Console.WriteLine("Pass a video URL and optionally the path to FFmpeg.");
    return;
}

var audio = new AudioDownloader(ffmpegPath: args.ElementAtOrDefault(1));
var media = await audio.InspectDetailsAsync(args[0]);
var track = media.Options.FirstOrDefault(o => o.Extension == "m4a")
    ?? media.Options.FirstOrDefault();
if (track is null)
{
    Console.WriteLine("No audio format is available for this link.");
    return;
}

var path = $"audio.{track.Extension}";
await audio.SaveWithDetailsAsync(media, track, path);
Console.WriteLine($"Saved {media.Title} to {path} ({track.Quality}).");
```

The example prefers M4A and uses another available format as a fallback. Choose an unused destination path. To write to an open stream, use `CopyToAsync(track, destinationStream)`. The caller owns the stream.

## Formats and FFmpeg

- YouTube can provide native M4A or WebM audio. TikTok and Instagram audio exports require FFmpeg to read the source video. M4A copies its soundtrack, and MP3 encodes it at the selected bitrate.
- With FFmpeg available, `SaveWithDetailsAsync` can add the title, author (as the artist), cover artwork, and chapters to M4A and MP3 files when the source provides them.
- The portable `net8.0` build works with .NET 8 and later, including .NET 10 and 11. Windows x64 projects targeting `net8.0-windows10.0.19041.0` or a compatible later Windows target receive bundled FFmpeg. On other desktop targets, pass the absolute path to an FFmpeg executable for your OS and architecture.
