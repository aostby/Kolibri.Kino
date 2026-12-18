using Kolibri.Kino.Core;
using Kolibri.Kino.Core.Abstractions;
using Kolibri.Kino.Data.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kolibri.Kino.Data;

public static class DataServiceCollectionExtensions
{
    /// <summary>
    /// Registers storage, the image cache, file scanning, cleanup and the online services. API keys and the Plex
    /// token come from the user settings in the database, read on each use, so changes in Settings apply at once.
    /// </summary>
    public static IServiceCollection AddKinoData(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<KinoOptions>(configuration.GetSection(KinoOptions.SectionName));

        // One LiteDatabase per file per process; LiteDB is thread-safe within a single instance.
        services.AddSingleton<KinoDatabase>();
        services.AddSingleton<LiteDbImageStore>();

        // The library in MariaDB through KMDb while that answers (KMDb URL and Uranus token in Settings), else the LiteDB
        // file, which is kept up to date as the fallback. Settings and the log always stay in the files.
        services.AddSingleton<KmdbClient>();
        services.AddSingleton<KmdbConnection>();
        services.AddSingleton<IStorageStatus>(sp => sp.GetRequiredService<KmdbConnection>());
        services.AddSingleton<IImageStore, SwitchingImageStore>();
        services.AddSingleton<IArtProvider, KmdbArtProvider>();

        services.AddSingleton<ISettingsStore, LiteDbSettingsStore>();
        // Counts calls to OMDb, TMDb, SubDL and Plex; resolve it at startup (StartApiUsageCounting) so it listens from the first call.
        services.AddSingleton<IApiUsageRepository, LiteDbApiUsageRepository>();
        services.AddSingleton<IApiUsageTracker, ApiUsageTracker>();
        // Kino's own log (Logging:LogLevel decides the levels) in its own file next to the library, read in Help → Log.
        services.AddSingleton<LiteDbLogStore>();
        services.AddSingleton<ILogStore>(sp => sp.GetRequiredService<LiteDbLogStore>());
        services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider, LiteDbLoggerProvider>();
        services.AddSingleton<IMovieRepository, LiteDbMovieRepository>();
        services.AddSingleton<IFileItemRepository, LiteDbFileItemRepository>();
        services.AddSingleton<IWatchListRepository, LiteDbWatchListRepository>();
        services.AddSingleton<IWishlistRepository, LiteDbWishlistRepository>();
        services.AddSingleton<IRatingRepository, LiteDbRatingRepository>();
        services.AddSingleton<ITrendingCache, LiteDbTrendingCache>();
        services.AddSingleton<ITrendingSource, TmdbTrending>();
        services.AddSingleton<IDiscoverCache, LiteDbDiscoverCache>();
        services.AddSingleton<IDiscoverSource, TmdbDiscover>();
        services.AddSingleton<ISimilarCache, LiteDbSimilarCache>();
        services.AddSingleton<IMediaFileScanner, FileSystemMediaScanner>();
        services.AddSingleton<LiteDbFileDateStore>();
        services.AddSingleton<IFileDates, FileSystemFileDates>();
        services.AddSingleton<IMovieFileNameParser, MovieFileNameParser>();
        services.AddSingleton<IFolderCleaner, FileSystemFolderCleaner>();
        services.AddSingleton<IFolderRenamer, FileSystemFolderRenamer>();

        services.AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
        services.AddSingleton<IPosterProvider, CachedPosterProvider>();
        services.AddSingleton<IConnectionTester, ConnectionTester>();

        services.AddSingleton<IMovieInfoProvider, OmdbMovieInfoProvider>();
        services.AddSingleton<ISeriesRepository, LiteDbSeriesRepository>();
        services.AddSingleton<ISeriesInfoProvider, SeriesInfoProvider>();
        services.AddSingleton<IEpisodeFileFinder, EpisodeFileFinder>();
        services.AddSingleton<IImdbIdResolver, TmdbImdbIdResolver>();
        services.AddSingleton<ITmdbLinks, TmdbLinks>();
        services.AddSingleton<ISubtitleProvider, SubDlSubtitleProvider>();
        services.AddSingleton<ISubtitleFolder, FileSystemSubtitleFolder>();

        // Plex's movie sections can be large, so it gets its own client with a longer timeout.
        services.AddSingleton(sp => new PlexLibrary(new HttpClient { Timeout = TimeSpan.FromMinutes(2) }, sp.GetRequiredService<ISettingsStore>()));
        services.AddSingleton<IMediaServerLibrary>(sp => sp.GetRequiredService<PlexLibrary>());
        services.AddSingleton<IMediaServerPlaylists>(sp => sp.GetRequiredService<PlexLibrary>());
        services.AddSingleton<IMediaServerSeries>(sp => sp.GetRequiredService<PlexLibrary>());
        services.AddSingleton<IMediaServerSubtitles>(sp => sp.GetRequiredService<PlexLibrary>());
        // The Plex account's watchlist ("Huskeliste") on plex.tv, for importing it into the wishlist.
        services.AddSingleton<IPlexWatchlist, PlexWatchlist>();

        return services;
    }

    /// <summary>
    /// Sets up the library's storage: makes the KMDb connection (so the collections can use it) and checks KMDb every
    /// minute until <paramref name="stopping"/> is cancelled. WinForms calls it at start; the web app hosts it.
    /// </summary>
    public static Task RunKinoStorageAsync(this IServiceProvider services, CancellationToken stopping) =>
        services.GetRequiredService<KmdbConnection>().RunAsync(stopping);

    /// <summary>Starts counting calls to the online services (the tracker listens from when it is created).</summary>
    public static IServiceProvider StartApiUsageCounting(this IServiceProvider services)
    {
        services.GetRequiredService<IApiUsageTracker>();
        return services;
    }
}
