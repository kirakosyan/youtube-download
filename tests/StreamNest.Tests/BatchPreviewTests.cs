using StreamNest.App;
using StreamNest.App.Services;
using StreamNest.Core;
using YoutubeExplode.Videos.Streams;
using Xunit;

namespace StreamNest.Tests;

public class BatchPreviewTests
{
    private static readonly DownloadSettings Audio = new(MediaKind.Audio, "m4a", "128 kb/s", null, null, false);

    private static QueueRow Track(int index)
    {
        var row = new QueueRow(new DownloadLink($"url-{index}", $"Link {index}"));
        var source = new AudioOnlyStreamInfo("track", Container.Mp4, new(index * 10000), new(96000), "aac", null, null);
        var native = new DownloadOption(MediaKind.Audio, "m4a", "96 kb/s", source);
        var mp3 = new DownloadOption(MediaKind.Audio, "mp3", "128 kb/s", source, mp3Kbps: 128);
        row.SetMedia(new MediaDetails($"Track {index}", "Author", [native, mp3]) { Duration = TimeSpan.FromMinutes(index) });
        row.Estimate(Audio);
        return row;
    }

    [Fact]
    public void TwelveDifferentFilesUseTheirOwnSizesAndRespondToSelectionAndFormat()
    {
        var rows = Enumerable.Range(1, 12).Select(Track).ToArray();
        Assert.Equal(new BatchEstimate(12, 12, 780000, 12, TimeSpan.FromMinutes(78)), BatchEstimate.For(rows));
        rows[0].Selected = false;
        foreach (var row in rows) row.Estimate(Audio with { Format = "mp3" });
        Assert.Equal(new BatchEstimate(11, 11, 77 * 60 * 16000, 11, TimeSpan.FromMinutes(77)), BatchEstimate.For(rows));
    }

    [Fact]
    public void PartialTotalsNeverTreatMissingSizesAsZeroByteFiles()
    {
        var ready = Track(1);
        var incompatible = Track(2);
        incompatible.Estimate(Audio with { AudioLanguage = "de" });
        var pending = new QueueRow(new DownloadLink("url", "Pending"));
        var unavailable = new QueueRow(new DownloadLink("url2", "Unavailable"));
        unavailable.SetMedia(null);
        QueueRow[] rows = [ready, incompatible, pending, unavailable];
        Assert.Equal(new BatchEstimate(4, 1, 10000, 2, TimeSpan.FromMinutes(3)), BatchEstimate.For(rows));
        ready.Selected = false;
        Assert.Equal(new BatchEstimate(3, 0, 0, 1, TimeSpan.FromMinutes(2)), BatchEstimate.For(rows));
        foreach (var row in rows) row.Selected = false;
        Assert.Equal(new BatchEstimate(0, 0, 0, 0, TimeSpan.Zero), BatchEstimate.For(rows));
    }

    [Fact]
    public void LargePlaylistCapsAutomaticInspectionAndKeepsAllListedDurations()
    {
        var rows = Enumerable.Range(1, 300).Select(i => new QueueRow(
            new DownloadLink($"url-{i}", $"Track {i}") { Duration = TimeSpan.FromMinutes(1) })).ToArray();
        var scope = BatchEstimate.AutomaticPreview(rows);
        Assert.Equal(rows.Take(25), scope);
        foreach (var row in scope) row.SetMedia(new MediaDetails(row.Title, "Author", []));
        Assert.DoesNotContain(BatchEstimate.AutomaticPreview(rows), row => row.NeedsPreview);
        Assert.Equal(new BatchEstimate(300, 0, 0, 300, TimeSpan.FromHours(5)), BatchEstimate.For(rows));

        rows[0].Selected = false;
        Assert.Same(rows[25], Assert.Single(BatchEstimate.AutomaticPreview(rows), row => row.NeedsPreview));
    }

    [Theory]
    [InlineData(54, 132, 54)]
    [InlineData(63, 142, 63)]
    [InlineData(65, 143, 65)]
    [InlineData(36, 54, 54)]
    [InlineData(48, 65, 48)]
    [InlineData(54, 46, 46)]
    [InlineData(54, 50, 50)]
    public void M4aBatchPreviewAndSaveChooseTheSameClosestTrack(int first, int second, int expected)
    {
        DownloadOption TrackAt(int rate, string format = "m4a", string language = "en") =>
            new(MediaKind.Audio, format, $"{rate} kb/s", new AudioOnlyStreamInfo("track", Container.Mp4,
                new(1000 * rate), new(1000 * rate), "aac", new YoutubeExplode.Videos.ClosedCaptions.Language(language, language), true));
        var settings = Audio with { Format = "M4A", Quality = "50 kb/s", AudioLanguage = "en" };
        var media = new MediaDetails("Book", "Author", [TrackAt(first), TrackAt(second), TrackAt(50, "webm"), TrackAt(50, language: "fr")]);
        var row = new QueueRow(new DownloadLink("url", media.Title));
        row.SetMedia(media);
        var preview = row.Estimate(settings, isBatch: true);
        Assert.Equal($"{expected} kb/s", preview?.Quality);
        Assert.Equal(1000L * expected, row.EstimatedBytes);
        Assert.Same(preview, settings.SelectOptions(media, isBatch: true)!.Value.Option);
        Assert.Null((settings with { AudioLanguage = "de" }).SelectOptions(media, isBatch: true));
        Assert.Null(settings.SelectOptions(new MediaDetails("Book", "Author", [TrackAt(50, "webm")]), isBatch: true));

        var picker = DownloadSettings.QualityChoices(media.Options.Take(2).ToArray(), MediaKind.Audio, "M4A", "50 kb/s", isBatch: true);
        Assert.Equal("50 kb/s", picker.Selected);
        Assert.Single(picker.Choices, quality => quality == "50 kb/s");
        var single = DownloadSettings.QualityChoices(media.Options.Take(2).ToArray(), MediaKind.Audio, "M4A", "50 kb/s", isBatch: false);
        Assert.Equal($"{expected} kb/s", single.Selected);
        Assert.Contains(single.Selected, single.Choices);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedPreviewCanBeRetriedOnce(bool retrySucceeds)
    {
        var row = new QueueRow(new DownloadLink("url", "Track"));
        row.SetMedia(null);
        Assert.True(row.NeedsPreview);
        row.SetMedia(retrySucceeds ? new MediaDetails("Recovered", "Author", []) : null);
        Assert.False(row.NeedsPreview);
        Assert.Equal(retrySucceeds ? "Recovered" : "Track", row.Title);
    }
}
