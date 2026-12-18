using System.Xml.Linq;
using Kolibri.Kino.Controllers.Cleanup;
using Kolibri.Kino.Controllers.Kodi;
using Kolibri.Kino.Core;
using Kolibri.Kino.Core.Models;
using Kolibri.Kino.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OMDbApiNet.Model;

namespace Kolibri.Kino.Tests;

public sealed class KodiNfoTests : IDisposable
{
    private readonly TempDatabase _temp = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("kino-nfo-").FullName;

    public void Dispose()
    {
        _temp.Dispose();
        foreach (var file in Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_folder, recursive: true);
    }

    private static Item Inception() => new()
    {
        ImdbId = "tt1375666",
        Title = "Inception",
        Year = "2010",
        Rated = "PG-13",
        Released = "16 Jul 2010",
        Runtime = "148 min",
        Genre = "Action, Adventure, Sci-Fi",
        Director = "Christopher Nolan",
        Writer = "Christopher Nolan",
        Actors = "Leonardo DiCaprio, Joseph Gordon-Levitt, Elliot Page",
        Plot = "A thief who steals corporate secrets & more.",
        Country = "United States, United Kingdom",
        Poster = "https://example.test/inception.jpg",
        ImdbRating = "8.8",
        ImdbVotes = "2,512,345",
        Production = "N/A",
    };

    [Fact]
    public void Movie_nfo_has_Kodis_tags_and_the_marker()
    {
        var text = KodiNfo.ForMovie(Inception());
        var movie = XDocument.Parse(text).Root!;

        Assert.True(KodiNfo.IsKinoText(text));
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("movie", movie.Name.LocalName);
        Assert.Equal("Inception", (string?)movie.Element("title"));
        Assert.Equal("2010", (string?)movie.Element("year"));
        Assert.Equal("2010-07-16", (string?)movie.Element("premiered"));
        Assert.Equal("148", (string?)movie.Element("runtime"));
        Assert.Equal("PG-13", (string?)movie.Element("mpaa"));
        Assert.Equal("A thief who steals corporate secrets & more.", (string?)movie.Element("plot"));
        Assert.Equal(["Action", "Adventure", "Sci-Fi"], movie.Elements("genre").Select(e => e.Value));
        Assert.Equal(["United States", "United Kingdom"], movie.Elements("country").Select(e => e.Value));
        Assert.Equal("Christopher Nolan", (string?)movie.Element("director"));
        Assert.Equal("Christopher Nolan", (string?)movie.Element("credits"));
        Assert.Null(movie.Element("studio")); // "N/A"

        var id = movie.Element("uniqueid")!;
        Assert.Equal(("imdb", "true", "tt1375666"), ((string?)id.Attribute("type"), (string?)id.Attribute("default"), id.Value));

        var rating = movie.Element("ratings")!.Element("rating")!;
        Assert.Equal(("imdb", "8.8", "2512345"), ((string?)rating.Attribute("name"), (string?)rating.Element("value"), (string?)rating.Element("votes")));

        var thumb = movie.Element("thumb")!;
        Assert.Equal(("poster", "https://example.test/inception.jpg"), ((string?)thumb.Attribute("aspect"), thumb.Value));

        Assert.Equal([("Leonardo DiCaprio", "0"), ("Joseph Gordon-Levitt", "1"), ("Elliot Page", "2")],
            movie.Elements("actor").Select(a => ((string)a.Element("name")!, (string)a.Element("order")!)));
    }

    [Fact]
    public void Missing_values_are_left_out_and_writer_notes_dropped()
    {
        var item = new Item
        {
            ImdbId = "tt0000001", Title = "Bare", Year = "2001–", ImdbRating = "N/A", Poster = "N/A", Runtime = "N/A",
            Writer = "Jonathan Nolan (screenplay), Christopher Nolan (story), Christopher Nolan (screenplay)",
        };

        var movie = XDocument.Parse(KodiNfo.ForMovie(item)).Root!;

        Assert.Equal("2001", (string?)movie.Element("year"));
        Assert.Null(movie.Element("ratings"));
        Assert.Null(movie.Element("thumb"));
        Assert.Null(movie.Element("runtime"));
        Assert.Null(movie.Element("plot"));
        Assert.Equal(["Jonathan Nolan", "Christopher Nolan"], movie.Elements("credits").Select(e => e.Value));
    }

    [Fact]
    public void Tvshow_nfo_has_the_series_and_its_status()
    {
        var series = new Item { ImdbId = "tt0903747", Title = "Breaking Bad", Year = "2008–2013", Genre = "Crime, Drama", ImdbRating = "9.5",
            Plot = "A teacher turns to crime.", Actors = "Bryan Cranston, Aaron Paul", Poster = "https://example.test/bb.jpg" };

        var show = XDocument.Parse(KodiNfo.ForTvShow(series)).Root!;

        Assert.Equal("tvshow", show.Name.LocalName);
        Assert.Equal(("Breaking Bad", "2008", "Ended"), ((string?)show.Element("title"), (string?)show.Element("year"), (string?)show.Element("status")));
        Assert.Equal("tt0903747", (string?)show.Element("uniqueid"));
        Assert.Equal(["Crime", "Drama"], show.Elements("genre").Select(e => e.Value));
        Assert.Equal("Continuing", (string?)XDocument.Parse(KodiNfo.ForTvShow(new Item { Title = "X", Year = "2018–" })).Root!.Element("status"));
    }

    [Fact]
    public void Episode_nfo_holds_one_episodedetails_per_episode_in_the_file()
    {
        var series = new Item { Title = "Buffy" };
        var text = KodiNfo.ForEpisodes(series,
        [
            new SeriesEpisode(1, 1, "Welcome to the Hellmouth", new DateTime(1997, 3, 10), "Pilot.", 7.6, 44, "https://example.test/s.jpg", "tt0452716"),
            new SeriesEpisode(1, 2, "The Harvest", null, null, null, null, null, null),
        ]);

        Assert.True(KodiNfo.IsKinoText(text));
        Assert.Equal(1, text.Split("<?xml").Length - 1);
        var episodes = XDocument.Parse($"<all>{text[(text.IndexOf("?>", StringComparison.Ordinal) + 2)..]}</all>").Root!.Elements("episodedetails").ToList();
        Assert.Equal(2, episodes.Count);
        var first = episodes[0];
        Assert.Equal(("Welcome to the Hellmouth", "Buffy", "1", "1", "1997-03-10", "44", "7.6", "tt0452716"),
            ((string?)first.Element("title"), (string?)first.Element("showtitle"), (string?)first.Element("season"), (string?)first.Element("episode"),
             (string?)first.Element("aired"), (string?)first.Element("runtime"), (string?)first.Element("ratings")?.Element("rating")?.Element("value"),
             (string?)first.Element("uniqueid")));
        Assert.Equal(("The Harvest", "2"), ((string?)episodes[1].Element("title"), (string?)episodes[1].Element("episode")));
        Assert.Null(episodes[1].Element("aired"));
    }

    [Theory]
    [InlineData(@"M:\Inception (2010)\Inception.2010.1080p.mkv", @"M:\Inception (2010)\Inception.2010.1080p.nfo")]
    [InlineData("/media/Movies/Up/Up.avi", "/media/Movies/Up/Up.nfo")]
    public void Nfo_goes_next_to_the_video_with_its_name(string video, string nfo) =>
        Assert.Equal(nfo, KodiNfo.PathFor(video));

    [Fact]
    public async Task Cleanup_keeps_Kinos_nfo_and_deletes_an_uploaders()
    {
        var ours = Write(@"A\A.nfo", KodiNfo.ForMovie(Inception()));
        var theirs = Write(@"B\B.nfo", "RELEASE INFO by SomeGroup");
        var controller = new CleanupController(new FileSystemFolderCleaner(), Options.Create(new KinoOptions()), NullLogger<CleanupController>.Instance);

        var plan = await controller.PlanAsync([_folder]);

        Assert.Equal(theirs, Assert.Single(plan.Files));
        Assert.True(File.Exists(ours));
    }

    [Fact]
    public async Task Writes_missing_nfo_replaces_uploaders_and_keeps_its_own()
    {
        var withNone = Write(@"Inception (2010)\Inception.mkv", "x");
        var withUploader = Write(@"Up (2009)\Up.avi", "x");
        var uploaderNfo = Write(@"Up (2009)\Up.nfo", "RELEASE INFO");
        var noDetails = Write(@"Unknown\Unknown.mkv", "x");
        var up = new Item { ImdbId = "tt1049413", Title = "Up", Year = "2009" };

        using var db = new KinoDatabase(_temp.Path);
        var controller = await ControllerAsync(db, (Inception(), withNone), (up, withUploader), (null, noDetails));

        var first = await controller.WriteForFolderAsync(_folder, NfoWriteMode.MissingOnly);

        Assert.Equal((2, 1, 1, 0), (first.Written, first.ReplacedOther, first.NoDetails, first.Failed.Count));
        Assert.Equal("Inception", (string?)XDocument.Load(KodiNfo.PathFor(withNone)).Root!.Element("title"));
        Assert.True(KodiNfo.IsWrittenByKino(uploaderNfo));

        // Run again: nothing to do. Then refresh details: only the changed one is written.
        var second = await controller.WriteForFolderAsync(_folder, NfoWriteMode.MissingOnly);
        Assert.Equal((0, 2), (second.Written, second.Unchanged));

        up.Plot = "An old man ties balloons to his house.";
        await new LiteDbMovieRepository(db).UpsertAsync(up);
        Assert.Equal(0, (await controller.WriteForFolderAsync(_folder, NfoWriteMode.MissingOnly)).Written);
        var all = await controller.WriteForFolderAsync(_folder, NfoWriteMode.OverwriteAll);
        Assert.Equal((1, 1), (all.Written, all.Unchanged));
        Assert.Contains("balloons", File.ReadAllText(uploaderNfo));
        Assert.Equal("1 written, 1 already up to date, 1 without details", all.Summary);
    }

    [Fact]
    public async Task Writes_one_file_after_a_manual_link()
    {
        var video = Write(@"Inception (2010)\Inception.mkv", "x");
        using var db = new KinoDatabase(_temp.Path);
        var controller = await ControllerAsync(db, (Inception(), video));

        var report = await controller.WriteForFileAsync(video);

        Assert.Equal(1, report.Written);
        Assert.True(KodiNfo.IsWrittenByKino(KodiNfo.PathFor(video)));
    }

    private async Task<KodiNfoController> ControllerAsync(KinoDatabase db, params (Item? Item, string Path)[] movies)
    {
        var files = new LiteDbFileItemRepository(db);
        var repo = new LiteDbMovieRepository(db);
        var n = 0;
        foreach (var (item, path) in movies)
        {
            var id = item?.ImdbId ?? $"tt99{n++:00000}";
            await files.UpsertAsync(new FileItem { ImdbId = id, FullName = path });
            if (item is not null) await repo.UpsertAsync(item);
        }
        return new KodiNfoController(files, repo, new FileSystemMediaScanner(), Options.Create(new KinoOptions()),
            NullLogger<KodiNfoController>.Instance);
    }

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_folder, relative.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }
}
