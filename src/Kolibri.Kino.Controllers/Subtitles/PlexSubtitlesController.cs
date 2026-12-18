using Kolibri.Kino.Core.Abstractions;
using Kolibri.Kino.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kolibri.Kino.Controllers.Subtitles;

/// <summary>
/// Copies the subtitle files Plex has for a movie (the ones its OpenSubtitles agent downloaded, and sidecar files it
/// found) into the Subs folder next to the movie file, so Kodi and the details window have some to start with. Only
/// the languages in Settings (Subtitle languages), and only text formats Kodi reads.
/// </summary>
public sealed class PlexSubtitlesController(IMediaServerSubtitles server, ISubtitleFolder folder, ISettingsStore settings,
    ILogger<PlexSubtitlesController>? logger = null)
{
    private readonly ILogger _log = logger ?? NullLogger<PlexSubtitlesController>.Instance;

    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["srt"] = ".srt", ["subrip"] = ".srt", ["ass"] = ".ass", ["ssa"] = ".ssa", ["vtt"] = ".vtt", ["webvtt"] = ".vtt", ["smi"] = ".smi",
    };

    /// <summary>ISO 639-1 (Settings) → the ISO 639-2 codes Plex may give for it.</summary>
    private static readonly Dictionary<string, string[]> LanguageCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["no"] = ["nor", "nob", "nno"], ["nb"] = ["nob", "nor"], ["nn"] = ["nno", "nor"], ["en"] = ["eng"], ["sv"] = ["swe"],
        ["da"] = ["dan"], ["de"] = ["ger", "deu"], ["fr"] = ["fre", "fra"], ["es"] = ["spa"], ["fi"] = ["fin"],
        ["nl"] = ["dut", "nld"], ["it"] = ["ita"], ["pt"] = ["por"], ["pl"] = ["pol"], ["is"] = ["ice", "isl"],
    };

    public bool IsConfigured => server.IsConfigured;

    /// <summary>The languages from Settings ("NO,EN").</summary>
    public IReadOnlyList<string> Languages =>
        (settings.Current.SubtitleLanguages is { Length: > 0 } l ? l : UserSettings.DefaultSubtitleLanguages)
        .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Writes the subtitles Plex has for <paramref name="imdbId"/> in <see cref="Languages"/> to the Subs folder next to
    /// <paramref name="videoPath"/>. Returns how many files were written (0 when Plex has none, or hasn't got the movie).
    /// </summary>
    public async Task<int> CopyToSubsAsync(string imdbId, string videoPath, CancellationToken ct = default)
    {
        if (!server.IsConfigured) return 0;
        var languages = Languages;
        var wanted = (await server.GetSubtitlesAsync(imdbId, ct).ConfigureAwait(false))
            .Where(s => Extensions.ContainsKey(s.Codec) && MatchesLanguage(s, languages))
            .ToList();

        var written = 0;
        foreach (var subtitle in wanted)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var content = await server.DownloadSubtitleAsync(subtitle, ct).ConfigureAwait(false);
                if (content.Length == 0) continue;
                var path = folder.SaveToSubs(videoPath, FileName(videoPath, subtitle), content);
                _log.LogInformation("Subtitle from Plex for {ImdbId}: {Path}", imdbId, path);
                written++;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Subtitle {Key} from Plex for {ImdbId} not saved: {Message}", subtitle.Key, imdbId, ex.Message);
            }
        }
        return written;
    }

    /// <summary>In one of <paramref name="languages"/> (ISO 639-1, e.g. "NO", "EN"); one without a language is left out.</summary>
    public static bool MatchesLanguage(MediaServerSubtitle subtitle, IReadOnlyList<string> languages)
    {
        var tag = subtitle.LanguageTag?.Split('-')[0];
        return languages.Any(language =>
        {
            string[] accepted = [language, .. LanguageCodes.GetValueOrDefault(language) ?? [], .. language.Equals("no", StringComparison.OrdinalIgnoreCase) ? ["nb", "nn"] : Array.Empty<string>()];
            return accepted.Any(a => a.Equals(tag, StringComparison.OrdinalIgnoreCase) || a.Equals(subtitle.LanguageCode, StringComparison.OrdinalIgnoreCase));
        });
    }

    /// <summary>"Movie.1080p.eng.srt", "Movie.1080p.nor.forced.srt", "Movie.1080p.eng.sdh.srt": named after the movie, as Kodi likes.</summary>
    public static string FileName(string videoPath, MediaServerSubtitle subtitle)
    {
        var language = subtitle.LanguageCode is { Length: > 0 } code ? code : subtitle.LanguageTag ?? "und";
        return Path.GetFileNameWithoutExtension(videoPath) + "." + language.ToLowerInvariant() +
               (subtitle.Forced ? ".forced" : "") + (subtitle.HearingImpaired ? ".sdh" : "") + Extensions[subtitle.Codec];
    }
}
