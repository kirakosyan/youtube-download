using System.Text.Json;
using StreamNest.App.Services;
using Xunit;

namespace StreamNest.Tests;

public sealed class AllowanceTests
{
    [Fact]
    public async Task CommittedDownloadSurvivesFinalUsageWriteFailureAndSpendsOneCredit()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var output = Path.Combine(dir.FullName, "saved.mp4");
            var blocked = Path.Combine(dir.FullName, "usage.json.tmp");
            var meter = new FreeAllowance(dir.FullName);
            var history = new DownloadHistory(dir.FullName);
            var job = new DownloadJob(Guid.NewGuid(), DateTimeOffset.Now, "link", "Reel",
                new(StreamNest.Core.MediaKind.Video, "mp4", "MP4", null, null, false), dir.FullName,
                State: JobState.Saving, Path: output);
            history.Write(job);
            Assert.True(await meter.TrySaveAsync(output, async record =>
            {
                await File.WriteAllTextAsync(output, "saved");
                record(await FileReceipt.CaptureAsync(output));
                Directory.CreateDirectory(blocked);
            }));
            history.Write(job with { State = JobState.Saved });
            Assert.Equal("saved", await File.ReadAllTextAsync(output));
            Assert.True(new DownloadHistory(dir.FullName).AlreadyCompleted(job.Id));
            Assert.Equal(output, Assert.Single(history.Read()).Path);
            Assert.Equal(4, new FreeAllowance(dir.FullName).GetStatus().Remaining);
            Directory.Delete(blocked);
            var next = Path.Combine(dir.FullName, "next.mp4");
            Assert.True(await new FreeAllowance(dir.FullName).TrySaveAsync(next, _ => File.WriteAllTextAsync(next, "saved")));
            File.Delete(output);
            Assert.Equal(3, new FreeAllowance(dir.FullName).GetStatus().Remaining);
        }
        finally { dir.Delete(true); }
    }

    private sealed class TestClock(DateTimeOffset now, TimeZoneInfo? zone = null) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => zone ?? TimeZoneInfo.Utc;
    }

    [Fact]
    public async Task AllowanceResetsAtLocalMidnightAcrossTheYearWithoutRestarting()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+01", TimeSpan.FromHours(1), "UTC+01", "UTC+01");
        var clock = new TestClock(new DateTimeOffset(2026, 12, 31, 22, 59, 59, TimeSpan.Zero), zone);
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var meter = new FreeAllowance(dir.FullName, clock);
            var january = new DateOnly(2027, 1, 1);
            for (var i = 0; i < FreeAllowance.Limit; i++)
            {
                var path = Path.Combine(dir.FullName, i.ToString());
                Assert.True(await meter.TrySaveAsync(path, _ => File.WriteAllTextAsync(path, "saved")));
            }
            Assert.Equal(new MonthlyAllowance(0, january), meter.GetStatus());
            var next = Path.Combine(dir.FullName, "next");
            Assert.False(await meter.TrySaveAsync(next, _ => throw new InvalidOperationException()));
            clock.Now = clock.Now.AddSeconds(1);
            Assert.Equal(new MonthlyAllowance(5, january.AddMonths(1)), meter.GetStatus());
            Assert.True(await meter.TrySaveAsync(next, _ => File.WriteAllTextAsync(next, "saved")));
            Assert.Equal(4, new FreeAllowance(dir.FullName, clock).GetStatus().Remaining);
            clock.Now = clock.Now.AddSeconds(-1);
            Assert.Equal(new MonthlyAllowance(4, january), meter.GetStatus());
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CorrectingAFutureClockPreservesSpentCreditsAndResetsNextMonth(bool readStatusFirst)
    {
        var clock = new TestClock(new DateTimeOffset(2027, 9, 14, 8, 0, 0, TimeSpan.Zero));
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var meter = new FreeAllowance(dir.FullName, clock);
            for (var i = 0; i < FreeAllowance.Limit; i++)
            {
                var path = Path.Combine(dir.FullName, $"future-{i}");
                Assert.True(await meter.TrySaveAsync(path, _ => File.WriteAllTextAsync(path, "saved")));
            }
            clock.Now = clock.Now.AddMonths(-6);
            if (readStatusFirst)
                Assert.Equal(new MonthlyAllowance(0, new DateOnly(2027, 4, 1)), meter.GetStatus());
            else
                Assert.False(await meter.TrySaveAsync(Path.Combine(dir.FullName, "blocked"), _ => throw new InvalidOperationException()));

            // No intervening save to persist a correction. A new window must still reset in April.
            clock.Now = new DateTimeOffset(2027, 4, 1, 0, 0, 0, TimeSpan.Zero);
            var reopened = new FreeAllowance(dir.FullName, clock);
            Assert.Equal(new MonthlyAllowance(5, new DateOnly(2027, 5, 1)), reopened.GetStatus());
            var next = Path.Combine(dir.FullName, "next");
            Assert.True(await reopened.TrySaveAsync(next, _ => File.WriteAllTextAsync(next, "saved")));
            Assert.Equal(4, reopened.GetStatus().Remaining);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CorrectingTheClockKeepsAnInterruptedReservation(bool completed)
    {
        var clock = new TestClock(new DateTimeOffset(2027, 3, 12, 12, 0, 0, TimeSpan.Zero));
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(dir.FullName, "audio.m4a");
            if (completed) await File.WriteAllTextAsync(file, "saved");
            var journal = Path.Combine(dir.FullName, "usage.json");
            await File.WriteAllTextAsync(journal, JsonSerializer.Serialize(new { Used = 4, Pending = file, Receipt = completed ? await FileReceipt.CaptureAsync(file) : null, Month = new DateOnly(2027, 9, 1) }));
            var meter = new FreeAllowance(dir.FullName, clock);
            var expected = new MonthlyAllowance(completed ? 0 : 1, new DateOnly(2027, 4, 1));
            Assert.Equal(expected, meter.GetStatus());
            Assert.Equal(expected, new FreeAllowance(dir.FullName, clock).GetStatus());
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TransferSpanningLeapDayAndMarchUsesItsReservationMonth(bool succeeds)
    {
        var clock = new TestClock(new DateTimeOffset(2028, 2, 29, 23, 59, 59, TimeSpan.Zero));
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var meter = new FreeAllowance(dir.FullName, clock);
            var file = Path.Combine(dir.FullName, "audio.m4a");
            Assert.Equal(new DateOnly(2028, 3, 1), meter.GetStatus().ResetsOn);
            Task Save(Action<FileReceipt> _)
            {
                clock.Now = clock.Now.AddSeconds(1);
                return succeeds ? File.WriteAllTextAsync(file, "saved") : Task.FromCanceled(new CancellationToken(true));
            }
            if (succeeds) Assert.True(await meter.TrySaveAsync(file, Save));
            else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => meter.TrySaveAsync(file, Save));
            Assert.Equal(new MonthlyAllowance(5, new DateOnly(2028, 4, 1)), meter.GetStatus());
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(30, 1)]
    [InlineData(29, 5)]
    public async Task LegacyJournalUsesItsLastWriteMonthInDeviceTime(int utcDay, int remaining)
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+02", TimeSpan.FromHours(2), "UTC+02", "UTC+02");
        var clock = new TestClock(new DateTimeOffset(2027, 5, 2, 0, 0, 0, TimeSpan.Zero), zone);
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var journal = Path.Combine(dir.FullName, "usage.json");
            var path = Path.Combine(dir.FullName, "completed.mp4");
            await File.WriteAllTextAsync(path, "saved");
            await File.WriteAllTextAsync(journal, JsonSerializer.Serialize(new { Used = 4, Pending = path }));
            File.SetLastWriteTimeUtc(journal, new DateTime(2027, 4, utcDay, 23, 0, 0, DateTimeKind.Utc));
            var meter = new FreeAllowance(dir.FullName, clock);
            Assert.Equal(new MonthlyAllowance(remaining, new DateOnly(2027, 6, 1)), meter.GetStatus());
            clock.Now = clock.Now.AddMonths(1);
            Assert.Equal(5, meter.GetStatus().Remaining);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(5, 0, false, "€2.99", false)]
    [InlineData(5, 5, false, "€2.99", false)]
    [InlineData(2, 3, false, "€2.99", true)]
    [InlineData(0, 0, false, "€2.99", false)]
    [InlineData(0, 1, false, "€2.99", true)]
    [InlineData(0, 1, false, null, false)]
    [InlineData(0, 1, false, " ", false)]
    [InlineData(0, 1, true, "€2.99", false)]
    [InlineData(null, 1, false, "€2.99", false)]
    public void UpgradeRequiresAnOverLimitSelectionAndAStorePrice(int? remaining, int count, bool subscribed, string? price, bool expected)
    {
        Assert.Equal(expected, new MonthlyAllowance(remaining, new DateOnly(2027, 1, 1)).CanOfferUpgrade(count, subscribed, price));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"Used":-1}""")]
    [InlineData("""{"Used":6}""")]
    [InlineData("{}")]
    [InlineData("""{"Used":1,"Month":"2026-12-15"}""")]
    [InlineData("{")]
    public async Task InvalidUsageLeavesTheCounterUnavailableAndPreservesTheJournal(string json)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var journal = Path.Combine(dir.FullName, "usage.json");
            await File.WriteAllTextAsync(journal, json);
            var meter = new FreeAllowance(dir.FullName);
            Assert.Null(meter.GetStatus().Remaining);
            var output = Path.Combine(dir.FullName, "test.mp3");
            var error = await Record.ExceptionAsync(() => meter.TrySaveAsync(output, _ => File.WriteAllTextAsync(output, "test")));
            Assert.True(error is JsonException or InvalidDataException);
            Assert.False(File.Exists(output));
            Assert.Equal(json, await File.ReadAllTextAsync(journal));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task ASecondWindowCannotReserveTheSameFreeDownload()
    {
        var dir = Directory.CreateTempSubdirectory();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var meter = new FreeAllowance(dir.FullName);
            var path = Path.Combine(dir.FullName, "first");
            var first = meter.TrySaveAsync(path, async _ =>
            {
                entered.SetResult();
                await finish.Task;
                await File.WriteAllTextAsync(path, "saved");
            });
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Assert.ThrowsAsync<IOException>(() => new FreeAllowance(dir.FullName)
                    .TrySaveAsync(Path.Combine(dir.FullName, "second"), _ => throw new Exception()));
            }
            finally { finish.SetResult(); await first; }
            Assert.Equal(4, meter.GetStatus().Remaining);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 3)]
    public async Task InterruptedTransfersAreReconciledOnRestart(bool completed, int expectedRemaining)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var pending = Path.Combine(dir.FullName, "interrupted.mp4");
            if (completed) await File.WriteAllTextAsync(pending, "saved");
            await File.WriteAllTextAsync(Path.Combine(dir.FullName, "usage.json"),
                JsonSerializer.Serialize(new { Used = 2, Pending = pending, Receipt = completed ? await FileReceipt.CaptureAsync(pending) : null }));
            var meter = new FreeAllowance(dir.FullName);
            Assert.Equal(expectedRemaining, meter.GetStatus().Remaining);
            var next = Path.Combine(dir.FullName, "next.mp4");
            Assert.True(await meter.TrySaveAsync(next, _ => File.WriteAllTextAsync(next, "saved")));
            Assert.Equal(expectedRemaining - 1, meter.GetStatus().Remaining);
        }
        finally { dir.Delete(true); }
    }
}
