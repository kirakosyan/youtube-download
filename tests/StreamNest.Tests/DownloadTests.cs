using System.Diagnostics;
using System.Text.Json;
using StreamNest.Audio;
using StreamNest.Video;
using StreamNest.Core;
using StreamNest.App.Services;
using Xunit;

namespace StreamNest.Tests;

public sealed class DownloadTests
{
    private const string VideoId = "56CAfze5K6k";

    [Theory]
    [InlineData("https://www.youtube.com/shorts/56CAfze5K6k")]
    [InlineData("https://www.youtube.com/watch?list=abc&v=56CAfze5K6k")]
    [InlineData("https://youtu.be/56CAfze5K6k?t=2")]
    [InlineData("http://youtube.com/watch?v=56CAfze5K6k")]
    [InlineData(" youtube.com/watch?v=56CAfze5K6k ")]
    [InlineData("youtu.be/56CAfze5K6k")]
    [InlineData("www.youtube.com/shorts/56CAfze5K6k")]
    public void RecognizesVideoLinks(string link) => Assert.Equal(VideoId, YouTubeLink.GetVideoId(link));

    [Theory]
    [InlineData("https://youtube.com.invalid/watch?v=56CAfze5K6k")]
    [InlineData("https://youtube.com@example.org/watch?v=56CAfze5K6k")]
    [InlineData("https://youtube.com/playlist?list=56CAfze5K6k")]
    [InlineData("file:///C:/video")]
    [InlineData("ftp://youtube.com/watch?v=56CAfze5K6k")]
    [InlineData("youtube.com.invalid/watch?v=56CAfze5K6k")]
    [InlineData("http://youtube.com:8080/watch?v=56CAfze5K6k")]
    [InlineData("someone@youtube.com/watch?v=56CAfze5K6k")]
    public void RejectsOtherLinks(string link) => Assert.Throws<ArgumentException>(() => YouTubeLink.GetVideoId(link));

    [Fact]
    public async Task OnlyCompletedFilesSpendOneOfFiveCredits()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var meter = new FreeAllowance(dir.FullName);
            var path = Path.Combine(dir.FullName, "test.mp3");
            await Assert.ThrowsAsync<OperationCanceledException>(() => meter.TrySaveAsync(path, _ => throw new OperationCanceledException()));
            Assert.Equal(5, meter.GetStatus().Remaining);
            for (var i = 0; i < 5; i++)
            {
                var dest = OutputFile.NewPath(dir.FullName, "CON", "mp3");
                Assert.StartsWith("_CON", Path.GetFileName(dest));
                Assert.True(await meter.TrySaveAsync(dest, _ => File.WriteAllTextAsync(dest, "test")));
            }
            Assert.False(await new FreeAllowance(dir.FullName).TrySaveAsync(path, _ => throw new Exception()));
        }
        finally { dir.Delete(true); }
    }

    [LiveFact]
    public async Task InspectYouTubeAudioFromIssue14()
    {
        const string link = "https://www.youtube.com/watch?v=0KNKxqulKuE";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(48));
        var details = await new AudioDownloader().InspectDetailsAsync(link, timeout.Token);
        Assert.NotEmpty(details.Title);
        Assert.Contains(details.Options, option => option.Extension is "m4a" or "webm");
    }

    [LiveFact]
    public async Task MarkVeynUploadsIncludeDurationBeforeStreamInspection()
    {
        const string playlist = "https://www.youtube.com/playlist?list=UUJZ74cLXJDdVkAdWfSUdYTw";
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var uploads = new List<DownloadLink>();
        await foreach (var link in new DownloadLinks().ExpandAsync(playlist, timeout.Token))
        {
            uploads.Add(link);
            if (uploads.Count == 12) break;
        }
        Assert.Contains(uploads, link => link.Duration > TimeSpan.Zero);
    }

    [LiveFact]
    public async Task MarkVeynShortDownloadsAudioAndVideo()
    {
        const string link = "https://www.youtube.com/shorts/" + VideoId;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = timeout.Token;
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var audio = new AudioDownloader();
            var a = await audio.InspectAsync(link, ct);
            Assert.Equal("Mark Veyn", a.Author);
            foreach (var format in new[] { "m4a", "mp3" })
            {
                var dest = Path.Combine(dir.FullName, "short." + format);
                var option = a.Options.First(o => o.Extension == format);
                if (format == "m4a")
                {
                    await using var file = File.Create(dest);
                    await audio.CopyToAsync(option, file, cancellationToken: ct);
                }
                else await audio.SaveAsync(option, dest, cancellationToken: ct);
                Assert.Equal(new[] { "audio" }, await Probe(dest, ct));
            }
            var video = new VideoDownloader();
            var v = await video.InspectAsync(link, ct);
            Assert.Equal(a.Author, v.Author);
            foreach (var format in new[] { "mp4", "webm" })
            {
                var dest = Path.Combine(dir.FullName, "short." + format);
                await video.SaveAsync(v.Options.Last(o => o.Extension == format), dest, cancellationToken: ct);
                Assert.Equal(new[] { "audio", "video" }, await Probe(dest, ct));
            }
        }
        finally { dir.Delete(true); }
    }

    [LiveFact]
    public async Task MarkVeynCaptionedVideoSavesMatchingSrt()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var video = new VideoDownloader();
            var media = await video.InspectDetailsAsync("https://youtu.be/eQMxjDPPrdY", timeout.Token);
            Assert.Equal("Mark Veyn", media.Author);
            var caption = media.Captions.First(x => x.Code == "en" && !x.IsAutomatic);
            var output = Path.Combine(dir.FullName, "captioned.mp4");
            await video.SaveWithDetailsAsync(media, media.Options.Last(x => x.Extension == "mp4"),
                output, caption, cancellationToken: timeout.Token);
            Assert.Contains(" --> ", await File.ReadAllTextAsync(Path.ChangeExtension(output, ".srt"), timeout.Token));
            Assert.Equal(new[] { "audio", "video" }, await Probe(output, timeout.Token));
        }
        finally { dir.Delete(true); }
    }

    private static async Task<string[]> Probe(string path, CancellationToken ct)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ffmpeg", "win-x64", "ffprobe.exe"))
        { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var arg in new[] { "-v", "error", "-show_streams", "-show_format", "-of", "json", path })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        using var json = await JsonDocument.ParseAsync(process.StandardOutput.BaseStream, cancellationToken: ct);
        await process.WaitForExitAsync(ct);
        Assert.Equal(0, process.ExitCode);
        var duration = double.Parse(json.RootElement.GetProperty("format").GetProperty("duration").GetString()!,
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(duration, 30, 40);
        return json.RootElement.GetProperty("streams").EnumerateArray()
            .Select(s => s.GetProperty("codec_type").GetString()!).Order().ToArray();
    }

    private sealed class LiveFactAttribute : FactAttribute
    {
        public LiveFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("STREAMNEST_LIVE_TESTS") != "1")
                Skip = "Set STREAMNEST_LIVE_TESTS=1 to run live YouTube checks.";
        }
    }
}
