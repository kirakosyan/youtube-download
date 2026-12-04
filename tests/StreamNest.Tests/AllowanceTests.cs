using System.Text.Json;
using StreamNest.App.Services;
using Xunit;

namespace StreamNest.Tests;

public sealed class AllowanceTests
{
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
