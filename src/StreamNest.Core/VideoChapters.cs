using System.Globalization;
using System.Text.RegularExpressions;

namespace StreamNest.Core;

internal static partial class VideoChapters
{
    // Creator descriptions commonly put the time first or last, with optional list punctuation.
    // The text is untrusted, and backtracking over a long run of spaces takes minutes.
    [GeneratedRegex(@"^\s*(?:[-*•]\s*)?(?:\[?(?<time>(?:\d+:)?\d{1,3}:[0-5]\d)\]?\s*[-–—|:]?\s+(?<title>.+)|(?<title>.+?)\s+[-–—|]?\s*\[?(?<time>(?:\d+:)?\d{1,3}:[0-5]\d)\]?)\s*$", RegexOptions.NonBacktracking)]
    private static partial Regex Timestamp();

    public static IReadOnlyList<MediaChapter> FromDescription(string description, TimeSpan? duration)
    {
        if (duration is null) return [];
        var chapters = new List<MediaChapter>();
        foreach (var line in description.Split('\n'))
        {
            var match = Timestamp().Match(line);
            if (!match.Success) continue;
            var seconds = 0L;
            foreach (var part in match.Groups["time"].Value.Split(':'))
            {
                if (!int.TryParse(part, CultureInfo.InvariantCulture, out var value) || seconds > 1000000)
                { seconds = -1; break; }
                seconds = seconds * 60 + value;
            }
            if (seconds < 0 || seconds >= duration.Value.TotalSeconds) continue;
            var start = TimeSpan.FromSeconds(seconds);
            if (chapters.Count == 0 ? seconds != 0 : start <= chapters[^1].Start) continue;
            var title = match.Groups["title"].Value.Trim().Trim('-', '–', '—', '|').Trim();
            if (title.Length > 0) chapters.Add(new(start, title));
        }
        return chapters.Count >= 2 ? chapters : [];
    }
}
