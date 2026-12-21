using System.Net;
using System.Text.Json;
using System.Xml.Linq;
using StreamNest.App;
using StreamNest.App.Services;
using StreamNest.Core;
using Xunit;

namespace StreamNest.Tests;

public class ReleaseRegressionTests
{
    private static readonly DownloadSettings Video = new(MediaKind.Video, "mp4", "1080p", null, null, false);

    [Fact]
    public void MixedInputRetainsValidLinksAndIdentifiesTheRest()
    {
        const string clip = "https://youtu.be/56CAfze5K6k";
        const string reel = "https://www.instagram.com/reel/DfF3eqGSKKc/";
        var (accepted, rejected) = DownloadLinks.ValidateInput($"oops\n{clip} https://example.org/watch {reel}", false);
        Assert.Equal($"{clip} {reel}", accepted);
        Assert.Equal(["oops", "https://example.org/watch"], rejected);
    }

    [Fact]
    public void ModeChangeInvalidatesStreamStateOnly()
    {
        var row = new QueueRow(new("url", "title")) { Selected = false, UnfinishedJob = Guid.NewGuid() };
        row.SetMedia(new("preview", "author", []));
        row.ChangeMode();
        Assert.False(row.Selected);
        Assert.True(row.NeedsPreview);
        Assert.Null(row.InspectedAt);
        Assert.Null(row.UnfinishedJob);
        Assert.Equal("title", row.Title);
    }

    [Fact]
    public void RankedFormatsAndCaptionsAppearInEitherSourceOrder()
    {
        var uri = new Uri("https://www.tiktok.com/");
        var source = new MediaAsset(uri, uri, TikTokClient.Shared);
        var first = new QueueRow(new("a", "a"));
        var last = new QueueRow(new("b", "b"));
        first.SetMedia(new("a", "A", [new(MediaKind.Video, "mp4", "MP4", source, 20)]));
        last.SetMedia(new("b", "B", [new(MediaKind.Video, "mp4", "1080p", source, 40),
            new(MediaKind.Video, "webm", "720p", source, 50)]) { Captions = [new(source, "es", false)] });
        foreach (var order in new[] { new[] { first, last }, new[] { last, first } })
        {
            var union = BatchEstimate.Combine(order[0].Media!, order);
            Assert.Equal("1080p", union.Options[0].Quality);
            Assert.Contains(union.Options, x => x.Extension == "webm");
            Assert.Equal("es", Assert.Single(union.Captions).Code);
            Assert.Equal("MP4", Video.Match(first.Media!, true)?.Quality);
        }
        last.Selected = false;
        Assert.Empty(BatchEstimate.Combine(first.Media!, [first, last]).Captions);
    }

    [Theory]
    [InlineData("1080p", "2160p60 1080p60 720p60 480p", "1080p60", "1080p60")]
    [InlineData("720p", "1080p60 720p60 480p", "720p60", "720p60")]
    [InlineData("1080p", "1080p60 1080p 720p60", "1080p", "1080p")]
    [InlineData("1080p60", "1080p60 1080p 720p60", "1080p60", "1080p60")]
    [InlineData("1080p60", "1080p 720p60", "1080p", "1080p")]
    [InlineData("1080p", "2160p60 720p60 720p", "720p60", "720p60")]
    [InlineData("360p", "2160p 1080p 720p", "720p", null)]
    [InlineData("360p", "2160p 1080p 720p MP4", "720p", "MP4")]
    [InlineData("720p", "2160p 1080p 720p MP4", "720p", "720p")]
    [InlineData("MP4", "2160p 1080p MP4", "2160p", "2160p")]
    [InlineData("360p", "MP4", "MP4", "MP4")]
    [InlineData("", "2160p 1080p 720p", "2160p", null)]
    public void ResolutionMatchesAnyFrameRateAndThePickerStaysNearTheTarget(string target, string available,
        string picked, string? matched)
    {
        var uri = new Uri("https://www.tiktok.com/");
        var source = new MediaAsset(uri, uri, TikTokClient.Shared);
        var options = available.Split(' ').Select(quality => new DownloadOption(MediaKind.Video, "mp4", quality, source, 1)).ToArray();
        foreach (var isBatch in new[] { false, true })
        {
            Assert.Equal(picked, DownloadSettings.QualityChoices(options, MediaKind.Video, "MP4", target, isBatch).Selected);
            Assert.Equal(matched, (Video with { Quality = target }).Match(new("title", "author", options), isBatch)?.Quality);
        }
    }

    [Fact]
    public async Task AnInterruptedSaveIsHashedOncePerRun()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "download.mp4");
            await File.WriteAllTextAsync(path, "first");
            var receipt = await FileReceipt.CaptureAsync(path);
            await File.WriteAllTextAsync(Path.Combine(dir.FullName, "usage.json"),
                JsonSerializer.Serialize(new { Used = 2, Pending = path, Receipt = receipt }));
            var meter = new FreeAllowance(dir.FullName);
            Assert.Equal(2, meter.GetStatus().Remaining);

            // Only another hash could tell this replacement apart.
            await File.WriteAllTextAsync(path, "other");
            File.SetLastWriteTimeUtc(path, receipt.WrittenUtc);
            Assert.Equal(2, meter.GetStatus().Remaining);
            Assert.Equal(3, new FreeAllowance(dir.FullName).GetStatus().Remaining);

            await File.WriteAllTextAsync(path, "different size");
            Assert.Equal(3, meter.GetStatus().Remaining);
            File.Delete(path);
            Assert.Equal(3, meter.GetStatus().Remaining);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReplacedInterruptedSaveNeverSpendsAPermanentCredit(bool seenMissing)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "download.mp4");
            await File.WriteAllTextAsync(path, "first");
            var receipt = await FileReceipt.CaptureAsync(path);
            await File.WriteAllTextAsync(Path.Combine(dir.FullName, "usage.json"),
                JsonSerializer.Serialize(new { Used = 2, Pending = path, Receipt = receipt }));
            var meter = new FreeAllowance(dir.FullName);
            Assert.Equal(2, meter.GetStatus().Remaining);
            if (seenMissing)
            {
                File.Delete(path);
                Assert.Equal(3, meter.GetStatus().Remaining);
            }
            await File.WriteAllTextAsync(path, "other");
            File.SetLastWriteTimeUtc(path, receipt.WrittenUtc);
            if (seenMissing) Assert.Equal(3, meter.GetStatus().Remaining);

            var next = Path.Combine(dir.FullName, "next.mp4");
            Assert.True(await meter.TrySaveAsync(next, _ => File.WriteAllTextAsync(next, "saved")));
            Assert.Equal(2, meter.GetStatus().Remaining);
            Assert.Equal(2, new FreeAllowance(dir.FullName).GetStatus().Remaining);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void AMixedBatchStepsUpToTheNearestResolution()
    {
        var uri = new Uri("https://www.tiktok.com/");
        var source = new MediaAsset(uri, uri, TikTokClient.Shared);
        QueueRow Row(params string[] qualities)
        {
            var row = new QueueRow(new("url", "title"));
            row.SetMedia(new("title", "author", qualities.Select(x => new DownloadOption(MediaKind.Video, "mp4", x, source, 1)).ToArray()));
            return row;
        }
        QueueRow youTube = Row("2160p", "1080p", "720p"), tikTok = Row("MP4");
        foreach (var rows in new[] { new[] { youTube, tikTok }, new[] { tikTok, youTube } })
        {
            var options = BatchEstimate.Combine(rows[0].Media!, rows).Options;
            var picked = DownloadSettings.QualityChoices(options, MediaKind.Video, "MP4", "360p", isBatch: true).Selected!;
            var settings = Video with { Quality = picked };
            Assert.Equal("720p", settings.Match(youTube.Media!, true)?.Quality);
            Assert.Equal("MP4", settings.Match(tikTok.Media!, true)?.Quality);
        }
    }

    [Theory]
    [InlineData("1-4", true)]
    [InlineData(" 2 – 2 ", true)]
    [InlineData("3-2", false)]
    [InlineData("0-2", false)]
    [InlineData("1-5", false)]
    [InlineData("one", false)]
    public void RangeUsesOneBasedInclusiveIndices(string range, bool valid) =>
        Assert.Equal(valid, QueueRow.TryRange(range, 4, out _, out _));

    [Fact]
    public async Task ReplacedFileWithSameNameSizeAndTimeDoesNotSpendCreditOrCompleteJob()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "download.mp4");
            await File.WriteAllTextAsync(path, "first");
            var receipt = await FileReceipt.CaptureAsync(path);
            var job = new DownloadJob(Guid.NewGuid(), DateTimeOffset.UtcNow, "url", "file", Video, dir.FullName,
                JobState.Saving, path) { Receipt = receipt };
            var history = new DownloadHistory(dir.FullName);
            history.Write(job);
            await File.WriteAllTextAsync(Path.Combine(dir.FullName, "usage.json"),
                JsonSerializer.Serialize(new { Used = 2, Pending = path, Receipt = receipt }));
            Assert.True(history.AlreadyCompleted(job.Id));
            Assert.Equal(2, new FreeAllowance(dir.FullName).GetStatus().Remaining);
            await File.WriteAllTextAsync(path, "other");
            File.SetLastWriteTimeUtc(path, receipt.WrittenUtc);
            Assert.False(history.AlreadyCompleted(job.Id));
            Assert.Equal(3, new FreeAllowance(dir.FullName).GetStatus().Remaining);
            Assert.False(TransferPolicy.SavedInFormat(job, Video));
            Assert.True(TransferPolicy.SavedInFormat(job with { State = JobState.Saved }, Video));
            Assert.False(TransferPolicy.SavedInFormat(job with { State = JobState.Saved }, Video with { Format = "webm" }));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ClearingOnlyDamagedEntriesPreservesActiveAndNewerEntries()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var history = new DownloadHistory(dir.FullName);
            var id = Guid.NewGuid();
            var path = Path.Combine(dir.FullName, "downloads", id.ToString("N") + ".json");
            using (history.Lease(id))
            {
                File.WriteAllText(path, "{bad json");
                Assert.True(history.HasEntries);
                Assert.Empty(history.Read());
                history.Clear([]);
                Assert.True(File.Exists(path));
            }
            history.Write(new DownloadJob(Guid.NewGuid(), DateTimeOffset.UtcNow, "url", "file", Video, dir.FullName));
            history.Clear([]);
            Assert.False(File.Exists(path));
            Assert.Single(history.Read());
        }
        finally { dir.Delete(true); }
    }

    private sealed class StalledRead : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    [Fact]
    public async Task IdleTimeoutAndExplicitCancellationRemainDistinct()
    {
        await using var stream = new StalledRead();
        await Assert.ThrowsAsync<TimeoutException>(() => NetworkRead.ReadAsync(stream, new byte[8], default, 15).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            NetworkRead.ReadAsync(stream, new byte[8], new CancellationToken(true)).AsTask());
        Assert.True(TransferPolicy.Transient(new TimeoutException()));
        Assert.True(TransferPolicy.Transient(new HttpRequestException(null, null, HttpStatusCode.BadGateway)));
        Assert.False(TransferPolicy.Transient(new UnauthorizedAccessException()));
        Assert.False(TransferPolicy.Transient(new HttpRequestException(null, null, HttpStatusCode.Forbidden)));
        Assert.False(TransferPolicy.Transient(new HttpRequestException(null, null, HttpStatusCode.TooManyRequests)));
    }

    [Fact]
    public void ATransferRetryDropsOnlyTheAffectedPost()
    {
        var cache = new RecentPostCache<string>();
        cache.Store("first", "url1");
        cache.Store("second", "url2");
        cache.Invalidate("first");
        Assert.Null(cache.Get("first"));
        Assert.Equal("url2", cache.Get("second"));
    }

    [Fact]
    public async Task ProviderDenialCannotConsumeTheFinalCredit()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir.FullName, "usage.json"), "{\"Used\":4}");
            var meter = new FreeAllowance(dir.FullName);
            var path = Path.Combine(dir.FullName, "post.mp4");
            var error = await Assert.ThrowsAsync<HttpRequestException>(() => meter.TrySaveAsync(path,
                _ => throw new HttpRequestException(null, null, HttpStatusCode.Forbidden)));
            Assert.Equal("UnavailableSource", TransferPolicy.ErrorKey(error, "SaveError"));
            Assert.False(TransferPolicy.Transient(error));
            Assert.Equal(1, meter.GetStatus().Remaining);
            Assert.False(File.Exists(path));
        }
        finally { dir.Delete(true); }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void LicenseExpiresOfflineAndRevocationAndUnrelatedOffersAreRespected()
    {
        var clock = new Clock();
        var license = new SubscriptionLicense(clock);
        var expiry = clock.Now.AddDays(1);
        license.Refresh([("other", true, expiry), (SubscriptionLicense.Offer, false, expiry)]);
        Assert.False(license.Active);
        license.Refresh([(SubscriptionLicense.Offer, true, expiry)]);
        Assert.True(license.Active);
        clock.Now = expiry;
        Assert.False(license.Active);
        license.Refresh([(SubscriptionLicense.Offer, true, expiry.AddMonths(1))]);
        Assert.True(license.Active);
        license.Refresh([]);
        Assert.False(license.Active);
    }

    [Fact]
    public void EveryInterfaceLanguageHasMatchingKeysAndPlaceholders()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "StreamNest.slnx")))
            directory = directory.Parent;
        var resources = Path.Combine(directory!.FullName, "src", "StreamNest.App", "Resources");
        var files = Directory.GetFiles(resources, "Text*.resx");
        Assert.Equal(11, files.Length);
        static Dictionary<string,string> Read(string file) => XDocument.Load(file).Root!.Elements("data")
            .ToDictionary(x => (string)x.Attribute("name")!, x => (string)x.Element("value")!);
        var expected = Read(Path.Combine(resources, "Text.resx"));
        static string[] Args(string value) => System.Text.RegularExpressions.Regex.Matches(value, @"\{\d+[^}]*\}")
            .Select(x => x.Value).Order().ToArray();
        foreach (var file in files)
        {
            var values = Read(file);
            Assert.Equal(expected.Keys.Order(), values.Keys.Order());
            foreach (var (key, value) in values)
            {
                Assert.False(string.IsNullOrWhiteSpace(value));
                Assert.Equal(Args(expected[key]), Args(value));
            }
        }
    }
}
