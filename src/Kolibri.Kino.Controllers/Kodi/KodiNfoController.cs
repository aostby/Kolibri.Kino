using System.Text;
using Kolibri.Kino.Controllers.Scanning;
using Kolibri.Kino.Core;
using Kolibri.Kino.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OMDbApiNet.Model;

namespace Kolibri.Kino.Controllers.Kodi;

public enum NfoWriteMode
{
    /// <summary>Write where there is no .nfo from Kino yet; Kino's own files are left as they are.</summary>
    MissingOnly,

    /// <summary>Write every movie's .nfo again (only files whose text changes are touched).</summary>
    OverwriteAll,
}

/// <param name="Written">.nfo files written (new or changed).</param>
/// <param name="Unchanged">Already had Kino's .nfo (MissingOnly) or one with the same text (OverwriteAll).</param>
/// <param name="ReplacedOther">Of <paramref name="Written"/>, those that replaced a .nfo Kino didn't write (from an uploader).</param>
/// <param name="NoDetails">Linked movies with no details in the library, so nothing to write.</param>
/// <param name="Failed">"path: reason" for each file that couldn't be written (no write access, offline …).</param>
public sealed record NfoReport(int Written, int Unchanged, int ReplacedOther, int NoDetails, IReadOnlyList<string> Failed)
{
    public static readonly NfoReport Empty = new(0, 0, 0, 0, []);

    /// <summary>"1 842 written, 12 failed" …</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string> { $"{Written} written" };
            if (ReplacedOther > 0) parts.Add($"{ReplacedOther} of them replacing another .nfo");
            if (Unchanged > 0) parts.Add($"{Unchanged} already up to date");
            if (NoDetails > 0) parts.Add($"{NoDetails} without details");
            if (Failed.Count > 0) parts.Add($"{Failed.Count} failed");
            return string.Join(", ", parts);
        }
    }
}

/// <summary>
/// Writes Kodi .nfo files (<see cref="KodiNfo"/>) next to the library's movie files, so Kodi can build its library
/// from Kino's details. Run after the leftover-file cleanup, which keeps Kino's .nfo files but deletes others.
/// </summary>
public sealed class KodiNfoController(
    IFileItemRepository files,
    IMovieRepository movies,
    IMediaFileScanner scanner,
    IOptions<KinoOptions> options,
    ILogger<KodiNfoController> logger)
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    /// <summary>Kino:Kodi:WriteNfoAfterScan in appsettings.json.</summary>
    public bool WriteAfterScan => options.Value.Kodi.WriteNfoAfterScan;

    /// <summary>Writes the .nfo for every linked movie in <paramref name="folder"/> (recursive) whose file exists.</summary>
    public async Task<NfoReport> WriteForFolderAsync(string folder, NfoWriteMode mode, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        var links = await files.GetInFolderAsync(folder, ct).ConfigureAwait(false);
        var existing = await scanner.FindExistingAsync(links.Select(f => f.FullName), ct).ConfigureAwait(false);
        var onDisk = links.Where(f => existing.Contains(f.FullName)).OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase).ToList();
        var items = await movies.GetByImdbIdsAsync(onDisk.Select(f => f.ImdbId), ct).ConfigureAwait(false);

        var report = await Task.Run(() =>
        {
            var tally = new Tally();
            for (var i = 0; i < onDisk.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new ScanProgress(i, onDisk.Count, onDisk[i].FullName));
                Write(onDisk[i].FullName, items.GetValueOrDefault(onDisk[i].ImdbId), mode, tally);
            }
            progress?.Report(new ScanProgress(onDisk.Count, onDisk.Count, string.Empty));
            return tally.ToReport();
        }, ct).ConfigureAwait(false);

        logger.LogInformation("Kodi .nfo in {Folder} ({Mode}): {Summary}", folder, mode, report.Summary);
        foreach (var failure in report.Failed.Take(20)) logger.LogWarning("Kodi .nfo failed: {Failure}", failure);
        return report;
    }

    /// <summary>Writes the .nfo for one video file, e.g. right after it was linked by hand. Replaces any .nfo there.</summary>
    public async Task<NfoReport> WriteForFileAsync(string videoPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoPath);

        var folder = Path.GetDirectoryName(videoPath);
        if (folder is null) return NfoReport.Empty;
        var link = (await files.GetInFolderAsync(folder, ct).ConfigureAwait(false))
            .FirstOrDefault(f => string.Equals(f.FullName, videoPath, StringComparison.OrdinalIgnoreCase));
        if (link is null) return NfoReport.Empty;

        var items = await movies.GetByImdbIdsAsync([link.ImdbId], ct).ConfigureAwait(false);
        var tally = new Tally();
        await Task.Run(() => Write(link.FullName, items.GetValueOrDefault(link.ImdbId), NfoWriteMode.OverwriteAll, tally), ct).ConfigureAwait(false);
        var report = tally.ToReport();
        logger.LogInformation("Kodi .nfo for {File}: {Summary}", videoPath, report.Summary);
        return report;
    }

    private static void Write(string videoPath, Item? item, NfoWriteMode mode, Tally tally)
    {
        if (item is null)
        {
            tally.NoDetails++;
            return;
        }

        var nfo = KodiNfo.PathFor(videoPath);
        try
        {
            var text = KodiNfo.ForMovie(item);
            var replacing = false;
            if (File.Exists(nfo))
            {
                var current = File.ReadAllText(nfo);
                if (KodiNfo.IsKinoText(current) && (mode == NfoWriteMode.MissingOnly || current == text))
                {
                    tally.Unchanged++;
                    return;
                }
                replacing = !KodiNfo.IsKinoText(current);
                File.SetAttributes(nfo, FileAttributes.Normal);
            }

            File.WriteAllText(nfo, text, Utf8);
            tally.Written++;
            if (replacing) tally.ReplacedOther++;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            tally.Failed.Add($"{nfo}: {ex.Message}");
        }
    }

    private sealed class Tally
    {
        public int Written, Unchanged, ReplacedOther, NoDetails;
        public List<string> Failed { get; } = [];

        public NfoReport ToReport() => new(Written, Unchanged, ReplacedOther, NoDetails, Failed);
    }
}
