using System.Globalization;
using Kolibri.Kino.Controllers.Watchlists;
using OMDbApiNet.Model;

namespace Kolibri.Kino.Controllers.Library;

/// <summary>
/// The order of the Library's genre rows ("Mixed"): good movies you haven't seen, with some variation, instead of the
/// same best rated ones first every time. Each title gets points; the most comes first:
/// <list type="bullet">
/// <item>its IMDb rating, drawn towards the average when few have voted (a 9.4 from 30 votes isn't a 9.4);</item>
/// <item>up to <see cref="NewBonus"/> for a new one, less for each year back;</item>
/// <item>up to <see cref="LikeBonus"/> for the director and actors of what you've seen (see <see cref="Taste"/>);</item>
/// <item>up to <see cref="DailyBonus"/> by chance, a new draw each day and in each genre, the same all day;</item>
/// <item>minus <see cref="SeenPenalty"/> when you've seen it, so it's held back but not gone;</item>
/// <item>minus <see cref="ShownPenalty"/> for each earlier row that has it in front, so the rows aren't all alike.</item>
/// </list>
/// </summary>
public sealed class GenreMix(GenreMix.Taste taste, DateTime today)
{
    public const double NewBonus = 1.0;
    public const double LikeBonus = 1.0;
    public const double DailyBonus = 1.5;
    public const double SeenPenalty = 3.0;
    public const double ShownPenalty = 1.0;

    /// <summary>No bonus for being new from this many years back.</summary>
    private const int NewYears = 25;

    /// <summary>Where a rating with few votes is drawn to, and how many votes weigh as much as that.</summary>
    private const double AverageRating = 6.0;
    private const double AverageVotes = 1000;

    /// <summary>What a title without a rating counts as: behind most, but not hidden.</summary>
    private const double Unrated = 4.5;

    private readonly Dictionary<string, int> _shown = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What you've seen, and how much you've seen of each director and actor. Titles you rated count as seen; the people
    /// in those you rated <see cref="LikedRating"/> or more count double, those below <see cref="DislikedRating"/> not at all.
    /// </summary>
    public sealed class Taste
    {
        public const int LikedRating = 7;
        public const int DislikedRating = 5;

        private readonly HashSet<string> _seen;
        private readonly Dictionary<string, int> _directors = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _actors = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="library">The titles to learn directors and actors from.</param>
        /// <param name="watched">Watched on Plex or a watchlist, by IMDb id.</param>
        /// <param name="ratings">Your ratings (1–10), by IMDb id.</param>
        public Taste(IEnumerable<Item> library, IEnumerable<string> watched, IReadOnlyDictionary<string, int> ratings)
        {
            _seen = new HashSet<string>(watched, StringComparer.OrdinalIgnoreCase);
            _seen.UnionWith(ratings.Keys);
            foreach (var item in library.Where(i => IsSeen(i.ImdbId)).DistinctBy(i => i.ImdbId, StringComparer.OrdinalIgnoreCase))
            {
                var weight = !ratings.TryGetValue(item.ImdbId, out var mine) ? 1
                    : mine >= LikedRating ? 2
                    : mine >= DislikedRating ? 1 : 0;
                if (weight == 0) continue;
                foreach (var name in Names(item.Director)) _directors[name] = _directors.GetValueOrDefault(name) + weight;
                foreach (var name in Names(item.Actors)) _actors[name] = _actors.GetValueOrDefault(name) + weight;
            }
        }

        public bool IsSeen(string? imdbId) => imdbId is not null && _seen.Contains(imdbId);

        /// <summary>0 (nobody you know) to 1: a director counts more than an actor, and one seen once only a little.</summary>
        public double Likeness(Item item)
        {
            var director = Names(item.Director).Select(n => _directors.GetValueOrDefault(n)).DefaultIfEmpty().Max();
            var actors = Names(item.Actors).Select(n => _actors.GetValueOrDefault(n)).Sum(n => Math.Min(n, 4));
            return Math.Min(1, Math.Min(director, 3) * 0.2 + Math.Min(actors, 8) * 0.075);
        }

        private static IEnumerable<string> Names(string? list) =>
            (list ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(n => n != "N/A")
                .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <paramref name="hits"/> in the mixed order for <paramref name="genre"/>. The first <paramref name="front"/> are
    /// remembered as shown, so the next genres ordered by this <see cref="GenreMix"/> put others first.
    /// </summary>
    public List<T> Order<T>(string genre, IEnumerable<T> hits, Func<T, Item> item, int front)
    {
        var ordered = hits
            .Select(h => (Hit: h, Item: item(h)))
            .OrderByDescending(x => Points(x.Item, genre) - ShownPenalty * _shown.GetValueOrDefault(x.Item.ImdbId ?? string.Empty))
            .ToList();
        foreach (var id in ordered.Take(front).Select(x => x.Item.ImdbId).OfType<string>())
            _shown[id] = _shown.GetValueOrDefault(id) + 1;
        return ordered.Select(x => x.Hit).ToList();
    }

    private double Points(Item item, string genre)
    {
        var points = RatingOf(item);
        if (LibraryFilter.YearOf(item) is { } year)
            points += NewBonus * (1 - Math.Clamp(today.Year - year, 0, NewYears) / (double)NewYears);
        points += LikeBonus * taste.Likeness(item);
        points += DailyBonus * Draw($"{today:yyyyMMdd}|{genre.ToUpperInvariant()}|{item.ImdbId}");
        if (taste.IsSeen(item.ImdbId)) points -= SeenPenalty;
        return points;
    }

    private static double RatingOf(Item item)
    {
        var rating = WatchlistController.Rating(item.ImdbRating);
        if (rating < 0) return Unrated;
        // No vote count known: the rating as it is.
        if (!double.TryParse(item.ImdbVotes, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var votes)) return rating;
        return (rating * votes + AverageRating * AverageVotes) / (votes + AverageVotes);
    }

    /// <summary>0 to 1, always the same for the same text (string.GetHashCode differs each time the app starts): FNV-1a, then mixed.</summary>
    private static double Draw(string text)
    {
        var hash = 14695981039346656037UL;
        foreach (var c in text) hash = (hash ^ c) * 1099511628211UL;
        hash = (hash ^ (hash >> 33)) * 0xff51afd7ed558ccdUL;
        hash ^= hash >> 33;
        return (hash >> 11) / (double)(1UL << 53);
    }
}
