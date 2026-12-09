using System.Diagnostics;
using System.Text.Json;
using StreamNest.Core;
using Xunit;

namespace StreamNest.Tests;

internal static class MediaProbe
{
    public static async Task<string[]> StreamTypesAsync(string path, CancellationToken ct)
    {
        var ffprobe = Path.Combine(Path.GetDirectoryName(MediaProcessor.Locate(null))!, "ffprobe.exe");
        var start = new ProcessStartInfo(ffprobe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "-v", "error", "-show_entries", "stream=codec_type:stream_disposition=attached_pic", "-of", "json", path })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        using var result = await JsonDocument.ParseAsync(process.StandardOutput.BaseStream, cancellationToken: ct);
        await process.WaitForExitAsync(ct);
        Assert.Equal(0, process.ExitCode);
        return result.RootElement.GetProperty("streams").EnumerateArray()
            .Where(s => s.GetProperty("disposition").GetProperty("attached_pic").GetInt32() == 0)
            .Select(s => s.GetProperty("codec_type").GetString()!).Order().ToArray();
    }

    public static async Task<string> AudioHashAsync(string path, CancellationToken ct)
    {
        var start = new ProcessStartInfo(MediaProcessor.Locate(null)!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "-v", "error", "-i", path, "-map", "0:a:0", "-c:a", "copy", "-f", "hash", "-hash", "sha256", "-" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var hash = (await process.StandardOutput.ReadToEndAsync(ct)).Trim();
        await process.WaitForExitAsync(ct);
        Assert.Equal(0, process.ExitCode);
        Assert.Matches("^SHA256=[a-fA-F0-9]{64}$", hash);
        return hash;
    }
}
