using System.Text.Json;
using StreamNest.App.Services;
using Xunit;

namespace StreamNest.Tests;

public sealed class AllowanceTests
{
    [Theory]
    [InlineData("null")]
    [InlineData("""{"Used":-1}""")]
    [InlineData("""{"Used":6}""")]
    [InlineData("{}")]
    [InlineData("{")]
    public async Task InvalidUsageLeavesTheCounterUnavailableAndPreservesTheJournal(string json)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var journal = Path.Combine(dir.FullName, "usage.json");
            await File.WriteAllTextAsync(journal, json);
            var meter = new FreeAllowance(dir.FullName);
            Assert.Null(meter.Remaining());
            var output = Path.Combine(dir.FullName, "test.mp3");
            var error = await Record.ExceptionAsync(() => meter.TrySaveAsync(output, () => File.WriteAllTextAsync(output, "test")));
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
            var first = meter.TrySaveAsync(path, async () =>
            {
                entered.SetResult();
                await finish.Task;
                await File.WriteAllTextAsync(path, "saved");
            });
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await Assert.ThrowsAsync<IOException>(() => new FreeAllowance(dir.FullName)
                    .TrySaveAsync(Path.Combine(dir.FullName, "second"), () => throw new Exception()));
            }
            finally { finish.SetResult(); await first; }
            Assert.Equal(4, meter.Remaining());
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
                JsonSerializer.Serialize(new { Used = 2, Pending = pending }));
            var meter = new FreeAllowance(dir.FullName);
            Assert.Equal(expectedRemaining, meter.Remaining());
            var next = Path.Combine(dir.FullName, "next.mp4");
            Assert.True(await meter.TrySaveAsync(next, () => File.WriteAllTextAsync(next, "saved")));
            Assert.Equal(expectedRemaining - 1, meter.Remaining());
        }
        finally { dir.Delete(true); }
    }
}
