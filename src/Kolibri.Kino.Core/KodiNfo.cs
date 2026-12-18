using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Kolibri.Kino.Core.Models;
using OMDbApiNet.Model;

namespace Kolibri.Kino.Core;

/// <summary>
/// Kodi .nfo files (https://kodi.wiki/view/NFO_files): for a movie "&lt;video file name&gt;.nfo" next to the video file;
/// for a series "tvshow.nfo" in its folder and "&lt;episode file name&gt;.nfo" next to each episode. They hold the
/// library's details, so Kodi builds its library from them instead of guessing from the names.
/// </summary>
/// <remarks>
/// Every file carries <see cref="Marker"/> in an XML comment, which Kodi ignores. Leftover-file cleanup deletes
/// .nfo files from uploaders but keeps the ones with the marker (<see cref="IsWrittenByKino"/>).
/// Artwork is given as URLs (&lt;thumb aspect="poster"&gt;), which Kodi downloads itself, so no .jpg files are
/// written for the cleanup to delete.
/// </remarks>
public static partial class KodiNfo
{
    /// <summary>Text in the comment at the top of every .nfo Kino writes.</summary>
    public const string Marker = "Written by Kolibri.Kino";

    private const int HeadLength = 1024;

    /// <summary>Where the .nfo for <paramref name="videoPath"/> goes: same folder and name, extension .nfo.</summary>
    public static string PathFor(string videoPath) => Path.ChangeExtension(videoPath, ".nfo");

    /// <summary>A series' .nfo: "tvshow.nfo" in its folder.</summary>
    public static string TvShowPathFor(string seriesFolder) => Path.Combine(seriesFolder, "tvshow.nfo");

    /// <summary>True when <paramref name="nfoText"/> (or its start) is a file Kino wrote.</summary>
    public static bool IsKinoText(string nfoText) => nfoText.Contains(Marker, StringComparison.Ordinal);

    /// <summary>
    /// True when <paramref name="path"/> is an .nfo file Kino wrote. Reads only the start of the file; a file that
    /// can't be read counts as not Kino's.
    /// </summary>
    public static bool IsWrittenByKino(string path)
    {
        if (!path.EndsWith(".nfo", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var buffer = new char[HeadLength];
            var read = reader.ReadBlock(buffer, 0, buffer.Length);
            return IsKinoText(new string(buffer, 0, read));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The .nfo text for a movie: UTF-8 XML with a &lt;movie&gt; root.</summary>
    public static string ForMovie(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var movie = new XElement("movie");
        Add(movie, "title", item.Title);
        Add(movie, "year", Year(item.Year));

        AddImdbRating(movie, item);

        Add(movie, "plot", item.Plot);
        Add(movie, "runtime", Minutes(item.Runtime));
        if (Value(item.Poster) is { } poster) movie.Add(new XElement("thumb", new XAttribute("aspect", "poster"), poster));
        Add(movie, "mpaa", item.Rated);
        if (Value(item.ImdbId) is { } imdbId)
            movie.Add(new XElement("uniqueid", new XAttribute("type", "imdb"), new XAttribute("default", "true"), imdbId));
        AddList(movie, "genre", item.Genre);
        AddList(movie, "country", item.Country);
        AddList(movie, "credits", item.Writer, stripNotes: true);
        AddList(movie, "director", item.Director);
        Add(movie, "premiered", Premiered(item.Released));
        Add(movie, "studio", item.Production);

        AddActors(movie, item.Actors);
        return Save(movie);
    }

    /// <summary>A series' tvshow.nfo: UTF-8 XML with a &lt;tvshow&gt; root.</summary>
    public static string ForTvShow(Item series)
    {
        ArgumentNullException.ThrowIfNull(series);

        var show = new XElement("tvshow");
        Add(show, "title", series.Title);
        Add(show, "year", Year(series.Year));
        AddImdbRating(show, series);
        Add(show, "plot", series.Plot);
        if (Value(series.Poster) is { } poster) show.Add(new XElement("thumb", new XAttribute("aspect", "poster"), poster));
        Add(show, "mpaa", series.Rated);
        if (Value(series.ImdbId) is { } imdbId)
            show.Add(new XElement("uniqueid", new XAttribute("type", "imdb"), new XAttribute("default", "true"), imdbId));
        AddList(show, "genre", series.Genre);
        AddList(show, "country", series.Country);
        Add(show, "premiered", Premiered(series.Released));
        // OMDb's years: "2005–2013" ended, "2018–" still running.
        if (Value(series.Year) is { } years && years.Length > 4)
            show.Add(new XElement("status", years.TrimEnd().EndsWith('–') || years.TrimEnd().EndsWith('-') ? "Continuing" : "Ended"));
        AddActors(show, series.Actors);
        return Save(show);
    }

    /// <summary>
    /// The .nfo for an episode file: one &lt;episodedetails&gt; per episode in it. A file with several episodes
    /// ("S01E01E02") gets several, one after the other, as Kodi expects.
    /// </summary>
    public static string ForEpisodes(Item series, IReadOnlyList<SeriesEpisode> episodes)
    {
        ArgumentNullException.ThrowIfNull(series);
        if (episodes.Count == 0) throw new ArgumentException("No episodes.", nameof(episodes));

        var text = new StringBuilder();
        for (var i = 0; i < episodes.Count; i++)
        {
            var e = episodes[i];
            var details = new XElement("episodedetails");
            Add(details, "title", e.Title);
            Add(details, "showtitle", series.Title);
            if (e.Rating is > 0 and var rating)
                details.Add(new XElement("ratings", new XElement("rating",
                    new XAttribute("name", "default"), new XAttribute("max", "10"), new XAttribute("default", "true"),
                    new XElement("value", rating.ToString("0.0", CultureInfo.InvariantCulture)))));
            details.Add(new XElement("season", e.SeasonNumber), new XElement("episode", e.EpisodeNumber));
            Add(details, "plot", e.Plot);
            if (e.RuntimeMinutes is > 0 and var minutes) details.Add(new XElement("runtime", minutes));
            if (Value(e.StillUrl) is { } still) details.Add(new XElement("thumb", still));
            if (Value(e.ImdbId) is { } imdbId)
                details.Add(new XElement("uniqueid", new XAttribute("type", "imdb"), new XAttribute("default", "true"), imdbId));
            if (e.AirDate is { } aired) details.Add(new XElement("aired", aired.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

            // The declaration and marker once, at the top; then the episodes.
            var one = Save(details);
            text.Append(i == 0 ? one : one[(one.IndexOf("<episodedetails", StringComparison.Ordinal))..]);
            if (!one.EndsWith('\n')) text.AppendLine();
        }
        return text.ToString();
    }

    private static void AddImdbRating(XElement parent, Item item)
    {
        if (Number(item.ImdbRating) is not { } rating) return;
        var imdb = new XElement("rating",
            new XAttribute("name", "imdb"), new XAttribute("max", "10"), new XAttribute("default", "true"),
            new XElement("value", rating.ToString("0.0", CultureInfo.InvariantCulture)));
        if (Votes(item.ImdbVotes) is { } votes) imdb.Add(new XElement("votes", votes));
        parent.Add(new XElement("ratings", imdb));
    }

    private static void AddActors(XElement parent, string? actors)
    {
        var order = 0;
        foreach (var name in Split(actors))
            parent.Add(new XElement("actor", new XElement("name", name), new XElement("order", order++)));
    }

    /// <summary>UTF-8 XML with the declaration and the <see cref="Marker"/> comment before <paramref name="root"/>.</summary>
    private static string Save(XElement root)
    {
        var document = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), new XComment($" {Marker} "), root);
        var text = new StringBuilder();
        using (var writer = XmlWriter.Create(new Utf8StringWriter(text), new XmlWriterSettings { Indent = true, IndentChars = "    " }))
            document.Save(writer);
        return text.ToString();
    }

    private static void Add(XElement parent, string name, string? value)
    {
        if (Value(value) is { } v) parent.Add(new XElement(name, v));
    }

    private static void AddList(XElement parent, string name, string? values, bool stripNotes = false)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in Split(values))
        {
            // OMDb writers: "Jonathan Nolan (screenplay), Christopher Nolan (story)".
            var value = stripNotes ? Notes().Replace(raw, "").Trim() : raw;
            if (value.Length > 0 && seen.Add(value)) parent.Add(new XElement(name, value));
        }
    }

    private static IEnumerable<string> Split(string? values) =>
        Value(values) is { } v ? v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];

    /// <summary>OMDb writes "N/A" for a missing value.</summary>
    private static string? Value(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim().Equals("N/A", StringComparison.OrdinalIgnoreCase) ? null : value.Trim();

    private static string? Year(string? year) => Value(year) is { } y && FirstNumber().Match(y) is { Success: true } m ? m.Value : null;

    private static string? Minutes(string? runtime) => Value(runtime) is { } r && FirstNumber().Match(r) is { Success: true } m ? m.Value : null;

    private static double? Number(string? value) =>
        double.TryParse(Value(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static string? Votes(string? votes) =>
        Value(votes)?.Replace(",", "", StringComparison.Ordinal) is { } v && long.TryParse(v, out var n) ? n.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>OMDb's "16 Jul 2010" as Kodi's "2010-07-16".</summary>
    private static string? Premiered(string? released) =>
        Value(released) is { } r && DateTime.TryParseExact(r, ["d MMM yyyy", "dd MMM yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;

    [GeneratedRegex(@"\d+")]
    private static partial Regex FirstNumber();

    [GeneratedRegex(@"\s*\([^)]*\)")]
    private static partial Regex Notes();

    /// <summary>A StringWriter that declares UTF-8, so the XML declaration says what the file is saved as.</summary>
    private sealed class Utf8StringWriter(StringBuilder builder) : StringWriter(builder, CultureInfo.InvariantCulture)
    {
        public override Encoding Encoding => new UTF8Encoding(false);
    }
}
