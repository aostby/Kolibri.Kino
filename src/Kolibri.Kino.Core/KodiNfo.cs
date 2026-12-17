using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using OMDbApiNet.Model;

namespace Kolibri.Kino.Core;

/// <summary>
/// Kodi movie .nfo files (https://kodi.wiki/view/NFO_files/Movies): "&lt;video file name&gt;.nfo" next to the video
/// file, with the library's details, so Kodi builds its library from them instead of guessing from the name.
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

        if (Number(item.ImdbRating) is { } rating)
        {
            var imdb = new XElement("rating",
                new XAttribute("name", "imdb"), new XAttribute("max", "10"), new XAttribute("default", "true"),
                new XElement("value", rating.ToString("0.0", CultureInfo.InvariantCulture)));
            if (Votes(item.ImdbVotes) is { } votes) imdb.Add(new XElement("votes", votes));
            movie.Add(new XElement("ratings", imdb));
        }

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

        var order = 0;
        foreach (var name in Split(item.Actors))
            movie.Add(new XElement("actor", new XElement("name", name), new XElement("order", order++)));

        var document = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), new XComment($" {Marker} "), movie);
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
