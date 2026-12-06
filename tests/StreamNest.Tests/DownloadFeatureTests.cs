using StreamNest.App.Services;
using StreamNest.Audio;
using StreamNest.Core;
using StreamNest.Video;
using YoutubeExplode.Videos.ClosedCaptions;
using YoutubeExplode.Videos.Streams;
using Xunit;

namespace StreamNest.Tests;

public class DownloadFeatureTests
{
    [Fact]
    public void CreatorTimestampsIgnoreUnrelatedTimes()
    {
        const string description = "Trailer 1:02\n00:00 Opening\n00:15 – A Small Administrative Death\n" +
            "02:30 Something = new; #2\n03:00 — Fin\nDuplicate 03:00\n05:00 Past the end";
        var chapters = VideoChapters.FromDescription(description, TimeSpan.FromMinutes(4));
        Assert.Equal(["Opening", "A Small Administrative Death", "Something = new; #2", "Fin"], chapters.Select(x => x.Title));
        Assert.Equal(TimeSpan.FromSeconds(150), chapters[2].Start);
        Assert.Empty(VideoChapters.FromDescription(description, null));
        Assert.Empty(VideoChapters.FromDescription("1:00 A reference", TimeSpan.FromMinutes(4)));
    }

    [Fact]
    public async Task WatchLinksOnlyExpandTheirPlaylistOnRequest()
    {
        const string id = "UUJZ74cLXJDdVkAdWfSUdYTw";
        string watch = "https://www.youtube.com/watch?v=56CAfze5K6k&list=" + id;
        Assert.Equal(id, DownloadLinks.GetPlaylistId("youtube.com/playlist?list=" + id));
        Assert.Null(DownloadLinks.GetPlaylistId(watch));
        Assert.Equal(id, DownloadLinks.GetPlaylistId(watch, true));
        Assert.Null(DownloadLinks.GetPlaylistId("https://youtube.com.example/playlist?list=" + id));
        var items = new List<DownloadLink>();
        await foreach (var entry in new DownloadLinks().ExpandAsync(watch)) items.Add(entry);
        Assert.Equal("https://www.youtube.com/watch?v=56CAfze5K6k", Assert.Single(items).Url);
    }

    [Fact]
    public void LanguageChoicesKeepDubsAndRespectQualityLimits()
    {
        var en = new AudioOnlyStreamInfo("en", Container.Mp4, new(12000), new(128000), "aac", new Language("en", "English"), true);
        var fr = new AudioOnlyStreamInfo("fr", Container.Mp4, new(10000), new(96000), "aac", new Language("fr", "French"), false);
        var picture = new VideoOnlyStreamInfo("video", Container.Mp4, new(42000), new(1000000), "avc1",
            new VideoQuality(720, 30), new(1280, 720), false);
        StreamManifest manifest = new([en, fr, picture]);
        var audio = new AudioDownloader().LanguageOptions(manifest);
        var mp3 = audio.First(x => x.Extension == "mp3" && x.AudioLanguageCode == "fr" && x.Quality == "128 kb/s");
        Assert.Null(mp3.EstimateBytes(null));
        Assert.Equal(960000L, mp3.EstimateBytes(TimeSpan.FromMinutes(1)));
        var settings = new DownloadSettings(MediaKind.Video, "mp4", "1080p", "fr", null, false);
        var details = new MediaDetails("Title", "Channel", []) { AllAudioLanguages = new VideoDownloader().LanguageOptions(manifest) };
        var option = settings.Match(details);
        Assert.NotNull(option);
        Assert.Equal("fr", option.AudioLanguageCode);
        Assert.Equal(52000L, option.EstimatedBytes);
        Assert.Null((settings with { AudioLanguage = "de" }).Match(details));
        Assert.Null((settings with { Quality = "480p" }).Match(details));
    }

    [Fact]
    public async Task SrtUsesStandardTimestampsAndReservesBothNames()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "Episode.srt");
            await CaptionFile.WriteAsync(path, [new ClosedCaption("Première ligne\n第二行", TimeSpan.FromSeconds(3602.25),
                TimeSpan.FromSeconds(1.5), [])], default);
            Assert.Contains("01:00:02,250 --> 01:00:03,750\nPremière ligne\n第二行", await File.ReadAllTextAsync(path));
            Assert.EndsWith("Episode (2).mp4", OutputFile.NewPath(dir.FullName, "Episode", "mp4", true));
            Assert.EndsWith("Episode.mp4", OutputFile.NewPath(dir.FullName, "Episode", "mp4"));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void HistorySurvivesRestartAndClearingPreservesFilesAndActiveJobs()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new DownloadHistory(dir.FullName);
            var path = Path.Combine(dir.FullName, "book.m4a");
            var settings = new DownloadSettings(MediaKind.Audio, "m4a", "128 kb/s", "en", null, false);
            var job = new DownloadJob(Guid.NewGuid(), DateTimeOffset.UtcNow, "https://youtu.be/56CAfze5K6k", "Book",
                settings, dir.FullName, JobState.Saving, path);
            using (store.Lease(job.Id))
            {
                store.Write(job);
                Assert.Throws<IOException>(() => store.Lease(job.Id));
                store.Clear(store.Read());
                Assert.False(Assert.Single(store.Read()).Completed);
                File.WriteAllText(path, "complete");
            }
            var reopened = new DownloadHistory(dir.FullName);
            var completed = Assert.Single(reopened.Read());
            Assert.True(completed.Completed);
            Assert.Equal(settings, completed.Settings);
            reopened.Clear([completed]);
            Assert.Empty(store.Read());
            Assert.True(File.Exists(path));
        }
        finally { dir.Delete(true); }
    }
}
