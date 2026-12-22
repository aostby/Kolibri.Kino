using Kolibri.Kino.Controllers.Cleanup;
using Kolibri.Kino.Core;
using Kolibri.Kino.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Kolibri.Kino.Tests;

public sealed class JunkSubtitlesTests : IDisposable
{
    // What YTS puts next to its movies (Escape.From.L.A..1996.720p.BluRay.x264.AAC-[YTS.MX].srt, 267 bytes).
    private const string YtsAd = """
        1
        00:00:30,000 --> 00:00:36,000
        Provided by YTS.MX

        2
        00:00:36,500 --> 00:00:42,000
        Find the official YIFY movies site at
        https://YTS.MX

        3
        00:30:30,000 --> 00:30:36,000
        Downloaded from YTS.MX

        4
        01:00:30,000 --> 01:00:36,000
        Download more movies for free
        from YTS.MX
        """;

    // Forced subtitles from YTS (Switzerland 2026, 273 bytes): its two ad lines, then real text. Kept.
    private const string YtsForced = """
        1
        00:00:02,000 --> 00:00:07,000
        Downloaded from
        YTS.BZ

        2
        00:00:08,000 --> 00:00:13,000
        Official YIFY movies site:
        YTS.BZ

        3
        01:25:34,004 --> 01:25:38,133
        [in German] I have to urgently
        contact Peggy Balfour-Pecorini.
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("kino-junk-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Only_ads_is_junk() => Assert.True(JunkSubtitles.IsJunk(YtsAd));

    [Fact]
    public void Forced_subtitles_with_ads_first_are_kept() => Assert.False(JunkSubtitles.IsJunk(YtsForced));

    [Fact]
    public void A_short_real_subtitle_is_kept() => Assert.False(JunkSubtitles.IsJunk("""
        1
        01:01:51,583 --> 01:01:52,793
        Watch out for Nismo, coming up behind you!
        """));

    [Theory]
    [InlineData("")]
    [InlineData("  \r\n \r\n")]
    [InlineData("\uFEFF")]
    public void Empty_is_junk(string text) => Assert.True(JunkSubtitles.IsJunk(text.TrimStart('\uFEFF')));

    [Fact]
    public void Not_srt_inside_is_kept() => Assert.False(JunkSubtitles.IsJunk("{1}{100}A MicroDVD subtitle named .srt"));

    [Theory]
    [InlineData("Subtitles by explosiveskull\nwww.OpenSubtitles.org", true)]
    [InlineData("<i></i>", true)]
    [InlineData("Synced by GoldenBeard", true)]
    [InlineData("Father Esparza?", false)]
    [InlineData("I'm here for confession…", false)]
    public void Ad_lines(string text, bool ad) => Assert.Equal(ad, JunkSubtitles.IsAd(text));

    [Fact]
    public void Files_larger_than_the_limit_are_never_read_as_junk()
    {
        var path = Path.Combine(_folder, "Big.srt");
        File.WriteAllText(path, YtsAd + new string(' ', (int)JunkSubtitles.MaxJunkBytes));
        Assert.False(JunkSubtitles.IsJunkFile(path));
    }

    [Fact]
    public async Task Cleanup_finds_the_ad_srt_but_not_the_forced_or_real_ones()
    {
        var movie = Directory.CreateDirectory(Path.Combine(_folder, "Escape From L.A. (1996) [720p] [BluRay] [YTS.MX]")).FullName;
        var ad = Write(movie, "Escape.From.L.A..1996.720p.BluRay.x264.AAC-[YTS.MX].srt", YtsAd);
        Write(movie, "Escape.From.L.A..1996.720p.BluRay.x264.AAC-[YTS.MX].mp4", "video");
        Write(movie, @"Subs\Forced.eng.srt", YtsForced);
        Write(movie, @"Subs\Escape.From.L.A..1996.720p.BluRay.x264.AAC-[YTS.MX].nor.srt",
            "1\n00:01:00,000 --> 00:01:02,000\nHva gjør du her?\n");

        var controller = new CleanupController(new FileSystemFolderCleaner(), Options.Create(new KinoOptions()),
            NullLogger<CleanupController>.Instance);
        var plan = await controller.PlanAsync([_folder]);

        Assert.Equal(ad, Assert.Single(plan.Files));
    }

    private static string Write(string folder, string relative, string text)
    {
        var path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }
}
