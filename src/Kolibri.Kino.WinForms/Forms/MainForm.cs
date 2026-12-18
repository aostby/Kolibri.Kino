using Kolibri.Kino.Controllers.Watchlists;
using Kolibri.Kino.WinForms.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kolibri.Kino.WinForms.Forms;

/// <summary>
/// Kino's MDI main window: the menus that open the other windows, which then stay inside its frame.
/// Opens <see cref="KinoForm"/> (search) at start.
/// </summary>
public partial class MainForm : Form, IStatusDisplay
{
    private readonly IServiceProvider _services;
    private readonly ILogger _log = KinoLog.Factory.CreateLogger<MainForm>();
    private readonly Kolibri.Kino.Core.Abstractions.IStorageStatus _storage;
    private readonly ToolStripStatusLabel _storageLabel = new() { BorderSides = ToolStripStatusLabelBorderSides.Left, Padding = new Padding(6, 0, 0, 0) };

    public MainForm(IServiceProvider services)
    {
        _services = services;
        InitializeComponent();
        AppIcon.Apply(this);
        // "Kolibri.Kino 1.0.0": <Product> and <Version> in the .csproj.
        Text = $"{Application.ProductName} {typeof(MainForm).Assembly.GetName().Version?.ToString(3)}";

        // Where the library is: MariaDB through KMDb, or the LiteDB file (right in the status bar; details in the tooltip).
        _storage = services.GetRequiredService<Kolibri.Kino.Core.Abstractions.IStorageStatus>();
        statusStrip.ShowItemToolTips = true;
        statusStrip.Items.Add(_storageLabel);
        ShowStorage();
        _storage.Changed += OnStorageChanged;
        FormClosed += (_, _) => _storage.Changed -= OnStorageChanged;
    }

    private void OnStorageChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || Disposing) return;
        BeginInvoke(() =>
        {
            ShowStorage();
            Report(_storage.Current.Message);
        });
    }

    private void ShowStorage()
    {
        var state = _storage.Current;
        _storageLabel.Text = state.UsesKmdb ? "Library: MariaDB (KMDb)" : "Library: LiteDB file";
        _storageLabel.ToolTipText = state.Message
            + (state.UsesKmdb ? "" : "\nMariaDB through KMDb is better when available (KMDb URL in Settings → Uranus).")
            + (state.PendingChanges > 0 ? $"\n{state.PendingChanges} change(s) wait to be sent to KMDb." : "");
    }

    /// <summary>
    /// Shows <paramref name="text"/> in the status bar at the bottom. Safe from any thread; ignored once closed.
    /// Other windows use <see cref="Mdi.ShowMainStatus"/>.
    /// </summary>
    public void SetStatus(string text)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            BeginInvoke(() => SetStatus(text));
            return;
        }
        lblStatus.Text = text;
    }

    /// <summary>The main window's own messages: shown and logged. (<see cref="SetStatus"/> only shows: other windows log their own.)</summary>
    private void Report(string text)
    {
        _log.Log(KinoLog.LevelOf(text), "{Status}", text);
        SetStatus(text);
    }

    private void MainForm_Shown(object sender, EventArgs e)
    {
        var kino = _services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Kolibri.Kino.Core.KinoOptions>>().Value;
        _log.LogInformation("{Title} started; database {Database}", Text, kino.LiteDbPath);
        this.ShowSingle<KinoForm>(_services);
        _ = ImportPlexPlaylistsAsync();
    }

    /// <summary>
    /// In the background at start, with Plex set up: Plex playlists that aren't Kino watchlists yet become watchlists
    /// (see <see cref="WatchlistController.ImportPlexPlaylistsAsync"/>). Reported in the status bar and the log.
    /// </summary>
    private async Task ImportPlexPlaylistsAsync()
    {
        var watchlists = ActivatorUtilities.CreateInstance<WatchlistController>(_services);
        if (!watchlists.PlexConfigured) return;
        try
        {
            var r = await watchlists.ImportPlexPlaylistsAsync();
            if (r.PlexError is not null) Report($"Error: Plex playlists couldn't be read: {r.PlexError}");
            var made = r.Lists.Where(l => l.Added > 0).Select(l => $"{l.Name} ({l.Added})").ToList();
            if (made.Count > 0)
                Report($"From Plex: {made.Count} new watchlist(s): {string.Join(", ", made)}" +
                       (r.MarkedWatched > 0 ? $"; {r.MarkedWatched} watched on Plex, marked watched" : "") +
                       (r.Skipped > 0 ? $"; {r.Skipped} left out (already on a list, or no IMDb id; see Help → Log)." : "."));
        }
        catch (Exception ex)
        {
            Report($"Error: bringing in Plex's playlists failed: {ex.Message}");
        }

        // Then the watched marks, in step with Plex; nothing moves between lists (see UpdateWatchedAsync).
        try
        {
            var w = await watchlists.UpdateWatchedAsync();
            if (w.AddedFromPlex.Count + w.MarkedFromPlex + w.PlexMarked > 0)
                Report($"Watched: {w.AddedFromPlex.Count} watched on Plex added to {WatchlistController.WatchedList}, " +
                       $"{w.MarkedFromPlex} on other lists marked watched" +
                       (w.PlexMarked > 0 ? $", {w.PlexMarked} marked watched on Plex." : "."));
            if (w.PlexError is not null) Report($"Error: marking watched movies on Plex stopped: {w.PlexError}");
        }
        catch (Exception ex)
        {
            Report($"Error: updating the {WatchlistController.WatchedList} list from Plex failed: {ex.Message}");
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _log.LogInformation("{Title} closed", Text);
        base.OnFormClosed(e);
    }

    #region File

    private void menuSettings_Click(object sender, EventArgs e)
    {
        using var form = ActivatorUtilities.CreateInstance<SettingsForm>(_services);
        if (form.ShowDialog(this) == DialogResult.OK) Report("Settings saved.");
        foreach (var kino in MdiChildren.OfType<KinoForm>()) kino.UpdateDefaultKeysBanner();
    }

    /// <summary>One Prowlarr window: the wishlist from Uranus (or a file) to search Prowlarr for; already open, it's brought forward.</summary>
    private void menuProwlarr_Click(object sender, EventArgs e) => this.ShowSingle<ProwlarrForm>(_services);

    private void menuSortByYear_Click(object sender, EventArgs e) => this.ShowSingle<SortByYearForm>(_services);

    /// <summary>File → Tools → Movies without subtitles: library movies with no .srt next to the file, coloured as in the details window.</summary>
    private void menuMissingSubtitles_Click(object sender, EventArgs e) => this.ShowSingle<MissingSubtitlesForm>(_services);

    #region Tools: delete empty folders (and leftover files)

    /// <summary>File → Tools → Delete empty folders: a folder to choose, and its empty folders go (no window of its own).</summary>
    private async void menuDeleteEmptyFolders_Click(object sender, EventArgs e)
    {
        if (ChooseFolder("Delete empty folders") is not { } root) return;
        await CleanAsync(root, [], $"Deleting empty folders in {root}…");
    }

    /// <summary>
    /// File → Tools → Delete empty folders and leftover files: the files matching Kino:Cleanup:FilePatterns (.nfo, .txt,
    /// .jpg …) are listed first, as after a scan in Local movies; Delete removes them and the empty folders, Cancel nothing.
    /// </summary>
    private async void menuDeleteLeftovers_Click(object sender, EventArgs e)
    {
        if (ChooseFolder("Delete empty folders and leftover files") is not { } root) return;
        var cleanup = _services.GetRequiredService<Kolibri.Kino.Controllers.Cleanup.CleanupController>();
        Kolibri.Kino.Controllers.Cleanup.CleanupPlan plan;
        UseWaitCursor = true;
        SetStatus($"Looking for leftover files in {root}…");
        try
        {
            plan = await cleanup.PlanAsync([root]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report($"Error: {root} couldn't be looked through: {ex.Message}");
            return;
        }
        finally
        {
            UseWaitCursor = false;
        }

        if (plan.Files.Count > 0)
        {
            using var dialog = new CleanupConfirmForm(plan, root, deleteEmptyFolders: true);
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                Report("Cleanup skipped; nothing was deleted.");
                return;
            }
        }
        else SetStatus($"No leftover files in {root}; deleting the empty folders.");
        await CleanAsync(root, plan.Files, $"Deleting {plan.Files.Count} leftover file(s) and the empty folders in {root}…");
    }

    /// <summary>The folder to clean up (starting in the movies folder from Settings); null on Cancel.</summary>
    private string? ChooseFolder(string title)
    {
        var start = _services.GetRequiredService<Kolibri.Kino.Core.Abstractions.ISettingsStore>().Current.UserFilePaths.MoviesSourcePath;
        using var dialog = new FolderBrowserDialog
        {
            Description = title,
            UseDescriptionForTitle = true,
            InitialDirectory = start is not null && Directory.Exists(start) ? start : "",
        };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
    }

    private async Task CleanAsync(string root, IReadOnlyList<string> files, string working)
    {
        var cleanup = _services.GetRequiredService<Kolibri.Kino.Controllers.Cleanup.CleanupController>();
        UseWaitCursor = true;
        SetStatus(working);
        try
        {
            var result = await cleanup.CleanFolderAsync(root, files);
            var text = (files.Count > 0 ? $"Deleted {result.FilesDeleted} leftover file(s) and " : "Deleted ") +
                       $"{result.FoldersDeleted} empty folder(s) in {root}" +
                       (result.Failed.Count > 0 ? $"; {result.Failed.Count} couldn't be deleted." : ".");
            SetStatus(text);
            MessageBox.Show(this, result.Failed.Count == 0 ? text
                    : text + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, result.Failed.Take(30)),
                "Delete empty folders", MessageBoxButtons.OK, result.Failed.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report($"Error: cleaning up {root} failed: {ex.Message}");
        }
        finally
        {
            UseWaitCursor = false;
        }
    }

    #endregion

    private void menuExit_Click(object sender, EventArgs e) => Close();

    #endregion

    #region Library

    private void menuSearch_Click(object sender, EventArgs e) => this.ShowSingle<KinoForm>(_services);

    private void menuLocalMovies_Click(object sender, EventArgs e) => this.ShowSingle<LocalMoviesForm>(_services);

    private void menuLocalSeries_Click(object sender, EventArgs e) => this.ShowSingle<LocalSeriesForm>(_services);

    private void menuWatchlists_Click(object sender, EventArgs e) => this.ShowSingle<WatchlistsForm>(_services);

    private void menuWishlist_Click(object sender, EventArgs e) => this.ShowSingle<WishlistForm>(_services);

    #endregion

    #region What's Up (outside the library)

    /// <summary>One Trending window: Movies when it opens; already open, it's brought forward as it is.</summary>
    private void menuTrending_Click(object sender, EventArgs e) => this.ShowSingle<TrendingForm>(_services);

    /// <summary>One Discover window: the season we're in when it opens; already open, it's brought forward as it is.</summary>
    private void menuDiscover_Click(object sender, EventArgs e) => this.ShowSingle<DiscoverForm>(_services);

    /// <summary>One Suggestions window: For you when it opens; already open, it's brought forward as it is.</summary>
    private void menuSuggestions_Click(object sender, EventArgs e) => this.ShowSingle<SuggestionsForm>(_services);

    #endregion

    #region Window (as in SilverScreen; the open windows are listed below)

    private void menuCascade_Click(object sender, EventArgs e) => LayoutMdi(MdiLayout.Cascade);

    private void menuTileHorizontal_Click(object sender, EventArgs e) => LayoutMdi(MdiLayout.TileHorizontal);

    private void menuTileVertical_Click(object sender, EventArgs e) => LayoutMdi(MdiLayout.TileVertical);

    private void menuArrangeIcons_Click(object sender, EventArgs e) => LayoutMdi(MdiLayout.ArrangeIcons);

    /// <summary>Closes (not just disposes) each window, so a running call is cancelled first.</summary>
    private void menuCloseAll_Click(object sender, EventArgs e)
    {
        var count = MdiChildren.Length;
        foreach (var child in MdiChildren) child.Close();
        Report($"{count - MdiChildren.Length} window(s) closed.");
    }

    #endregion

    #region Help

    /// <summary>F1: the help, at the part about the active window.</summary>
    private void menuHelpContents_Click(object sender, EventArgs e) =>
        HelpForm.Show(this, (ActiveMdiChild as AsyncForm)?.HelpTopic);

    private void menuAbout_Click(object sender, EventArgs e)
    {
        using var about = ActivatorUtilities.CreateInstance<AboutForm>(_services);
        about.ShowDialog(this);
        if (about.ShowUsageReport) this.ShowSingle<UsageReportForm>(_services);
        if (about.ShowLog) this.ShowSingle<LogForm>(_services);
    }

    private void menuLog_Click(object sender, EventArgs e) => this.ShowSingle<LogForm>(_services);

    private void menuUsage_Click(object sender, EventArgs e) => this.ShowSingle<UsageReportForm>(_services);

    #endregion
}
