using System.Diagnostics;
using System.Globalization;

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

    public static async Task RunAsync(string executable, string source, string? soundtrack, string output,
        int? mp3Kbps, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
        };
        void Add(params string[] args)
        {
            foreach (var arg in args) start.ArgumentList.Add(arg);
        }
        Add("-nostdin", "-hide_banner", "-loglevel", "error", "-n", "-i", source);
        if (soundtrack is not null)
            Add("-i", soundtrack, "-map", "0:v:0", "-map", "1:a:0", "-c", "copy");
        else
            Add("-map", "0:a:0", "-c:a", "libmp3lame", "-b:a", mp3Kbps!.Value.ToString(CultureInfo.InvariantCulture) + "k");
        Add(output);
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
