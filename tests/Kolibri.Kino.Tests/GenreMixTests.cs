using Kolibri.Kino.Controllers.Library;
using OMDbApiNet.Model;

namespace Kolibri.Kino.Tests;

public sealed class GenreMixTests
{
    private static readonly DateTime Today = new(2026, 12, 22);
    private static readonly Dictionary<string, int> NoRatings = [];

    private static Item Movie(string id, string rating = "7.0", string year = "2010", string? votes = "200,000", string? director = null, string? actors = null) =>
        new() { ImdbId = id, Title = id, ImdbRating = rating, Year = year, ImdbVotes = votes, Director = director, Actors = actors };

    private static List<string> Order(IReadOnlyList<Item> items, IEnumerable<string>? watched = null, Dictionary<string, int>? ratings = null,
        DateTime? today = null, string genre = "Drama") =>
        new GenreMix(new GenreMix.Taste(items, watched ?? [], ratings ?? NoRatings), today ?? Today)
            .Order(genre, items, i => i, 20).Select(i => i.ImdbId).ToList();

    /// <summary>How often <paramref name="first"/> comes before <paramref name="second"/>, over 200 days: the daily draw evens out.</summary>
    private static double Share(string first, string second, IReadOnlyList<Item> items, IEnumerable<string>? watched = null, Dictionary<string, int>? ratings = null) =>
        Enumerable.Range(0, 200).Count(d =>
        {
            var order = Order(items, watched, ratings, new DateTime(2026, 1, 1).AddDays(d));
            return order.IndexOf(first) < order.IndexOf(second);
        }) / 200.0;

    [Fact]
    public void Same_order_all_day_another_the_next_day_and_in_another_genre()
    {
        var items = Enumerable.Range(0, 60).Select(n => Movie($"tt{n}")).ToList();
        Assert.Equal(Order(items), Order(items));
        Assert.NotEqual(Order(items), Order(items, today: Today.AddDays(1)));
        Assert.NotEqual(Order(items), Order(items, genre: "Comedy"));
    }

    [Fact]
    public void A_seen_movie_comes_after_an_equally_good_unseen_one_but_is_still_there()
    {
        Item[] items = [Movie("seen", "8.0"), Movie("rated", "8.0"), Movie("unseen", "8.0")];
        var order = Order(items, ["seen"], new() { ["rated"] = 9 });
        Assert.Equal("unseen", order[0]);
        Assert.Equal(3, order.Count);
    }

    [Fact]
    public void A_much_better_movie_always_comes_first() =>
        Assert.Equal(1, Share("good", "bad", [Movie("bad", "5.0"), Movie("good", "8.0")]));

    [Fact]
    public void Of_two_as_good_the_newer_and_the_one_like_what_you_have_seen_mostly_come_first()
    {
        Assert.InRange(Share("new", "old", [Movie("old", year: "1980"), Movie("new", year: "2026")]), 0.7, 0.999);

        Item[] items =
        [
            Movie("other", director: "Someone Else"), Movie("like", director: "Denis Villeneuve", actors: "Amy Adams"),
            Movie("seen", director: "Denis Villeneuve", actors: "Amy Adams, Jeremy Renner"),
        ];
        Assert.InRange(Share("like", "other", items, ["seen"], new() { ["seen"] = 9 }), 0.6, 0.999);
    }

    [Fact]
    public void People_in_a_movie_you_disliked_give_nothing()
    {
        Item[] items = [Movie("seen", director: "A"), Movie("like", director: "A")];
        Assert.Equal(0, new GenreMix.Taste(items, ["seen"], new Dictionary<string, int> { ["seen"] = 3 }).Likeness(items[1]));
        Assert.True(new GenreMix.Taste(items, ["seen"], NoRatings).Likeness(items[1]) > 0);
    }

    [Fact]
    public void A_high_rating_from_few_votes_does_not_beat_a_well_known_good_one() =>
        Assert.Equal(1, Share("known", "obscure", [Movie("obscure", "9.4", votes: "30"), Movie("known", "8.2")]));

    [Fact]
    public void A_movie_in_front_in_one_genre_is_held_back_in_the_next()
    {
        var items = Enumerable.Range(0, 40).Select(n => Movie($"tt{n}")).ToList();
        var mix = new GenreMix(new GenreMix.Taste(items, [], NoRatings), Today);
        var drama = mix.Order("Drama", items, i => i, 10).Take(10).ToList();
        var crime = mix.Order("Crime", items, i => i, 10).Take(10).ToList();
        Assert.True(drama.Intersect(crime).Count() <= 2);
    }

    [Fact]
    public void Titles_without_year_rating_or_votes_are_ordered_too() =>
        Assert.Equal("ok", Order([Movie("none", "N/A", "N/A", "N/A"), Movie("ok", votes: null)])[0]);
}
