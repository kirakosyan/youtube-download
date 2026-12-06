using System.Text;
using YoutubeExplode.Videos.ClosedCaptions;

namespace StreamNest.Core;

internal static class CaptionFile
{
    public static async Task WriteAsync(string path, IReadOnlyList<ClosedCaption> cues, CancellationToken ct)
    {
        if (cues.Count == 0) throw new IOException("The selected caption track is empty.");
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        for (int i = 0; i < cues.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var cue = cues[i];
            await writer.WriteLineAsync(FormattableString.Invariant(
                $"{i + 1}\n{Timestamp(cue.Offset)} --> {Timestamp(cue.Offset + cue.Duration)}\n{cue.Text}\n")).ConfigureAwait(false);
        }
    }

    private static string Timestamp(TimeSpan time) => FormattableString.Invariant(
        $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00},{time.Milliseconds:000}");
}
