using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Kolibri.Kino.Controllers.Kodi;
using Kolibri.Kino.Controllers.Series;
using Kolibri.Kino.Controllers.Subtitles;
using Kolibri.Kino.Controllers.Wishlist;
using Kolibri.Kino.Core;
using Kolibri.Kino.Core.Models;
using Kolibri.Kino.WinForms.Controls;
using Microsoft.Extensions.DependencyInjection;
using OMDbApiNet.Model;

namespace Kolibri.Kino.WinForms.Forms;

/// <summary>
/// Local series (port of SilverScreen's ShowLocalSeriesForm + DetailsFormSeries): the series in the library, the
/// selected series' details, and one tab per season with its episodes; episodes on disk are marked and playable.
/// </summary>
public partial class LocalSeriesForm : AsyncForm
{
    public override string HelpTopic => "local-series";

    private readonly LocalSeriesController _controller;
    private readonly NewSeriesController _newSeries;
    private readonly RecentSeriesController _recent;
    private readonly WishlistController _wishlist;
    private readonly SubtitleController _subtitles;
    private readonly KodiNfoController _nfo;
    /// <summary>Kodi .nfo files (tvshow.nfo and one per episode) for the selected series or all of them.</summary>
    private readonly Button btnWriteNfo = new() { AutoSize = true, Text = "Write Kodi .nfo…", Margin = new Padding(3, 6, 3, 3), UseVisualStyleBackColor = true };
    /// <summary>The episode pane's Subtitles button, next to Open folder and Play (as in a movie's details window).</summary>
    private readonly Button btnSubtitles = new() { AutoSize = true, Text = "Subtitles", Enabled = false, UseVisualStyleBackColor = true };
    /// <summary>Subtitles for every episode on disk in the selected season tab.</summary>
    private readonly Button btnSeasonSubtitles = new() { AutoSize = true, Text = "Season subtitles…", Margin = new Padding(3, 6, 3, 3), UseVisualStyleBackColor = true };
    /// <summary>The episode in the episode pane.</summary>
    private EpisodeView? _shownEpisode;
    /// <summary>The current series' episodes on the wishlist (season, episode); filled when its seasons are shown.</summary>
    private IReadOnlySet<(int Season, int Episode)> _wished = new HashSet<(int, int)>();
    private RecentSeriesReport? _recentReport;
    private readonly ToolTip _toolTip = new();
    private readonly IServiceProvider _services;
    private IReadOnlyList<LocalSeries> _all = [];
    private LocalSeries? _current;
    private SeriesDetails? _details;
    private CancellationTokenSource? _posterCts;
    private CancellationTokenSource? _stillCts;

    public LocalSeriesForm(LocalSeriesController controller, NewSeriesController newSeries, RecentSeriesController recent,
        WishlistController wishlist, SubtitleController subtitles, KodiNfoController nfo, IServiceProvider services)
    {
        _controller = controller;
        _nfo = nfo;
        _subtitles = subtitles;
        _newSeries = newSeries;
        _recent = recent;
        _wishlist = wishlist;
        _services = services;
        InitializeComponent();
        SiteIcons.Imdb(menuOpenImdb);
        this.Describe(
            (btnRefresh, "Fetches the selected series' seasons and episodes again (TMDb, else OMDb) instead of the saved copy."),
            (btnSetFolder, "Links the selected series to its folder on disk, so its episode files are found."),
            (btnAddToWatchlist, "Puts the selected series on a Kino watchlist and/or the Plex playlist of that name; the dialog says where each list is."),
            (btnFindNew, "Looks through the series folder for series not in the library, adds the ones it recognises and asks about the rest. Hold Shift to also be asked about folders marked Don't ask again."),
            (btnMissing, "A report of the aired episodes you don't have, for every series: ongoing series first, then ended ones, newest first."));
        // Columns come from the row type; set here because the WinForms designer writes AutoGenerateColumns = false.
        dgvSeries.AutoGenerateColumns = true;
        dgvSeries.CellToolTipTextNeeded += dgvSeries_CellToolTipTextNeeded;
        _toolTip.SetToolTip(btnRecent, "Asks Plex which series got new episodes in the last 30 days and lists them first, newest first. " +
            "Shown when the Plex server and token are set in Settings.");
        episodeDetails.PosterAspect = 16.0 / 9.0;
        SiteIcons.SubDl(btnSubtitles);
        btnSubtitles.Click += btnSubtitles_Click;
        episodeDetails.AddButton(btnSubtitles);
        btnSeasonSubtitles.Click += btnSeasonSubtitles_Click;
        toolbar.Controls.Add(btnSeasonSubtitles);
        _toolTip.SetToolTip(btnSeasonSubtitles, "Downloads subtitles from SubDL for every episode on disk in the selected season tab that has no .srt yet, " +
            "as the episode's Subtitles button does (a season pack is downloaded once). Those named for your release are copied next to " +
            "the episodes; for the rest you're asked whether to use the largest.");
        btnWriteNfo.Click += btnWriteNfo_Click;
        toolbar.Controls.Add(btnWriteNfo);
        _toolTip.SetToolTip(btnWriteNfo, "Writes Kodi .nfo files: tvshow.nfo in the series folder and one .nfo next to each episode file, " +
            "so Kodi can build its library from these details. For the selected series or for all of them; asks first.");
    }

    private async void btnWriteNfo_Click(object? sender, EventArgs e)
    {
        var scope = MessageBox.Show(this,
            "Write Kodi .nfo files (tvshow.nfo in the series folder, one .nfo next to each episode file)" +
            $"{Environment.NewLine}{Environment.NewLine}" +
            (_current is { } selected ? $"Yes: for {selected.Item.Title} only (all its files written again).{Environment.NewLine}" : "") +
            $"No: for every series with a folder.{Environment.NewLine}{Environment.NewLine}" +
            ".nfo files Kino didn't write (from uploaders) are replaced.",
            "Write Kodi .nfo", _current is null ? MessageBoxButtons.OKCancel : MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button1);
        if (scope == DialogResult.Cancel) return;

        NfoReport? report = null;
        if (scope == DialogResult.Yes && _current is { } series)
        {
            await RunAsync($"Writing Kodi .nfo for {series.Item.Title}…", async ct => report = await _controller.WriteKodiNfoAsync(series, NfoWriteMode.OverwriteAll, ct));
        }
        else
        {
            var mode = MessageBox.Show(this,
                $"Yes: write all of them again.{Environment.NewLine}No: write only the missing ones.",
                "Write Kodi .nfo for every series", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (mode == DialogResult.Cancel) return;
            var progress = new Progress<(int Done, int Total, string Title)>(p =>
            {
                if (p.Title.Length > 0) ShowStatus($"Kodi .nfo {p.Done + 1} of {p.Total}: {p.Title}");
            });
            await RunAsync("Writing Kodi .nfo files…", async ct => report = await _controller.WriteKodiNfoForAllAsync(
                mode == DialogResult.Yes ? NfoWriteMode.OverwriteAll : NfoWriteMode.MissingOnly, progress, ct));
        }
        ShowNfoReport(report);
    }

    private void ShowNfoReport(NfoReport? report)
    {
        if (report is null) return;
        ShowStatus($"Kodi .nfo: {report.Summary}.");
        if (report.Failed.Count > 0)
            MessageBox.Show(this, report.Summary + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, report.Failed.Take(30)),
                "Some Kodi .nfo files could not be written", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private async void LocalSeriesForm_Load(object sender, EventArgs e)
    {
        await RunAsync("Loading series…", async ct =>
        {
            _all = await _controller.GetSeriesAsync(ct);
            ApplyFilter();
        });
        _loaded = true;
        if (_pending is { } pending)
        {
            _pending = null;
            await ShowFilteredAsync(pending.Title, pending.ImdbId);
        }
    }

    private bool _loaded;
    private (string Title, string ImdbId)? _pending;

    /// <summary>
    /// Filters the list on <paramref name="title"/> and shows the series <paramref name="imdbId"/> with its episodes
    /// (from the missing episodes report). Waits for the list when the window is still loading.
    /// </summary>
    public async void ShowSeries(string title, string imdbId)
    {
        if (!_loaded)
        {
            _pending = (title, imdbId);
            return;
        }
        await ShowFilteredAsync(title, imdbId);
    }

    private async Task ShowFilteredAsync(string title, string imdbId)
    {
        txtFilter.Text = title;
        ApplyFilter();
        if (_all.FirstOrDefault(s => s.Item.ImdbId == imdbId) is { } series) SelectSeries(series);
        await ShowSelectedSeriesAsync();
    }

    /// <summary>"Recently updated" only with Plex's server and token in Settings (checked again when Settings may have changed).</summary>
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        btnRecent.Visible = _recent.IsAvailable;
    }

    /// <summary>
    /// Asks Plex which series got new episodes in the last 30 days, and lists those first, newest first
    /// (hover over a title for its new episodes). Click a column header to sort otherwise.
    /// </summary>
    private async void btnRecent_Click(object sender, EventArgs e)
    {
        await RunAsync("Asking Plex for new episodes…", async ct =>
        {
            _recentReport = await _recent.GetAsync(_all, ct: ct);
            ApplyFilter();

            var r = _recentReport;
            var notInLibrary = r.NotInLibrary.Count == 0 ? ""
                : $" Not in the library: {string.Join(", ", r.NotInLibrary.Take(5).Select(u => u.Title))}" +
                  (r.NotInLibrary.Count > 5 ? $" and {r.NotInLibrary.Count - 5} more." : ".");
            var summary = r.InLibrary.Count + r.NotInLibrary.Count == 0
                ? $"No new episodes on Plex in the last {r.Days} days."
                : $"{r.InLibrary.Count + r.NotInLibrary.Count} series got new episodes on Plex in the last {r.Days} days; " +
                  $"the {r.InLibrary.Count} in the library are listed first." + notInLibrary;
            // Here, in the main window's status bar (this one shows the selected series next), and on the button.
            ShowStatus(summary);
            this.ShowMainStatus(summary);
            _toolTip.SetToolTip(btnRecent, summary + (r.NotInLibrary.Count == 0 ? ""
                : Environment.NewLine + Environment.NewLine + "Not in the library:" + Environment.NewLine +
                  string.Join(Environment.NewLine, r.NotInLibrary.Select(u => $"{u.Title}: {u.Describe()}"))));
        });
    }

    /// <summary>
    /// Filters on Enter, not on every letter: each new filter selects the first match, and selecting a series
    /// loads its episodes (online the first time). Escape clears the filter.
    /// </summary>
    private async void txtFilter_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape && txtFilter.TextLength > 0) txtFilter.Clear();
        else if (e.KeyCode != Keys.Enter) return;

        e.SuppressKeyPress = true; // no "ding"
        ApplyFilter();
        await ShowSelectedSeriesAsync();
    }

    /// <summary>
    /// Shows whichever series is selected after the list changed. Needed because the grid doesn't report a new
    /// selection when the first row of the new list is at the same position as the old selection
    /// (filter "allo", then "misfits": row 0 both times), which left the previous series on screen.
    /// </summary>
    private async Task ShowSelectedSeriesAsync()
    {
        if (dgvSeries.CurrentItem() is SeriesRow row)
        {
            if (!ReferenceEquals(row.Series, _current)) await ShowSeriesAsync(row.Series, refresh: false);
            return;
        }

        _current = null;
        _details = null;
        seriesDetails.Clear();
        ClearSeasons();
    }

    private void ApplyFilter()
    {
        var text = txtFilter.Text.Trim();
        var shown = _all.Where(s => text.Length == 0 || s.Item.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var recent = _recentReport?.InLibrary;
        var rows = shown.Select(s => SeriesRow.From(s, recent?.GetValueOrDefault(s.Item.ImdbId)));
        // After "Recently updated": the series with new episodes on Plex first, newest first; the rest as before.
        if (recent is not null) rows = rows.OrderByDescending(r => r.LastOnPlex ?? DateTime.MinValue);
        bindingSource.SetRows(rows);
        if (dgvSeries.Columns[nameof(SeriesRow.Title)] is { } title) title.FillWeight = 300;
        var tooBroad = _all.Count(s => s.FolderTooBroad);
        ShowStatus($"{shown.Count} of {_all.Count} series; {_all.Count(s => !s.FolderExists)} without a folder on disk"
            + (tooBroad > 0 ? $", {tooBroad} linked to a folder that holds other series (Folder: too broad)." : "."));
    }

    /// <summary>After "Recently updated", on a series' title: its new episodes on Plex, with titles and when they were added.</summary>
    private void dgvSeries_CellToolTipTextNeeded(object? sender, DataGridViewCellToolTipTextNeededEventArgs e)
    {
        if (e.RowIndex < 0 || dgvSeries.ItemAt(e.RowIndex) is not SeriesRow { Recent: { } recent }) return;
        if (dgvSeries.Columns[e.ColumnIndex].DataPropertyName != nameof(SeriesRow.Title)) return;
        e.ToolTipText = $"New on Plex: {recent.Describe()}" + Environment.NewLine + string.Join(Environment.NewLine, recent.Episodes
            .OrderBy(ep => ep.Season).ThenBy(ep => ep.Episode)
            .Select(ep => $"{ep.Code}  {ep.Title}  (added {ep.Added:yyyy-MM-dd HH:mm})"));
    }

    private async void dgvSeries_SelectionChanged(object sender, EventArgs e)
    {
        if (dgvSeries.CurrentItem() is SeriesRow row && !ReferenceEquals(row.Series, _current))
            await ShowSeriesAsync(row.Series, refresh: false);
    }

    private void dgvSeries_CellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.CellStyle is not null && dgvSeries.ItemAt(e.RowIndex) is SeriesRow { Series: var s } && (!s.FolderExists || s.FolderTooBroad))
            e.CellStyle.ForeColor = SystemColors.GrayText;
    }

    /// <summary>Series details at once; seasons and episodes when loaded (cache, else online; see the controller).</summary>
    private async Task ShowSeriesAsync(LocalSeries series, bool refresh)
    {
        _current = series;
        _details = null;
        _wished = new HashSet<(int, int)>();
        seriesDetails.ShowItem(series.Item, series.FolderPath, series.FolderExists);
        LoadImage(seriesDetails, ref _posterCts, ct => _controller.GetPosterAsync(series.Item, ct));
        ClearSeasons();
        seriesDetails.SetTag(null);

        await RunAsync(refresh ? $"Fetching episodes of {series.Item.Title}…" : $"Loading episodes of {series.Item.Title}…", async ct =>
        {
            var details = await _controller.GetDetailsAsync(series, refresh, ct);
            var wished = await _wishlist.GetEpisodesAsync(series.Item.ImdbId, ct);
            if (!ReferenceEquals(_current, series)) return;
            _wished = wished;
            _details = details;
            BuildSeasonTabs(details);
            ShowCompleteness(series, details);
            ShowStatus(Describe(series, details));
        });
    }

    private static string Describe(LocalSeries series, SeriesDetails d)
    {
        var episodes = d.Seasons.Sum(s => s.Episodes.Count);
        var onDisk = d.Seasons.Sum(s => s.OnDiskCount);
        var from = d.Source switch
        {
            null => "no episode details",
            "OMDb" when !d.FromCache => "episodes from SilverScreen's OMDb data or OMDb",
            _ when d.FromCache => $"episodes from {d.Source} (cached)",
            _ => $"episodes from {d.Source}",
        };
        var text = $"{series.Item.Title}: {d.Seasons.Count} season(s), {episodes} episode(s), {onDisk} on disk; {from}.";
        if (!series.FolderExists) text += " Folder not found; use Set folder….";
        if (d.UnrecognisedFiles.Count > 0) text += $" {d.UnrecognisedFiles.Count} file(s) without S01E02-style names.";
        if (d.Note is not null) text += $" ({d.Note})";
        return text;
    }

    #region Completeness (as the web app's series page)

    /// <summary>Green complete, yellow up to date (more coming), orange running with episodes missing, red ended with episodes missing.</summary>
    internal static Color CompletenessColor(CompletenessState state) => state switch
    {
        CompletenessState.Complete => Color.SeaGreen,
        CompletenessState.UpToDate => Color.Goldenrod,
        CompletenessState.Behind => Color.DarkOrange,
        CompletenessState.Incomplete => Color.Firebrick,
        _ => SystemColors.GrayText,
    };

    /// <summary>The tag after the series' title: complete, up to date, or how many are missing (which, in the tooltip).</summary>
    private void ShowCompleteness(LocalSeries series, SeriesDetails details)
    {
        // Without the folder every episode would look missing.
        if (!series.FolderExists || series.FolderTooBroad)
        {
            seriesDetails.SetTag(null);
            return;
        }
        var c = LocalSeriesController.CompletenessOf(series, details);
        var tip = c.Missing.Count > 0 ? $"{c.Explanation}{Environment.NewLine}Missing: {LocalSeriesController.Describe(c.Missing)}" : c.Explanation;
        seriesDetails.SetTag(c.Label, CompletenessColor(c.State), tip);
    }

    /// <summary>A season tab's dot: red/orange when it misses aired episodes, yellow when more are coming; none when complete.</summary>
    private static (Color Color, string Tip)? SeasonMark(SeriesCompleteness c) => c.State switch
    {
        CompletenessState.Behind or CompletenessState.Incomplete =>
            (CompletenessColor(c.State), $"Missing {c.Missing.Count} of {c.Aired}: {LocalSeriesController.Describe(c.Missing)}"),
        CompletenessState.UpToDate when c.Next is { } n =>
            (CompletenessColor(c.State), $"All aired episodes are here; next S{n.SeasonNumber:00}E{n.EpisodeNumber:00}" +
                                         (n.AirDate is { } d ? $" on {d:yyyy-MM-dd}." : ".")),
        _ => null,
    };

    /// <summary>Season tabs are drawn here: the label, then the season's dot (see <see cref="SeasonMark"/>).</summary>
    private void tabSeasons_DrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= tabSeasons.TabPages.Count) return;
        var page = tabSeasons.TabPages[e.Index];
        var selected = e.Index == tabSeasons.SelectedIndex;
        using (var back = new SolidBrush(selected ? SystemColors.Window : SystemColors.Control))
            e.Graphics.FillRectangle(back, e.Bounds);

        var mark = (page.Tag as SeasonTab)?.Mark;
        var text = page.Text.TrimEnd();
        var textBounds = new Rectangle(e.Bounds.X + 4, e.Bounds.Y, e.Bounds.Width - (mark is null ? 8 : 20), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, text, tabSeasons.Font, textBounds, SystemColors.ControlText,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        if (mark is { } dot)
        {
            const int size = 9;
            var x = e.Bounds.Right - size - 6;
            var y = e.Bounds.Y + (e.Bounds.Height - size) / 2;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(dot.Color);
            e.Graphics.FillEllipse(brush, x, y, size, size);
        }
    }

    /// <summary>A season tab's season and its dot.</summary>
    private sealed record SeasonTab(SeasonView Season, (Color Color, string Tip)? Mark);

    #endregion

    #region Season tabs

    private void ClearSeasons()
    {
        foreach (TabPage page in tabSeasons.TabPages) page.Dispose();
        tabSeasons.TabPages.Clear();
        episodeDetails.Clear();
        _shownEpisode = null;
        ShowSubtitleStatus();
    }

    /// <summary>One tab per season ("S01 (8/10)": on disk / episodes), like SilverScreen's DetailsFormSeries.</summary>
    private void BuildSeasonTabs(SeriesDetails details)
    {
        ClearSeasons();
        if (details.Seasons.Count == 0)
        {
            var page = new TabPage("No episodes");
            page.Controls.Add(new Label
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(12),
                Text = details.Note ?? "No episode details are known yet. Use Refresh episodes, or check the TMDb/OMDb keys in Settings.",
            });
            tabSeasons.TabPages.Add(page);
            return;
        }

        var checkFiles = _current is { FolderExists: true, FolderTooBroad: false };
        foreach (var season in details.Seasons)
        {
            var label = season.SeasonNumber == 0 ? "Specials" : $"S{season.SeasonNumber:00}";
            var mark = checkFiles && season.SeasonNumber > 0 && _current is { } series
                ? SeasonMark(LocalSeriesController.CompletenessOf(series, details, season))
                : null;
            // Trailing spaces leave room for the dot, which tabSeasons_DrawItem draws after the label.
            var page = new TabPage($"{label} ({season.OnDiskCount}/{season.Episodes.Count}){(mark is null ? "" : "    ")}")
            {
                Tag = new SeasonTab(season, mark),
                ToolTipText = mark?.Tip ?? "",
            };
            var grid = NewEpisodeGrid();
            page.Controls.Add(grid);
            tabSeasons.TabPages.Add(page);
            grid.DataSource = new SortableBindingList<EpisodeRow>(season.Episodes.Select(EpisodeRow.From));
            if (grid.Columns[nameof(EpisodeRow.Title)] is { } title) title.FillWeight = 300;
        }
        ShowSelectedEpisode();
    }

    private DataGridView NewEpisodeGrid()
    {
        var grid = new DataGridView
        {
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AutoGenerateColumns = true,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            Dock = DockStyle.Fill,
            MultiSelect = false,
            ReadOnly = true,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        };
        grid.SelectionChanged += (_, _) => ShowSelectedEpisode();
        grid.CellFormatting += (_, e) =>
        {
            if (e.CellStyle is null || grid.ItemAt(e.RowIndex) is not EpisodeRow { View: var view }) return;
            if (view.OnDisk) e.CellStyle.BackColor = Color.Honeydew;
            else if (IsMissing(view)) e.CellStyle.BackColor = Color.MistyRose;
        };
        grid.ContextMenuStrip = NewEpisodeMenu(grid);
        // Right-click selects the row first, so the menu acts on the episode under the mouse.
        grid.CellMouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && e.ColumnIndex >= 0)
                grid.CurrentCell = grid[e.ColumnIndex, e.RowIndex];
        };
        grid.CellDoubleClick += (_, e) =>
        {
            if (grid.ItemAt(e.RowIndex) is EpisodeRow { View.FilePath: { } path } && File.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        };
        return grid;
    }

    /// <summary>Aired (or no date), listed, and no file, while the series' folder is known: missing (the red rows).</summary>
    private bool IsMissing(EpisodeView view) =>
        !view.OnDisk && view.Listed && view.Episode.SeasonNumber > 0 && _current is { FolderExists: true, FolderTooBroad: false }
        && (view.Episode.AirDate is null || view.Episode.AirDate.Value.Date <= DateTime.Today);

    /// <summary>The episode grid's right-click menu: "Add to wishlist" on a missing (red) episode, nothing on the others.</summary>
    private ContextMenuStrip NewEpisodeMenu(DataGridView grid)
    {
        var menu = new ContextMenuStrip();
        var add = new ToolStripMenuItem("Add to wishlist");
        menu.Items.Add(add);
        menu.Opening += (_, e) =>
        {
            if (grid.CurrentItem() is not EpisodeRow { View: var view } || !IsMissing(view))
            {
                e.Cancel = true;
                return;
            }
            var on = _wished.Contains((view.Episode.SeasonNumber, view.Episode.EpisodeNumber));
            add.Text = on ? "On the wishlist already" : "Add to wishlist";
            add.Enabled = !on;
        };
        add.Click += async (_, _) =>
        {
            if (grid.CurrentItem() is EpisodeRow { View.Episode: var episode } && _current is { } series)
                await AddToWishlistAsync(series, episode);
        };
        return menu;
    }

    /// <summary>Puts a missing episode on the wishlist, as "Series S01E02: Title" (as the web app's series page does).</summary>
    private async Task AddToWishlistAsync(LocalSeries series, SeriesEpisode episode)
    {
        var code = $"S{episode.SeasonNumber:00}E{episode.EpisodeNumber:00}";
        var added = -1;
        await RunAsync($"Adding {series.Item.Title} {code} to the wishlist…", async ct =>
        {
            added = await _wishlist.AddEpisodesAsync(series.Item.ImdbId, [episode], ct);
            if (ReferenceEquals(_current, series)) _wished = await _wishlist.GetEpisodesAsync(series.Item.ImdbId, ct);
        });
        if (added < 0) return; // failed or cancelled; RunAsync already reported it
        ShowStatus(added > 0 ? $"Added {series.Item.Title} {code} to the wishlist." : $"{series.Item.Title} {code} is on the wishlist already.");
    }

    private void tabSeasons_SelectedIndexChanged(object sender, EventArgs e) => ShowSelectedEpisode();

    private DataGridView? CurrentEpisodeGrid => tabSeasons.SelectedTab?.Controls.OfType<DataGridView>().FirstOrDefault();

    /// <summary>The selected episode in the episode pane, with its screenshot and file.</summary>
    private void ShowSelectedEpisode()
    {
        if (CurrentEpisodeGrid?.CurrentItem() is not EpisodeRow row || _current is not { } series) return;

        var ep = row.View.Episode;
        var rating = ep.Rating?.ToString("0.0", CultureInfo.InvariantCulture);
        var fromImdb = _details?.Source == "OMDb";
        episodeDetails.ShowItem(new Item
        {
            Title = $"S{ep.SeasonNumber:00}E{ep.EpisodeNumber:00} · {ep.Title}",
            Year = ep.AirDate?.ToString("d MMM yyyy", CultureInfo.CurrentCulture),
            Runtime = ep.RuntimeMinutes is { } m ? $"{m} min" : null,
            // ItemDetailsControl labels ImdbRating as "IMDb"; TMDb's own score is shown as such instead.
            ImdbRating = fromImdb ? rating : null,
            Genre = !fromImdb && rating is not null ? $"TMDb {rating}" : null,
            Plot = ep.Plot,
        }, row.View.FilePath, row.View.OnDisk);
        _shownEpisode = row.View;
        ShowSubtitleStatus();

        LoadImage(episodeDetails, ref _stillCts, ct => _controller.GetStillAsync(series.Item.ImdbId, ep, ct));
    }

    #endregion

    #region Subtitles (as in a movie's details window)

    /// <summary>The shown episode's file, when it is a video on disk.</summary>
    private string? EpisodeVideo => _shownEpisode is { FilePath: { } path } && MovieFileRules.IsVideoFile(path) ? path : null;

    /// <summary>
    /// The colours of a movie's Subtitles button: green with a .srt next to the episode, light blue with downloaded ones in
    /// Subs\&lt;episode&gt; but none named after it, light orange for an .mkv without (it may have them built in), salmon otherwise.
    /// </summary>
    private void ShowSubtitleStatus()
    {
        var path = EpisodeVideo;
        var status = path is not null ? _subtitles.GetStatus(path) : new SubtitleStatus(SubtitleState.NoFile);
        btnSubtitles.Enabled = status.State != SubtitleState.NoFile;
        btnSubtitles.UseVisualStyleBackColor = status.State is SubtitleState.NoFile;
        (btnSubtitles.BackColor, var tip) = status.State switch
        {
            SubtitleState.SrtFile => (Color.LightGreen, $"Subtitles: {Path.GetFileName(status.Path)}. Click to show it."),
            SubtitleState.SubsFolder => (Color.LightSkyBlue,
                $"{status.Files} subtitle file(s) for this episode in {status.Path}, but no {Path.GetFileNameWithoutExtension(path)}.srt next to it. " +
                "Click to copy the one named for this release next to the episode (then green); if none is, choose one."),
            SubtitleState.NoneMaybeBuiltIn => (Color.PapayaWhip,
                $"No .srt for this episode (an .mkv may have subtitles built in). Click to download {_subtitles.Languages} subtitles for it from SubDL."),
            SubtitleState.None => (Color.LightSalmon,
                $"No .srt for this episode. Click to download {_subtitles.Languages} subtitles for it from SubDL."),
            _ => (SystemColors.Control, "Subtitles need the episode's file on disk."),
        };
        _toolTip.SetToolTip(btnSubtitles, tip);
    }

    /// <summary>
    /// Shows the .srt, or copies the downloaded one that fits the release next to the episode, or downloads the episode's
    /// subtitles from SubDL (searched by the series' IMDb id, season and episode) into Subs\&lt;episode&gt;.
    /// </summary>
    private async void btnSubtitles_Click(object? sender, EventArgs e)
    {
        if (EpisodeVideo is not { } path || _current is not { } series || _shownEpisode is not { } shown) return;
        var status = _subtitles.GetStatus(path);
        if (status.State is SubtitleState.SrtFile)
        {
            Explorer.Show(status.Path);
            return;
        }

        if (status.State is SubtitleState.SubsFolder)
        {
            try
            {
                if (_subtitles.UseMatchFromSubs(path) is { } copied)
                {
                    ShowStatus($"Copied the subtitle that fits this release as {Path.GetFileName(copied)}.");
                    ShowSubtitleStatus();
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowStatus($"Error: couldn't copy the subtitle next to the episode: {ex.Message}");
                return;
            }
            OfferSubtitles(path);
            return;
        }

        if (!_subtitles.HasKey)
        {
            if (MessageBox.Show(this, "Downloading subtitles needs a SubDL API key. It's free: see Help, Prerequisites, " +
                                      "then enter it in File → Settings." + Environment.NewLine + Environment.NewLine + "Open the help now?", "Subtitles",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                HelpForm.Show(this, "subdl");
            return;
        }

        var ep = shown.Episode;
        var code = $"S{ep.SeasonNumber:00}E{ep.EpisodeNumber:00}";
        SubtitleDownload? result = null;
        await RunAsync($"Searching SubDL for {series.Item.Title} {code}…", async ct =>
            result = await _subtitles.DownloadEpisodeAsync(series.Item.ImdbId, ep.SeasonNumber, ep.EpisodeNumber, path,
                new Progress<string>(ShowStatus), ct));
        if (IsGone) return;
        if (ReferenceEquals(_shownEpisode, shown)) ShowSubtitleStatus();
        if (result is null) return; // the error is already shown

        if (result.Stopped is { } stopped && result.Saved == 0)
        {
            ShowStatus($"Error: no subtitles for {series.Item.Title} {code}: {stopped}");
            return;
        }
        if (result.Found == 0)
        {
            ShowStatus($"SubDL has no {result.Languages} subtitles for {series.Item.Title} {code}.");
            return;
        }
        ShowStatus((result.Stopped is { } partly ? $"Error: SubDL stopped ({partly}); {series.Item.Title} {code}: " : $"{series.Item.Title} {code}: ") +
                   $"saved {result.Files} subtitle file(s) for this episode from {result.Saved} of {result.Found} download(s)" +
                   (result.Failed.Count > 0 ? $"; {result.Failed.Count} failed ({result.Failed[0]})" : "") +
                   (result.Copied is { } fit ? $"; the one that fits this release is now {Path.GetFileName(fit)}." : "."));
        if (result.Files > 0 && result.Copied is null && ReferenceEquals(_shownEpisode, shown)) OfferSubtitles(path);
    }

    /// <summary>
    /// The selected season's episodes on disk without a .srt: each gets SubDL's subtitles in Subs\&lt;episode&gt;, and the one
    /// named for the release next to it. For the others the largest is offered (asked once, for all of them).
    /// </summary>
    private async void btnSeasonSubtitles_Click(object? sender, EventArgs e)
    {
        if (_current is not { } series || tabSeasons.SelectedTab?.Tag is not SeasonTab { Season: var season }) return;
        var label = season.SeasonNumber == 0 ? "Specials" : $"season {season.SeasonNumber}";
        var episodes = season.Episodes
            .Where(v => v.FilePath is { } p && MovieFileRules.IsVideoFile(p))
            .Select(v => new EpisodeVideo(v.Episode.EpisodeNumber, v.FilePath!))
            .ToList();
        if (episodes.Count == 0)
        {
            ShowStatus($"{series.Item.Title} {label}: no episodes on disk.");
            return;
        }
        if (!_subtitles.HasKey)
        {
            if (MessageBox.Show(this, "Downloading subtitles needs a SubDL API key. It's free: see Help, Prerequisites, " +
                                      "then enter it in File → Settings." + Environment.NewLine + Environment.NewLine + "Open the help now?", "Subtitles",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                HelpForm.Show(this, "subdl");
            return;
        }

        SeasonSubtitleDownload? result = null;
        await RunAsync($"Subtitles for {series.Item.Title} {label}…", async ct =>
            result = await _subtitles.DownloadSeasonAsync(series.Item.ImdbId, season.SeasonNumber, episodes, new Progress<string>(ShowStatus), ct));
        if (IsGone || result is null) return;

        var matched = result.Episodes.Count(r => r.Result.Copied is not null);
        var unmatched = result.Episodes.Where(r => r.Result.Copied is null && _subtitles.GetSubsFiles(r.Episode.VideoPath).Count > 0).ToList();
        var none = result.Episodes.Where(r => r.Result.Files == 0).Select(r => $"E{r.Episode.Episode:00}").ToList();
        var failed = result.Episodes.Sum(r => r.Result.Failed.Count);

        var largest = 0;
        if (unmatched.Count > 0 && MessageBox.Show(this,
                $"{unmatched.Count} episode(s) got subtitles, but none named for your release: " +
                string.Join(", ", unmatched.Select(r => $"E{r.Episode.Episode:00}")) + "." + Environment.NewLine + Environment.NewLine +
                "Copy the largest for each next to the episode? (Often the right one. No leaves them in Subs; the episode's Subtitles button lets you choose.)",
                "Season subtitles", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
        {
            foreach (var (episode, _) in unmatched)
            {
                try
                {
                    _subtitles.UseSubtitle(episode.VideoPath, _subtitles.GetSubsFiles(episode.VideoPath)[0].Path);
                    largest++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    ShowStatus($"Error: couldn't copy the subtitle next to E{episode.Episode:00}: {ex.Message}");
                }
            }
        }

        ShowStatus((result.Stopped is { } stopped ? $"Error: SubDL stopped at {stopped} — " : "") +
                   $"{series.Item.Title} {label}: {matched} episode(s) got the subtitle named for their release" +
                   (largest > 0 ? $", {largest} the largest one" : "") +
                   (unmatched.Count > largest ? $", {unmatched.Count - largest} have theirs in Subs to choose from" : "") +
                   (none.Count > 0 ? $"; SubDL had none for {string.Join(", ", none)}" : "") +
                   (result.HadSubtitles.Count > 0 ? $"; {result.HadSubtitles.Count} had a .srt already" : "") +
                   (failed > 0 ? $"; {failed} download(s) failed" : "") + ".");
        ShowSubtitleStatus();
    }

    /// <summary>None fits the release: the downloaded ones by size, largest first; the chosen one goes next to the episode.</summary>
    private void OfferSubtitles(string path)
    {
        var files = _subtitles.GetSubsFiles(path);
        if (files.Count == 0) return;

        using var dialog = new SubtitleChoiceDialog(files, path);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Chosen is not { } chosen)
        {
            ShowStatus("No subtitle copied.");
            return;
        }
        try
        {
            var copied = _subtitles.UseSubtitle(path, chosen.Path);
            ShowStatus($"Copied {Path.GetFileName(chosen.Path)} as {Path.GetFileName(copied)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"Error: couldn't copy the subtitle next to the episode: {ex.Message}");
        }
        ShowSubtitleStatus();
    }

    #endregion

    /// <summary>Loads a picture in the background; a newer request for the same pane cancels an older one.</summary>
    private void LoadImage(ItemDetailsControl target, ref CancellationTokenSource? cts, Func<CancellationToken, Task<byte[]?>> fetch)
    {
        cts?.Cancel();
        cts?.Dispose();
        cts = new CancellationTokenSource();
        _ = LoadImageAsync(target, fetch, cts.Token);
    }

    private async Task LoadImageAsync(ItemDetailsControl target, Func<CancellationToken, Task<byte[]?>> fetch, CancellationToken ct)
    {
        try
        {
            var bytes = await fetch(ct);
            if (bytes is null || ct.IsCancellationRequested) return;
            using var stream = new MemoryStream(bytes);
            using var image = Image.FromStream(stream);
            target.SetPoster(new Bitmap(image));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ShowStatus($"Picture: {ex.Message}");
        }
    }

    private async void btnRefresh_Click(object sender, EventArgs e)
    {
        if (_current is { } series) await ShowSeriesAsync(series, refresh: true);
    }

    /// <summary>Links the selected series to a folder (SilverScreen's "Finn" / find by id).</summary>
    private async void btnSetFolder_Click(object sender, EventArgs e)
    {
        if (_current is not { } series) return;

        using var dialog = new FolderBrowserDialog
        {
            Description = $"Folder with {series.Item.Title}",
            UseDescriptionForTitle = true,
            InitialDirectory = series.FolderExists ? series.FolderPath! : _controller.SeriesFolder ?? string.Empty,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        LocalSeries? updated = null;
        await RunAsync("Saving folder…", async ct => updated = await _controller.SetFolderAsync(series, dialog.SelectedPath, ct));
        if (updated is null) return;

        _all = _all.Select(s => ReferenceEquals(s, series) ? updated : s).ToList();
        ApplyFilter();
        SelectSeries(updated);
        await ShowSeriesAsync(updated, refresh: false);
    }

    private void SelectSeries(LocalSeries series)
    {
        foreach (DataGridViewRow row in dgvSeries.Rows)
            if (dgvSeries.ItemAt(row.Index) is SeriesRow { Series: var s } && s.Item.ImdbId == series.Item.ImdbId)
            {
                dgvSeries.CurrentCell = row.Cells.Cast<DataGridViewCell>().First(c => c.Visible);
                return;
            }
    }

    #region Right-click menu

    /// <summary>Right-click selects the row first, so the menu acts on the series under the mouse.</summary>
    private void dgvSeries_CellMouseDown(object sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && e.ColumnIndex >= 0)
            dgvSeries.CurrentCell = dgvSeries[e.ColumnIndex, e.RowIndex];
    }

    private void seriesMenu_Opening(object sender, CancelEventArgs e)
    {
        menuChangeImdbId.Enabled = _current?.FolderPath is not null;
        menuOpenImdb.Enabled = _current is not null;
        if (_current is null) e.Cancel = true;
    }

    /// <summary>
    /// Re-link the folder to the right IMDb id when the series was matched to the wrong show
    /// (as SilverScreen's right-click menu allowed), e.g. the 2015 vs the 2024 "Dark Matter".
    /// </summary>
    private async void menuChangeImdbId_Click(object sender, EventArgs e)
    {
        if (_current is not { FolderPath: { } folder } series) return;

        var input = Microsoft.VisualBasic.Interaction.InputBox(
            $"The right IMDb id for the series in{Environment.NewLine}{folder}{Environment.NewLine}{Environment.NewLine}" +
            $"Now linked to: {series.Item.Title} ({series.Item.Year}) {series.Item.ImdbId}",
            "Change IMDb id", series.Item.ImdbId).Trim();
        if (input.Length == 0 || string.Equals(input, series.Item.ImdbId, StringComparison.OrdinalIgnoreCase)) return;
        if (!System.Text.RegularExpressions.Regex.IsMatch(input, @"^tt\d{7,9}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            MessageBox.Show(this, $"\"{input}\" is not an IMDb id (tt followed by 7–9 digits, e.g. tt19231492).", "Change IMDb id");
            return;
        }

        (Item Item, string? LinkedFolder)? found = null;
        var looked = false;
        await RunAsync($"Looking up {input}…", async ct =>
        {
            found = await _controller.LookUpAsync(input, ct);
            looked = true;
        });
        if (!looked) return; // cancelled or failed; RunAsync already reported it
        if (found is not { } f)
        {
            MessageBox.Show(this, $"Nothing found for {input}.", "Change IMDb id");
            return;
        }

        var (item, linkedFolder) = f;
        if (!string.Equals(item.Type, "series", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, $"{item.ImdbId} is \"{item.Title}\" ({item.Year}), a {item.Type ?? "title"}, not a series.", "Change IMDb id");
            return;
        }

        var question = $"Link{Environment.NewLine}{folder}{Environment.NewLine}{Environment.NewLine}" +
                       $"to:  {item.Title} ({item.Year})  {item.ImdbId}{Environment.NewLine}" +
                       $"instead of:  {series.Item.Title} ({series.Item.Year})  {series.Item.ImdbId}?";
        if (linkedFolder is not null && !string.Equals(linkedFolder, folder, StringComparison.OrdinalIgnoreCase))
            question += $"{Environment.NewLine}{Environment.NewLine}{item.Title} is now linked to{Environment.NewLine}{linkedFolder}{Environment.NewLine}That link will be replaced.";
        if (MessageBox.Show(this, question, "Change IMDb id", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        LocalSeries? updated = null;
        await RunAsync("Changing IMDb id…", async ct =>
        {
            updated = await _controller.ChangeImdbIdAsync(series, item, ct);
            _all = await _controller.GetSeriesAsync(ct);
        });
        if (updated is null) return;

        ApplyFilter();
        var shown = _all.FirstOrDefault(s => s.Item.ImdbId == updated.Item.ImdbId) ?? updated;
        SelectSeries(shown);
        await ShowSeriesAsync(shown, refresh: false);
        ShowStatus($"{folder} is now linked to {item.Title} ({item.Year}) {item.ImdbId}. {series.Item.Title} {series.Item.ImdbId} stays in the library without a folder.");
    }

    private void menuOpenImdb_Click(object sender, EventArgs e)
    {
        if (_current is { } series)
            Process.Start(new ProcessStartInfo($"https://www.imdb.com/title/{series.Item.ImdbId}/") { UseShellExecute = true });
    }

    #endregion

    #region Find new series

    /// <summary>
    /// Links the folders in the series folder that aren't linked yet: automatically when the name has an IMDb tag
    /// or a title and year that match clearly, otherwise by asking, one folder at a time. Hold Shift to be asked
    /// about folders answered with "Don't ask again" too.
    /// </summary>
    private void btnMissing_Click(object sender, EventArgs e) =>
        ActivatorUtilities.CreateInstance<MissingEpisodesForm>(_services).ShowFrom(this);

    private async void btnFindNew_Click(object sender, EventArgs e)
    {
        var includeIgnored = (ModifierKeys & Keys.Shift) != 0;
        NewFolderScan? scan = null;
        IReadOnlyList<NewSeriesResult> results = [];
        await RunAsync("Looking for new folders…", async ct =>
        {
            scan = await _newSeries.FindNewFoldersAsync(includeIgnored, ct);
            if (scan.Folders.Count == 0) return;
            var progress = new Progress<string>(s => ShowStatus($"Matching {s}"));
            results = await _newSeries.AddAutomaticallyAsync(scan.Folders, progress, ct);
        });
        if (scan is null || (scan.Folders.Count > 0 && results.Count == 0)) return; // failed or cancelled; already reported
        if (scan.Folders.Count == 0)
        {
            ShowStatus($"No new folders in {scan.Root}." + IgnoredNote(scan));
            return;
        }

        var answers = new Dictionary<NewSeriesResult, (SeriesLookupChoice Choice, Item? Item)>();
        var ask = results.Where(r => r.Status == NewSeriesStatus.NeedsInput).ToList();
        for (var i = 0; i < ask.Count; i++)
        {
            using var dialog = ActivatorUtilities.CreateInstance<SeriesLookupDialog>(
                _services, ask[i].Folder, $"{i + 1} of {ask.Count}", ask[i].Note ?? "");
            dialog.ShowDialog(this);
            answers[ask[i]] = (dialog.Choice, dialog.LinkedItem);
            if (dialog.Choice == SeriesLookupChoice.Stop) break;
        }

        await RunAsync("Loading series…", async ct =>
        {
            _all = await _controller.GetSeriesAsync(ct);
            ApplyFilter();
        });
        await ShowSelectedSeriesAsync();

        var summary = Summarize(scan, results, answers);
        ShowStatus(summary.Status);
        MessageBox.Show(this, summary.Report, "Find new series", MessageBoxButtons.OK, MessageBoxIcon.Information);

        // Kodi .nfo for the series just linked (Kino:Kodi:WriteNfoAfterScan), as the movie scans do.
        var linked = results.Where(r => r.Status == NewSeriesStatus.Linked).Select(r => r.Item!.ImdbId)
            .Concat(answers.Where(a => a.Value.Choice == SeriesLookupChoice.Linked).Select(a => a.Value.Item!.ImdbId))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newSeries = _all.Where(s => linked.Contains(s.Item.ImdbId)).ToList();
        if (_nfo.WriteAfterScan && newSeries.Count > 0)
        {
            var reports = new NfoReport[newSeries.Count];
            await RunAsync("Writing Kodi .nfo for the new series…", async ct =>
            {
                for (var i = 0; i < newSeries.Count; i++)
                    reports[i] = await _controller.WriteKodiNfoAsync(newSeries[i], NfoWriteMode.MissingOnly, ct);
            });
            var done = reports.OfType<NfoReport>().ToList();
            if (done.Count > 0)
                ShowNfoReport(new NfoReport(done.Sum(r => r.Written), done.Sum(r => r.Unchanged), done.Sum(r => r.ReplacedOther),
                    done.Sum(r => r.NoDetails), done.SelectMany(r => r.Failed).ToList()));
        }
    }

    private static (string Status, string Report) Summarize(
        NewFolderScan scan, IReadOnlyList<NewSeriesResult> results, Dictionary<NewSeriesResult, (SeriesLookupChoice Choice, Item? Item)> answers)
    {
        static string Series(Item i) => $"{i.Title} ({i.Year}) {i.ImdbId}";
        var auto = results.Where(r => r.Status == NewSeriesStatus.Linked).ToList();
        var elsewhere = results.Where(r => r.Status == NewSeriesStatus.LinkedElsewhere).ToList();
        var byHand = answers.Where(a => a.Value.Choice == SeriesLookupChoice.Linked).ToList();
        var ignored = answers.Count(a => a.Value.Choice == SeriesLookupChoice.Ignore);
        var notDone = results.Count(r => r.Status == NewSeriesStatus.NeedsInput) - byHand.Count - ignored;

        var lines = new List<string> { $"{scan.Folders.Count} folder(s) in {scan.Root} were not linked to a series.", "" };
        void Section(string title, IEnumerable<string> items)
        {
            var list = items.ToList();
            if (list.Count == 0) return;
            lines.Add($"{title}: {list.Count}");
            lines.AddRange(list.Take(15).Select(s => "   " + s));
            if (list.Count > 15) lines.Add($"   … and {list.Count - 15} more");
            lines.Add("");
        }
        Section("Linked automatically", auto.Select(r => $"{r.Folder.Name}  →  {Series(r.Item!)} {r.Note}"));
        Section("Linked by you", byHand.Select(a => $"{a.Key.Folder.Name}  →  {Series(a.Value.Item!)}"));
        Section("Already linked to another folder (not changed; use Change IMDb id or Set folder… if wrong)",
            elsewhere.Select(r => $"{r.Folder.Name}: {Series(r.Item!)} is in {r.OtherFolder}"));
        if (ignored > 0) lines.Add($"Won't be asked about again: {ignored}");
        if (notDone > 0) lines.Add($"Skipped (asked again next time): {notDone}");
        var note = IgnoredNote(scan);
        if (note.Length > 0) lines.Add(note.Trim());

        var status = $"New series: {auto.Count + byHand.Count} linked, {elsewhere.Count} already linked elsewhere, {notDone} skipped." + note;
        return (status, string.Join(Environment.NewLine, lines).TrimEnd());
    }

    private static string IgnoredNote(NewFolderScan scan) =>
        scan.IgnoredCount == 0 ? "" : $" {scan.IgnoredCount} folder(s) you chose not to be asked about again (hold Shift and click Find new series… to include them).";

    #endregion

    private void btnAddToWatchlist_Click(object sender, EventArgs e)
    {
        if (_current is not { } series) return;
        using var dialog = ActivatorUtilities.CreateInstance<AddToWatchlistDialog>(_services, series.Item.ImdbId, series.Item.Title);
        if (dialog.ShowDialog(this) == DialogResult.OK) ShowStatus(dialog.ResultMessage);
    }

    protected override void OnBusyChanged(bool busy)
    {
        base.OnBusyChanged(busy);
        toolbar.Enabled = !busy;
        if (busy) btnSubtitles.Enabled = false;
        else ShowSubtitleStatus();
        progress.Visible = busy;
    }

    protected override void DisplayStatus(string text) => lblStatus.Text = text;

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _toolTip.Dispose();
        _posterCts?.Cancel();
        _posterCts?.Dispose();
        _stillCts?.Cancel();
        _stillCts?.Dispose();
        base.OnFormClosed(e);
    }

    internal sealed record SeriesRow(
        string Title, string Year, int Seasons, string Rating, string Folder,
        [property: Browsable(false)] LocalSeries Series, [property: Browsable(false)] RecentSeriesUpdate? Recent)
    {
        /// <summary>When Plex last got an episode of it (after "Recently updated"); sorts the list, not shown.</summary>
        [Browsable(false)] public DateTime? LastOnPlex => Recent?.LastAdded;

        /// <param name="recent">The series' new episodes on Plex, after "Recently updated".</param>
        public static SeriesRow From(LocalSeries s, RecentSeriesUpdate? recent = null) => new(
            s.Item.Title, s.Item.Year ?? "", s.TotalSeasons, s.Item.ImdbRating ?? "",
            s.FolderPath is null ? "none" : !s.FolderExists ? "missing" : s.FolderTooBroad ? "too broad" : "yes", s, recent);
    }

    internal sealed record EpisodeRow(
        int Episode, string Title, string Aired, string Rating, string OnDisk,
        [property: Browsable(false)] EpisodeView View)
    {
        public static EpisodeRow From(EpisodeView v) => new(
            v.Episode.EpisodeNumber,
            v.Episode.Title,
            v.Episode.AirDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            v.Episode.Rating?.ToString("0.0", CultureInfo.InvariantCulture) ?? "",
            v.OnDisk ? "yes" : "",
            v);
    }
}
