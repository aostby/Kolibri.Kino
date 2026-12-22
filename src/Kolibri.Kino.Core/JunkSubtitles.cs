using System.Text;
using System.Text.RegularExpressions;

namespace Kolibri.Kino.Core;

/// <summary>
/// Recognises .srt files that aren't subtitles for the movie: empty ones, and a release group's ad, such as YTS's
/// "Provided by YTS.MX / Find the official YIFY movies site at https://YTS.MX" (267 bytes, 4 lines) next to its movies.
/// Leftover-file cleanup deletes them.
/// </summary>
/// <remarks>
/// Size alone doesn't do: forced subtitles (only the foreign-language parts) are often a few hundred bytes, and YTS puts
/// its two ad lines at the start of those too. So a file is junk only when every line in it is an ad (a web address or
/// a "downloaded from"-like phrase). One line of real dialogue keeps it. A file that isn't .srt inside (no "-->" lines,
/// another format named .srt) is kept, as is anything larger than <see cref="MaxJunkBytes"/>.
/// </remarks>
public static partial class JunkSubtitles
{
    /// <summary>Larger files are never junk: an ad is a few hundred bytes, and reading big files would slow the cleanup.</summary>
    public const long MaxJunkBytes = 16 * 1024;

    private static readonly string[] AdPhrases =
    [
        "yts", "yify", "opensubtitles", "subscene", "addic7ed", "podnapisi", "subdl",
        "downloaded from", "download more movies", "provided by", "subtitles by", "subtitle by", "synced by",
        "sync by", "ripped by", "encoded by", "advertise your product", "support us and become vip",
    ];

    /// <summary>A web address: http(s)://, www., or name.tld with a top-level domain these sites use.</summary>
    [GeneratedRegex(@"https?://|www\.|\b[a-z0-9-]+\.(com|org|net|info|mx|lt|bz|gg|am|ag|ws|to|tv|me|io|is|cc|nz|re|se|ch|lol|xyz|club|site|top)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebAddress();

    /// <summary>Junk: <paramref name="path"/> is an .srt file that is empty or holds nothing but ads.</summary>
    public static bool IsJunkFile(string path)
    {
        if (!path.EndsWith(".srt", StringComparison.OrdinalIgnoreCase)) return false;
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > MaxJunkBytes) return false;
        try
        {
            return IsJunk(Read(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Junk: <paramref name="srt"/> (an .srt file's text) is empty, or every subtitle in it is an ad.</summary>
    public static bool IsJunk(string srt)
    {
        if (string.IsNullOrWhiteSpace(srt)) return true;

        var cues = Cues(srt).ToList();
        // No "-->" lines: not .srt inside (another format named .srt); not ours to judge.
        if (cues.Count == 0) return false;
        return cues.All(IsAd);
    }

    /// <summary>An ad, or nothing but tags and punctuation: a web address or one of <see cref="AdPhrases"/>.</summary>
    public static bool IsAd(string text)
    {
        if (WebAddress().IsMatch(text)) return true;
        var lower = text.ToLowerInvariant();
        if (AdPhrases.Any(lower.Contains)) return true;
        // Blank or only tags (<i></i>, {\an8}) and punctuation: says nothing.
        var words = Regex.Replace(text, @"<[^>]*>|\{[^}]*\}", "");
        return !words.Any(char.IsLetterOrDigit);
    }

    /// <summary>Each subtitle's text: the lines after a "-->" line up to the next blank line.</summary>
    private static IEnumerable<string> Cues(string srt)
    {
        StringBuilder? text = null;
        foreach (var raw in srt.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (line.Contains("-->", StringComparison.Ordinal))
            {
                if (text is not null) yield return text.ToString();
                text = new StringBuilder();
            }
            else if (line.Length == 0)
            {
                if (text is not null) yield return text.ToString();
                text = null;
            }
            else text?.AppendLine(line);
        }
        if (text is not null) yield return text.ToString();
    }

    /// <summary>The text, as UTF-8 (BOM or not), else Windows-1252-like Latin-1; for finding ads either does.</summary>
    private static string Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }
}
