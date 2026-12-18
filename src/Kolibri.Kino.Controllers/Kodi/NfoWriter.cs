using System.Text;
using Kolibri.Kino.Core;

namespace Kolibri.Kino.Controllers.Kodi;

/// <summary>Counts what a run of .nfo writing did; <see cref="ToReport"/> gives the <see cref="NfoReport"/>.</summary>
public sealed class NfoTally
{
    public int Written { get; set; }
    public int Unchanged { get; set; }
    public int ReplacedOther { get; set; }
    public int NoDetails { get; set; }
    public List<string> Failed { get; } = [];

    public NfoReport ToReport() => new(Written, Unchanged, ReplacedOther, NoDetails, Failed);
}

/// <summary>Writes one .nfo file the way every Kodi .nfo in Kino is written (movies, series, episodes).</summary>
public static class NfoWriter
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    /// <summary>
    /// Writes <paramref name="text"/> to <paramref name="nfoPath"/> unless Kino's .nfo is already there and
    /// <paramref name="mode"/> is <see cref="NfoWriteMode.MissingOnly"/>, or it already has this text. A .nfo Kino
    /// didn't write is replaced. Errors (no write access, offline) are counted in <see cref="NfoTally.Failed"/>, not thrown.
    /// </summary>
    public static void Write(string nfoPath, string text, NfoWriteMode mode, NfoTally tally)
    {
        try
        {
            var replacing = false;
            if (File.Exists(nfoPath))
            {
                var current = File.ReadAllText(nfoPath);
                if (KodiNfo.IsKinoText(current) && (mode == NfoWriteMode.MissingOnly || current == text))
                {
                    tally.Unchanged++;
                    return;
                }
                replacing = !KodiNfo.IsKinoText(current);
                File.SetAttributes(nfoPath, FileAttributes.Normal);
            }

            File.WriteAllText(nfoPath, text, Utf8);
            tally.Written++;
            if (replacing) tally.ReplacedOther++;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            tally.Failed.Add($"{nfoPath}: {ex.Message}");
        }
    }
}
