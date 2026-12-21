using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace StreamNest.Core;

internal static class MediaProcessor
{
    public static string? Locate(string? supplied)
    {
        if (supplied is not null)
            return Path.IsPathFullyQualified(supplied) && File.Exists(supplied) ? supplied :
                throw new FileNotFoundException("Supply an absolute path to FFmpeg.", supplied);
        if (!OperatingSystem.IsWindows()) return null;
        var bundled = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "win-x64", "ffmpeg.exe");
        return File.Exists(bundled) ? bundled : null;
    }

    public static Task RunAsync(string executable, string source, string? soundtrack, string output,
        int? audioKbps, CancellationToken ct)
    {
        var args = new List<string> { "-i", source };
        if (soundtrack is not null)
            args.AddRange(["-i", soundtrack, "-map", "0:v:0", "-map", "1:a:0", "-c", "copy"]);
        else if (audioKbps is int bitrate)
            args.AddRange(["-map", "0:a:0", "-c:a", "libmp3lame", "-b:a", bitrate.ToString(CultureInfo.InvariantCulture) + "k"]);
        else
            args.AddRange(["-map", "0:a:0", "-c:a", "copy"]);
        args.Add(output);
        return ExecuteAsync(executable, args, ct);
    }

    public static async Task TagAudioAsync(string executable, string source, MediaDetails details, string? cover,
        string output, string directory, CancellationToken ct)
    {
        var metadata = new StringBuilder(";FFMETADATA1\n");
        void Tag(string name, string value)
        {
            var escaped = value.Replace("\\", "\\\\").Replace("=", "\\=").Replace(";", "\\;").Replace("#", "\\#")
                .Replace("\r", "").Replace("\n", " ");
            metadata.Append(name).Append('=').Append(escaped).Append('\n');
        }
        Tag("title", details.Title);
        Tag("album", details.Title);
        // M4A has no publisher field, so the artist carries the author there.
        Tag("artist", details.Author);
        Tag("publisher", details.Author);
        for (int i = 0; i < details.Chapters.Count; i++)
        {
            var chapter = details.Chapters[i];
            var end = i + 1 < details.Chapters.Count ? details.Chapters[i + 1].Start : details.Duration;
            if (end is null || end <= chapter.Start) continue;
            metadata.Append("[CHAPTER]\nTIMEBASE=1/1000\n");
            Tag("START", ((long)chapter.Start.TotalMilliseconds).ToString(CultureInfo.InvariantCulture));
            Tag("END", ((long)end.Value.TotalMilliseconds).ToString(CultureInfo.InvariantCulture));
            Tag("title", chapter.Title);
        }
        var metadataPath = Path.Combine(directory, "chapters.ffmeta");
        await File.WriteAllTextAsync(metadataPath, metadata.ToString(), new UTF8Encoding(false), ct).ConfigureAwait(false);
        var args = new List<string> { "-i", source, "-f", "ffmetadata", "-i", metadataPath };
        if (cover is not null) args.AddRange(["-i", cover]);
        args.AddRange(["-map", "0:a:0", "-map_metadata", "1", "-map_chapters", "1", "-c:a", "copy"]);
        if (cover is not null)
            args.AddRange(["-map", "2:v:0", "-c:v", "mjpeg", "-disposition:v:0", "attached_pic",
                "-metadata:s:v:0", "title=Cover", "-metadata:s:v:0", "comment=Cover (front)"]);
        args.Add(output);
        await ExecuteAsync(executable, args, ct).ConfigureAwait(false);
    }

    internal static async Task ExecuteAsync(string executable, IEnumerable<string> args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        };
        foreach (var arg in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-n" }.Concat(args))
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Could not start FFmpeg.");
        var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }
        var message = await error.ConfigureAwait(false);
        if (process.ExitCode != 0) throw new IOException("Media processing failed: " + message.Trim());
    }
}
