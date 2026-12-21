using System.Diagnostics;
using System.Text.Json;
using StreamNest.Core;
using Xunit;

namespace StreamNest.Tests;

public class AudiobookExportTests
{
    [Theory]
    [InlineData("m4a", "aac")]
    [InlineData("mp3", "libmp3lame")]
    public async Task ArtworkDoesNotTruncateAudioAndChapterTitlesRoundTrip(string extension, string codec)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var ffmpeg = MediaProcessor.Locate(null)!;
            var path = Path.Combine(dir.FullName, "source." + extension);
            await MediaProcessor.ExecuteAsync(ffmpeg, ["-f", "lavfi", "-i", "sine=duration=30", "-c:a", codec, path], default);
            var cover = Path.Combine(dir.FullName, "cover.jpg");
            await MediaProcessor.ExecuteAsync(ffmpeg, ["-f", "lavfi", "-i", "color=c=green:s=100x100", "-frames:v", "1", cover], default);
            var details = new MediaDetails("A title", "Channel", [])
            {
                Duration = TimeSpan.FromSeconds(30),
                Chapters = [new(TimeSpan.Zero, "Opening"), new(TimeSpan.FromSeconds(15), "Act #2; A=B")]
            };
            var output = Path.Combine(dir.FullName, "book." + extension);
            await MediaProcessor.TagAudioAsync(ffmpeg, path, details, cover, output, dir.FullName, default);
            var start = new ProcessStartInfo(Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe"))
                { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            foreach (var arg in new[] { "-v", "error", "-show_format", "-show_streams", "-show_chapters", "-of", "json", output })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            using var json = await JsonDocument.ParseAsync(process.StandardOutput.BaseStream);
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
            var root = json.RootElement;
            var duration = double.Parse(root.GetProperty("format").GetProperty("duration").GetString()!,
                System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(duration, 29.9, 30.2);
            Assert.Equal("Channel", root.GetProperty("format").GetProperty("tags").GetProperty("artist").GetString());
            Assert.Contains(root.GetProperty("streams").EnumerateArray(),
                s => s.GetProperty("disposition").GetProperty("attached_pic").GetInt32() == 1);
            var chapters = root.GetProperty("chapters");
            Assert.Equal(2, chapters.GetArrayLength());
            Assert.Equal("15.000000", chapters[1].GetProperty("start_time").GetString());
            Assert.Equal("Act #2; A=B", chapters[1].GetProperty("tags").GetProperty("title").GetString());
        }
        finally { dir.Delete(true); }
    }
}
