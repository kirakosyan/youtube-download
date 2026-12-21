# StreamNest

A Windows x64 .NET MAUI app for saving public YouTube videos, TikTok videos, and Instagram Reels or their audio. Paste an individual video link, a mix of links from these sites, or a YouTube playlist and choose **Check link**. For a YouTube video shared from a playlist, **Include the linked playlist** expands the list. If a playlist among several links is unavailable, StreamNest lists it as skipped and keeps the rest. If a playlist stops loading partway, the videos found so far stay and a message says the list is incomplete. **Choose items** shows the titles and the number of free downloads remaining before you start. Confirm your download rights, choose a folder, and save.

For YouTube, audio supports native M4A and WebM when available, and MP3 conversion at selectable output bitrates. Video supports MP4 and WebM when compatible tracks are available and saves the video with sound. The app keeps completed files when a later download fails.

For TikTok, paste a public video post or a short share link from `vm.tiktok.com`, `vt.tiktok.com`, or `tiktok.com/t/`. StreamNest saves the MP4 that TikTok makes available for download. **Audio only** copies the original soundtrack into M4A or encodes MP3 at 96, 128, or 192 kb/s. When the post includes WebVTT captions, you can select a track to save as SRT. Suggested filenames omit trailing hashtags. The preview and exported audio metadata keep the full caption. All three sites use the same download history and monthly allowance.

For Instagram, paste a public Reel link such as `https://www.instagram.com/reel/<shortcode>/` or an Instagram Reel share link. StreamNest reads the public embedded player without an account or browser cookies. When the player supplies an MP4, you can save the video, copy its soundtrack to M4A, or export MP3 at 96, 128, or 192 kb/s. Availability depends on what Instagram exposes to signed-out viewers. The player can omit the creator’s download setting, so confirm you have permission to save the Reel.

The preview shows duration and estimated size when available. Audio and video remember quality separately for each format. For YouTube M4A batches, each file uses the available bitrate closest to your selection for the chosen audio language. A tie uses the lower bitrate. WebM audio batches allow a small increase above the target (5%, with a minimum tolerance of 2 kb/s) and otherwise fall back to the closest lower bitrate. YouTube video batches use the selected quality or the closest available lower quality. A resolution matches at any frame rate, so 1080p can save as 1080p60. In a mixed batch, TikTok and Instagram MP4 and M4A use the source version. Choosing a format-only quality also selects the highest available YouTube quality in that format. The preview shows the matched quality and size for each inspected file.

Each successful item uses one free download. When YouTube supplies more than one audio language, you can choose a track. For video, select an available subtitle language to save an SRT alongside the media. A batch item missing the selected subtitles still saves its video. The batch summary and download history identify missing subtitles. Items missing the selected audio language or format can be retried with different choices.

For M4A or MP3 files saved to a local drive, choose **Open in LibroNest**. If you install LibroNest through **Get LibroNest**, click the same button again to open the saved file. Downloading to a network share such as `\\server\share` hides the LibroNest button because LibroNest’s import link requires a local drive path.

M4A and MP3 exports include the title, the channel or creator as the artist, available cover artwork and named chapters from timestamped video descriptions. **Recent downloads** lets you open an earlier file, show its folder, send supported audio to LibroNest or retry an unfinished item after restarting. Clearing history removes local entries and keeps downloaded files.

## Run on Windows

Install the .NET 10 SDK and the MAUI Windows workload, then run from the repository root:

```powershell
dotnet workload install maui-windows
dotnet run --project src/StreamNest.App
```

The initial Windows build is unpackaged and uses a local free allowance. The interface follows the Windows language on first use and offers English, Spanish, French, German, Portuguese (Brazilian wording), Russian, Hindi, Turkish, Indonesian, Thai and Polish. Other platforms can consume the portable libraries. The app currently targets Windows x64.

## Use the libraries

Reference `StreamNest.Audio` or `StreamNest.Video`. Each brings in the shared `StreamNest.Core` dependency. Billing, local usage counts and consent UI belong to the host application. Consumers are responsible for authorizing downloads.

```csharp
using StreamNest.Audio;

var audio = new AudioDownloader();
var details = await audio.InspectAsync(link, cancellationToken);
// Options are in descending source quality within each native format.
// Present the available Extension and Quality values before saving.
var choice = details.Options.First(x => x.Extension == "m4a");
await audio.SaveAsync(choice, destination, progress, cancellationToken);
```

`VideoDownloader` in `StreamNest.Video` exposes the same inspection and save methods. `CopyToAsync` accepts a caller-owned writable stream and leaves it open. A cancelled stream copy can leave partial bytes in the caller's stream. File saves refuse to overwrite existing files and rename a staged file only after successful completion. Use options soon after inspection as source URLs can expire.

The source version also provides `InspectDetailsAsync` for duration, chapter markers, cover art, language-specific options and caption tracks. Use `option.EstimateBytes(details.Duration)` for a size preview. Pass the inspected details and option to `SaveWithDetailsAsync` to preserve audiobook metadata with FFmpeg, or pass one of the inspected video's captions to save a matching SRT. `DownloadLinks.ExpandAsync` enumerates individual videos and YouTube playlist entries in input order and deduplicates video IDs within each site. Exporting audio from TikTok or Instagram requires FFmpeg, as does TikTok WebVTT-to-SRT conversion.

For YouTube, `InspectAsync` and `InspectDetailsAsync` reject malformed links with `ArgumentException`. If YouTube refuses a stream probe with HTTP 403, inspection requests a fresh manifest up to twice. A persistent refusal throws `HttpRequestException` with `StatusCode == HttpStatusCode.Forbidden`. The caller's cancellation token also stops the wait between attempts.

Windows-targeted consumers (`net8.0-windows10.0.19041.0` or compatible) on x64 receive the FFmpeg runtime transitively. Portable desktop targets can pass an absolute FFmpeg executable path to either downloader. Without a processor the libraries offer native audio and available videos that already contain sound. Mobile export requiring a native muxer or encoder is future work.

## Microsoft Store

Each installation gets five successful free downloads per calendar month, shared across audio and video. The allowance resets at local midnight on the first day of the month. A download that crosses midnight uses the month in which it started. Failures and cancellations leave the allowance available. The main screen shows the remaining downloads and the next reset date. When a selection exceeds the remaining allowance, the app offers unlimited downloads if Microsoft Store supplies the monthly price. Subscribers get unlimited downloads on the purchasing Store account. Resetting app data also resets the local meter.

The Windows package is associated with **StreamNest - Video and Audio Downloader** (Store ID `9N8P1H96CQXF`). Its monthly subscription add-on, `streamnest_monthly` (Store ID `9PDTVGB6XS2F`), is configured at the €2.99 base price. The app reads the local price and active license from Microsoft Store, which handles payment. Purchase, renewal and cancellation require testing with a Store-distributed build and an available add-on.

After the second completed download, StreamNest offers to open the Microsoft Store rating dialog. The invitation appears once per installation. In **Settings → Appearance**, choose **StreamNest Green** (the default) or **Glossy Red** independently of the system, light, or dark display mode. Both choices apply immediately and are remembered on this device. Settings also shows the installed version and language selection. Choose **Rate StreamNest** to write a Microsoft Store review. Use **Help and support** for troubleshooting. The Windows app also provides download defaults, a license refresh, subscription management, history cleanup and links to [support](SUPPORT.md) and [privacy information](PRIVACY.md).

### Windows UI qualification

Run `tests/WindowsUI/Run.ps1 -Quick` in PowerShell 7 on a Windows desktop with the MAUI workload for an English smoke test, or omit `-Quick` to exercise all eleven languages. The opt-in unpackaged build uses isolated app data, the public Mark Veyn playlist and a short MP3 transfer. History screenshots use sample entries. The runner writes captures under `artifacts/windows-ui`. Only the six numbered captures per language correspond to the desktop screenshot slots in `store/listings.csv`. The test runner and sample state are excluded from Store builds.

**Settings → Check for updates** checks the current Store package. When an update is available, **Close and open Store** opens the app’s Store page and exits StreamNest. Select **Update** there to install it. Settings is available when the downloader is idle. An unpackaged development build cannot check Store updates.

## Privacy and distribution

Media downloads run between the user's device and the selected site's servers. StreamNest has no analytics or billing backend. Rights confirmation stays in the UI. The local meter briefly journals a pending destination during a transfer so an interruption can be reconciled. Download history stores source links, titles, chosen settings, status and destination paths on the device. Use **Recent downloads → Clear history** to remove these records. Theme, language and rating-prompt progress stay on the device. Microsoft handles subscriptions and Store reviews. Opening a compatible file in LibroNest passes the local file only when the user chooses the action.

The MIT license covers StreamNest code. YoutubeExplode and the bundled FFmpeg distribution retain their own terms. The Windows runtime package includes its license alongside the binaries. See [FFmpeg's distribution guidance](https://ffmpeg.org/legal.html) before publishing a different build. The app's consent prompt records the user's assertion in the current workflow. Each site's source-access terms also apply.

## Verify and package

```powershell
dotnet test tests/StreamNest.Tests
# Check the YouTube link from issue #14 without saving media.
$env:STREAMNEST_LIVE_TESTS = '1'
dotnet test tests/StreamNest.Tests --filter FullyQualifiedName~InspectYouTubeAudioFromIssue14
# The full live suite also downloads the authorized MarkVeyn Short and probes all four files.
# Also verify a downloadable @tiktok post, its captions, and audio exports.
$env:STREAMNEST_TIKTOK_LIVE_TESTS = '1'
# Verify signed-out MP4, M4A and MP3 downloads from NASA Johnson's public Instagram Reel.
$env:STREAMNEST_INSTAGRAM_LIVE_TESTS = '1'
dotnet test tests/StreamNest.Tests
dotnet pack StreamNest.slnx -c Release -o artifacts/packages
```

To build the x64 Store upload, use Developer PowerShell for Visual Studio with the MAUI Windows workload and Windows SDK installed.

```powershell
$uploadDirectory = [IO.Path]::GetFullPath('artifacts\store-upload')
msbuild src/StreamNest.App/StreamNest.App.csproj /restore /t:Publish `
    /p:RuntimeIdentifier=win-x64 /p:Configuration=Release /p:SelfContained=true `
    /p:WindowsPackageType=MSIX /p:WindowsAppSDKSelfContained=true `
    /p:GenerateAppxPackageOnBuild=true /p:AppxPackageSigningEnabled=false `
    /p:UapAppxPackageBuildMode=StoreOnly "/p:AppxPackageDir=$uploadDirectory"
```

The resulting `.msixupload` contains the unsigned package and its symbols for Partner Center. Building it locally does not submit the app.
