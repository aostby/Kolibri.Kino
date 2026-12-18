using System.ComponentModel;
using Kolibri.Kino.Controllers.LocalMovies;
using Kolibri.Kino.Controllers.Subtitles;
using Kolibri.Kino.Core;
using Kolibri.Kino.Core.Models;
using Kolibri.Kino.WinForms.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kolibri.Kino.WinForms.Forms;

/// <summary>
/// File → Tools → Movies without subtitles: the library's movies in a folder whose file has no .srt next to it, in a
/// grid coloured as the details window's subtitle button (light blue: a Subs folder with subtitles, light orange: an .mkv
/// that may have them built in, salmon: none). Movies with a .srt (green) are left out. Double-click a movie for its
/// details window, where the subtitle button finds subtitles; when that window closes, the row is checked again.
/// After the list is shown, the subtitles Plex has for the movies without any (downloaded by Plex, or sidecar files it
/// found) are written to each movie's Subs folder, in the languages from Settings, so Kodi has some to start with.
/// </summary>
public sealed class MissingSubtitlesForm : AsyncForm
{
    public override string HelpTopic => "missing-subtitles";

    private readonly LocalMoviesController _movies;
    private readonly SubtitleController _subtitles;
    private readonly PlexSubtitlesController _plex;
    private readonly IServiceProvider _services;
    private readonly ToolTip _toolTip = new() { AutoPopDelay = 20000 };
    private readonly Button btnBrowse = new() { Text = "Browse…", AutoSize = true, Margin = new Padding(3) };
    private readonly Button btnRefresh = new() { Text = "Refresh", AutoSize = true, Margin = new Padding(3) };
    private readonly TextBox txtFolder = new() { ReadOnly = true, Width = 520, Margin = new Padding(3, 5, 3, 3) };
    private readonly CheckBox chkHideMkv = new() { Text = "Hide .mkv files (may have subtitles built in)", AutoSize = true, Margin = new Padding(12, 7, 3, 3) };
    private readonly DataGridView dgv = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells, AutoGenerateColumns = true,
        BackgroundColor = SystemColors.Window,
    };
    private readonly BindingSource _rows = new();
    private readonly ToolStripStatusLabel lblStatus = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private List<SubtitleRow> _all = [];
    private string? _folder;

    public MissingSubtitlesForm(LocalMoviesController movies, SubtitleController subtitles, PlexSubtitlesController plex, IServiceProvider services)
    {
        _movies = movies;
        _subtitles = subtitles;
        _plex = plex;
        _services = services;
        Text = "Movies without subtitles";
        ClientSize = new Size(1000, 600);
        StartPosition = FormStartPosition.CenterParent;

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6, 6, 6, 2), WrapContents = false };
        top.Controls.AddRange([new Label { Text = "Folder:", AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, txtFolder, btnBrowse, btnRefresh, chkHideMkv]);
        var legend = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 0, 6, 4) };
        legend.Controls.AddRange([
            Swatch(SubtitleColors.SubsFolder, "Subs folder, no .srt next to the movie"),
            Swatch(SubtitleColors.MaybeBuiltIn, ".mkv without subtitles (may have them built in)"),
            Swatch(SubtitleColors.None, "No subtitles"),
        ]);
        var status = new StatusStrip();
        status.Items.Add(lblStatus);
        dgv.DataSource = _rows;
        Controls.AddRange([dgv, legend, top, status]);

        btnBrowse.Click += async (_, _) => await BrowseAsync();
        btnRefresh.Click += async (_, _) => await LoadFolderAsync();
        chkHideMkv.CheckedChanged += (_, _) => ShowRows();
        dgv.CellDoubleClick += (_, e) => OpenDetails(e.RowIndex);
        dgv.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || dgv.CurrentRow is null) return;
            e.Handled = true;
            OpenDetails(dgv.CurrentRow.Index);
        };
        dgv.RowPrePaint += (_, e) =>
        {
            if (dgv.ItemAt(e.RowIndex) is SubtitleRow row)
                dgv.Rows[e.RowIndex].DefaultCellStyle.BackColor = SubtitleColors.For(row.State);
        };
        _toolTip.SetToolTip(btnBrowse, "Chooses the movie folder to look through (starts in your movies folder from Settings).");
        _toolTip.SetToolTip(btnRefresh, "Looks through the folder again.");
        _toolTip.SetToolTip(dgv, "Double-click a movie (or press Enter) for its details window, where the subtitle button finds subtitles on SubDL.");
    }

    private static Control Swatch(Color color, string text) => new Label
    {
        Text = text, AutoSize = true, BackColor = color, BorderStyle = BorderStyle.FixedSingle,
        Padding = new Padding(4, 2, 4, 2), Margin = new Padding(3, 3, 8, 3),
    };

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        _folder = await _movies.GetMoviesFolderAsync();
        txtFolder.Text = _folder ?? "";
        if (string.IsNullOrWhiteSpace(_folder) || !Directory.Exists(_folder))
            ShowStatus("Choose your movie folder with Browse…");
        else
            await LoadFolderAsync();
    }

    private async Task BrowseAsync()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Movie folder to look for movies without subtitles in",
            UseDescriptionForTitle = true,
            InitialDirectory = _folder is not null && Directory.Exists(_folder) ? _folder : "",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _folder = txtFolder.Text = dialog.SelectedPath;
        await LoadFolderAsync();
    }

    /// <summary>The library's movies in the folder whose file is there, each checked for subtitles on disk.</summary>
    private async Task LoadFolderAsync()
    {
        if (_folder is not { } folder) return;
        var rows = new List<SubtitleRow>();
        var checkedCount = 0;
        await RunAsync($"Looking through {folder}…", async ct =>
        {
            var result = await _movies.LoadAsync(folder, LocalMoviesFilter.All, ct);
            var onDisk = result.Movies.Where(m => m.FileExists && MovieFileRules.IsVideoFile(m.FilePath)).ToList();
            checkedCount = onDisk.Count;
            rows = await Task.Run(() => onDisk
                .Select(m => (Movie: m, Status: SafeStatus(m.FilePath)))
                .Where(x => x.Status.State is not (SubtitleState.SrtFile or SubtitleState.NoFile))
                .Select(x => SubtitleRow.From(x.Movie, x.Status))
                .OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList(), ct);
        });
        if (IsGone) return;
        _all = rows;
        ShowRows();
        ShowStatus($"{_all.Count} of {checkedCount} movies have no .srt next to the file. Double-click one to find subtitles.");
        await CopyFromPlexAsync(checkedCount);
    }

    /// <summary>
    /// The movies with no subtitles at all (no Subs folder): what Plex has for them goes to their Subs folder, and each
    /// row is checked again (light blue then).
    /// </summary>
    private async Task CopyFromPlexAsync(int checkedCount)
    {
        if (!_plex.IsConfigured) return;
        var targets = _all.Where(r => r.State is SubtitleState.None or SubtitleState.NoneMaybeBuiltIn).ToList();
        if (targets.Count == 0) return;

        int moviesWithSubs = 0, files = 0, done = 0;
        string? failed = null;
        await RunAsync($"Looking for subtitles on Plex for {targets.Count} movies…", async ct =>
        {
            foreach (var row in targets)
            {
                ct.ThrowIfCancellationRequested();
                ShowStatus($"Plex: {++done} of {targets.Count}, {row.Title}… ({files} subtitle file(s) written so far)");
                int written;
                try
                {
                    written = await _plex.CopyToSubsAsync(row.Movie.ImdbId, row.File, ct);
                }
                catch (HttpRequestException ex)
                {
                    Log.LogWarning(ex, "Plex subtitles for {ImdbId}: {Message}", row.Movie.ImdbId, ex.Message);
                    failed = ex.Message;
                    break;
                }
                if (written == 0) continue;
                files += written;
                moviesWithSubs++;
                var index = _all.IndexOf(row);
                if (index >= 0) _all[index] = SubtitleRow.From(row.Movie, SafeStatus(row.File));
            }
        });
        if (IsGone) return;
        ShowRows();
        ShowStatus($"{_all.Count} of {checkedCount} movies have no .srt next to the file. " +
                   (failed is not null ? $"Plex didn't answer ({failed}); {files} subtitle file(s) written before that."
                   : files > 0
                       ? $"Plex had subtitles for {moviesWithSubs} of them: {files} file(s) written to their Subs folders (light blue)."
                       : $"Plex had no subtitles in {string.Join(", ", _plex.Languages)} for them."));
    }

    private SubtitleStatus SafeStatus(string path)
    {
        try
        {
            return _subtitles.GetStatus(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SubtitleStatus(SubtitleState.NoFile);
        }
    }

    private void ShowRows() =>
        _rows.SetRows(chkHideMkv.Checked ? _all.Where(r => r.State != SubtitleState.NoneMaybeBuiltIn) : _all);

    private void OpenDetails(int rowIndex)
    {
        if (dgv.ItemAt(rowIndex) is not SubtitleRow row) return;
        var details = ActivatorUtilities.CreateInstance<MovieDetailsForm>(_services, row.Movie.ImdbId);
        // Subtitles may have been downloaded or copied there: check the file again when the window closes.
        details.FormClosed += (_, _) =>
        {
            if (IsGone) return;
            var status = SafeStatus(row.File);
            var index = _all.IndexOf(row);
            if (index < 0) return;
            if (status.State is SubtitleState.SrtFile or SubtitleState.NoFile) _all.RemoveAt(index);
            else _all[index] = SubtitleRow.From(row.Movie, status);
            ShowRows();
            ShowStatus(status.State is SubtitleState.SrtFile
                ? $"{row.Title} has subtitles now. {_all.Count} left."
                : $"{_all.Count} movies without a .srt.");
        };
        details.ShowFrom(this);
    }

    protected override void OnBusyChanged(bool busy)
    {
        base.OnBusyChanged(busy);
        btnBrowse.Enabled = btnRefresh.Enabled = !busy;
    }

    protected override void DisplayStatus(string text) => lblStatus.Text = text;

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _toolTip.Dispose();
        base.OnFormClosed(e);
    }

    internal sealed record SubtitleRow(
        string Title, string Year, string Rating, string Subtitles, string File,
        [property: Browsable(false)] SubtitleState State,
        [property: Browsable(false)] LocalMovie Movie)
    {
        public static SubtitleRow From(LocalMovie m, SubtitleStatus s) => new(
            m.Title, m.Item?.Year ?? "", m.Item?.ImdbRating ?? "",
            s.State switch
            {
                SubtitleState.SubsFolder => $"Subs folder ({s.Files} file{(s.Files == 1 ? "" : "s")})",
                SubtitleState.NoneMaybeBuiltIn => "None (.mkv, may be built in)",
                _ => "None",
            },
            m.FilePath, s.State, m);
    }
}

/// <summary>The subtitle colours of the details window's subtitle button, shared with the Movies without subtitles window.</summary>
internal static class SubtitleColors
{
    public static readonly Color SrtFile = Color.LightGreen;
    public static readonly Color SubsFolder = Color.LightSkyBlue;
    public static readonly Color MaybeBuiltIn = Color.PapayaWhip;
    public static readonly Color None = Color.LightSalmon;

    public static Color For(SubtitleState state) => state switch
    {
        SubtitleState.SrtFile => SrtFile,
        SubtitleState.SubsFolder => SubsFolder,
        SubtitleState.NoneMaybeBuiltIn => MaybeBuiltIn,
        SubtitleState.None => None,
        _ => SystemColors.Window,
    };
}
