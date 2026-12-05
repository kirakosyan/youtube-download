using StreamNest.App.Services;
using Xunit;

namespace StreamNest.Tests;

public sealed class LibroNestImportTests
{
    [Theory]
    [InlineData(@"C:\Downloads\A Robot Confessed. But Says the Victim Wasn't There. #Shorts.m4a")]
    [InlineData(@"D:\本 & Книги\Part + 100%23 #2.MP3")]
    public void ImportCarriesTheExactFilenameAsOneQueryParameter(string path)
    {
        var uri = Assert.IsType<Uri>(LibroNestImport.ForAudio(path));
        Assert.Equal("libronest", uri.Scheme);
        Assert.Equal("import", uri.Host);
        Assert.Empty(uri.Fragment);
        Assert.StartsWith("?path=", uri.Query);
        Assert.DoesNotContain("&", uri.Query);
        Assert.Equal(path, Uri.UnescapeDataString(uri.Query["?path=".Length..]));
    }

    [Theory]
    [InlineData(@"C:\Downloads\video.mp4")]
    [InlineData(@"C:\Downloads\audio.webm")]
    [InlineData(@"\\server\share\book.m4a")]
    [InlineData(@"\\?\C:\Downloads\book.m4a")]
    [InlineData(@"C:relative.mp3")]
    [InlineData(@"book.m4a")]
    [InlineData(@"C:\Downloads\book:stream.mp3")]
    public void UnsupportedLocationsAndFormatsHaveNoImportAction(string path)
        => Assert.Null(LibroNestImport.ForAudio(path));
}
