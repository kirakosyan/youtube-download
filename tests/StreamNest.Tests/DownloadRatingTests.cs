using StreamNest.App.Services;
using Xunit;

namespace StreamNest.Tests;

public sealed class DownloadRatingTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(5, false)]
    public void ExistingFreeDownloadsAreCountedWhenTheFeatureIsIntroduced(int previous, bool expected)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            Assert.Equal(expected, new DownloadRating(dir.FullName).RecordSuccess(previous));
            Assert.Equal(previous == 0, new DownloadRating(dir.FullName).RecordSuccess(previous + 1));
            Assert.False(new DownloadRating(dir.FullName).RecordSuccess(previous + 2));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task ConcurrentSubscriberDownloadsPromptExactlyOnceAcrossInstances()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
                Task.Run(() => new DownloadRating(dir.FullName).RecordSuccess(0))));
            Assert.Single(results, offered => offered);
        }
        finally { dir.Delete(true); }
    }
}
