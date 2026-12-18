using System.Xml.Linq;
using Kolibri.Kino.Controllers.Subtitles;
using Kolibri.Kino.Core.Abstractions;
using Kolibri.Kino.Core.Models;
using Kolibri.Kino.Data;

namespace Kolibri.Kino.Tests;

public sealed class PlexSubtitlesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("kino-plexsubs-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Only_subtitle_streams_with_a_file_of_their_own_are_listed()
    {
        var metadata = XDocument.Parse("""
            <MediaContainer><Video ratingKey="10"><Media><Part>
              <Stream id="1" streamType="1" codec="h264" />
              <Stream id="2" streamType="3" codec="srt" languageCode="eng" />
              <Stream id="3" streamType="3" codec="srt" languageCode="nor" languageTag="nb" key="/library/streams/3" forced="1" />
              <Stream id="4" streamType="3" codec="srt" languageCode="eng" key="/library/streams/4" hearingImpaired="1" />
              <Stream id="4" streamType="3" codec="srt" languageCode="eng" key="/library/streams/4" hearingImpaired="1" />
            </Part></Media></Video></MediaContainer>
            """);

        var subtitles = PlexLibrary.ParseSubtitles(metadata);

        Assert.Equal(
            [
                new MediaServerSubtitle("/library/streams/3", "srt", "nor", "nb", true, false),
                new MediaServerSubtitle("/library/streams/4", "srt", "eng", null, false, true),
            ],
            subtitles);
    }

    [Theory]
    [InlineData("nor", null, true)]
    [InlineData("nob", "nb", true)]
    [InlineData(null, "nb", true)]
    [InlineData("eng", "en", true)]
    [InlineData("swe", "sv", false)]
    [InlineData(null, null, false)]
    public void Languages_from_Settings_match_Plex_codes(string? code, string? tag, bool matches) =>
        Assert.Equal(matches, PlexSubtitlesController.MatchesLanguage(new MediaServerSubtitle("/k", "srt", code, tag, false, false), ["NO", "EN"]));

    [Fact]
    public void File_names_follow_the_movie_for_Kodi()
    {
        var movie = @"X:\Heat (1995)\Heat.1995.1080p.mkv";
        Assert.Equal("Heat.1995.1080p.eng.srt", PlexSubtitlesController.FileName(movie, new("/k", "srt", "eng", "en", false, false)));
        Assert.Equal("Heat.1995.1080p.nor.forced.sdh.ass", PlexSubtitlesController.FileName(movie, new("/k", "ass", "nor", null, true, true)));
    }

    [Fact]
    public async Task Plex_subtitles_in_the_chosen_languages_go_to_Subs_without_overwriting()
    {
        var movie = Path.Combine(_folder, "Heat.1995.mkv");
        File.WriteAllText(movie, "video");
        var folder = new FileSystemSubtitleFolder();
        folder.SaveToSubs(movie, "Heat.1995.eng.srt", [1]);
        var server = new FakeServer(
            new MediaServerSubtitle("/a", "srt", "eng", null, false, false),
            new MediaServerSubtitle("/b", "srt", "swe", null, false, false),
            new MediaServerSubtitle("/c", "pgs", "eng", null, false, false),
            new MediaServerSubtitle("/d", "srt", "nor", null, false, false));
        var controller = new PlexSubtitlesController(server, folder, new InMemorySettingsStore(new UserSettings { SubtitleLanguages = "NO,EN" }));

        var written = await controller.CopyToSubsAsync("tt0113277", movie);

        Assert.Equal(2, written);
        Assert.Equal(["Heat.1995.eng (2).srt", "Heat.1995.eng.srt", "Heat.1995.nor.srt"],
            Directory.GetFiles(Path.Combine(_folder, "Subs")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(SubtitleState.SubsFolder, folder.GetStatus(movie).State);
    }

    private sealed class FakeServer(params MediaServerSubtitle[] subtitles) : IMediaServerSubtitles
    {
        public bool IsConfigured => true;

        public Task<IReadOnlyList<MediaServerSubtitle>> GetSubtitlesAsync(string imdbId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MediaServerSubtitle>>(subtitles);

        public Task<byte[]> DownloadSubtitleAsync(MediaServerSubtitle subtitle, CancellationToken ct = default) =>
            Task.FromResult("1\n00:00:01,000 --> 00:00:02,000\nHi\n"u8.ToArray());
    }
}
