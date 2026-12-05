# StreamNest

A Windows x64 .NET MAUI app for saving a public YouTube video or its audio. Paste a watch, Shorts, live-video or youtu.be link, select Video or Audio only, and check the link to see the formats available for that video. Confirm your download rights, choose a folder, and save. Source availability depends on YouTube and the selected video.

Audio supports native M4A and WebM when available, and MP3 conversion at selectable output bitrates. Video supports MP4 and WebM when compatible tracks are available and saves the video with sound. The app keeps completed files when a later download fails.

For M4A or MP3 files saved to a local drive, choose **Open in LibroNest**. If you install LibroNest through **Get LibroNest**, click the same button again to open the saved file. Downloading to a network share such as `\\server\share` hides the LibroNest button because LibroNest’s import link requires a local drive path.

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

Windows-targeted consumers (`net8.0-windows10.0.19041.0` or compatible) on x64 receive the FFmpeg runtime transitively. Portable desktop targets can pass an absolute FFmpeg executable path to either downloader. Without a processor the libraries offer native audio and available videos that already contain sound. Mobile export requiring a native muxer or encoder is future work.

## Microsoft Store

Five successful free downloads are shared across audio and video per local installation. Failures and cancellations do not use the allowance. App data reset also resets this local meter. A subscription unlocks the official app on the purchasing Store account. Open-source clients can be modified.

The Windows package is associated with **StreamNest - Video and Audio Downloader** (Store ID `9N8P1H96CQXF`). Its monthly subscription add-on, `streamnest_monthly` (Store ID `9PDTVGB6XS2F`), is configured at the €2.99 base price. The app reads the local price and active license from Microsoft Store, which handles payment. Purchase, renewal and cancellation require testing with a Store-distributed build and an available add-on.

After the second completed download, StreamNest offers to open the Microsoft Store rating dialog. The invitation appears once per installation. **Settings** shows the installed version and lets users change the language and theme (system, light or dark), send feedback on GitHub, or rate the app at any time.

**Settings → Check for updates** checks the current Store package. When an update is available, **Close and open Store** opens the app’s Store page and exits StreamNest. Select **Update** there to install it. Settings is available when the downloader is idle. An unpackaged development build cannot check Store updates.

## Privacy and distribution

Media downloads run between the user's device and YouTube. StreamNest has no analytics or billing backend. Rights confirmation stays in the UI. The local meter briefly journals a pending destination during a transfer so an interruption can be reconciled. Theme, language and rating-prompt progress stay on the device. Microsoft handles subscriptions and Store reviews. The feedback button opens GitHub, where users choose what to share publicly. Opening a compatible file in LibroNest passes the local file only when the user chooses the action.

The MIT license covers StreamNest code. YoutubeExplode and the bundled FFmpeg distribution retain their own terms. The Windows runtime package includes its license alongside the binaries. See [FFmpeg's distribution guidance](https://ffmpeg.org/legal.html) before publishing a different build. The app's consent prompt records the user's assertion in the current workflow. YouTube's source-access terms also apply.

## Verify and package

```powershell
dotnet test tests/StreamNest.Tests
# Runs real downloads from the explicitly authorized MarkVeyn Short and probes all four files.
$env:STREAMNEST_LIVE_TESTS = '1'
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
