namespace Kolibri.Kino.Core.Abstractions;

/// <summary>
/// A subtitle file the media server (Plex) has for a movie and can hand out: one it downloaded itself (its OpenSubtitles
/// agent) or a sidecar file it found. Subtitles built into the video file are not listed: they have no file of their own.
/// </summary>
/// <param name="Key">The server's address for the file, e.g. "/library/streams/1234".</param>
/// <param name="Codec">The format, e.g. "srt", "ass", "vtt".</param>
/// <param name="LanguageCode">ISO 639-2, e.g. "eng", "nor"; null when unknown.</param>
/// <param name="LanguageTag">The short tag Plex gives too, e.g. "en", "nb"; null on older servers.</param>
public sealed record MediaServerSubtitle(string Key, string Codec, string? LanguageCode, string? LanguageTag, bool Forced, bool HearingImpaired);

/// <summary>The subtitle files a media server (Plex) has for the movies it knows.</summary>
public interface IMediaServerSubtitles
{
    /// <summary>False when no server/token is configured.</summary>
    bool IsConfigured { get; }

    /// <summary>The subtitle files the server has for the movie; empty when it doesn't have the movie.</summary>
    Task<IReadOnlyList<MediaServerSubtitle>> GetSubtitlesAsync(string imdbId, CancellationToken ct = default);

    /// <summary>The subtitle file's content.</summary>
    Task<byte[]> DownloadSubtitleAsync(MediaServerSubtitle subtitle, CancellationToken ct = default);
}
