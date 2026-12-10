# StreamNest.Core

Build a download queue from public YouTube videos and playlists, TikTok posts, and Instagram Reels in .NET. `DownloadLinks.ExpandAsync` accepts whitespace-separated links and yields entries in input order. Each entry has a URL, a title (or the URL when a title is unavailable), and an optional duration.

## Expand links in a console app

```sh
dotnet add package StreamNest.Core
```

Use this as `Program.cs` and pass one or more links as command-line arguments.

```csharp
using System;
using StreamNest.Core;

if (args.Length == 0)
{
    Console.WriteLine("Pass a video or playlist URL.");
    return;
}

var links = new DownloadLinks();
await foreach (var item in links.ExpandAsync(string.Join(" ", args)))
{
    Console.WriteLine(item.Title);
    Console.WriteLine(item.Url);
}
```

A YouTube playlist URL expands to its videos. By default, a watch URL containing a playlist ID yields the linked video. Pass `includeVideoPlaylists: true` to expand its playlist. For large queues, pass a `CancellationToken` to `ExpandAsync`. If an entry has `IsRateLimited` set, defer automatic previews for that site.

## Download the media

Pass an entry's `Url` to `AudioDownloader` or `VideoDownloader`. Each downloader package brings in Core automatically and uses its `MediaDetails`, `DownloadOption`, and `CaptionChoice` types. [StreamNest.Audio](https://www.nuget.org/packages/StreamNest.Audio/) · [StreamNest.Video](https://www.nuget.org/packages/StreamNest.Video/)

Core provides a portable `net8.0` build for .NET 8 and later, including .NET 10 and 11. Link expansion works without FFmpeg.
