using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ProjectManagement.Features.MediaLibrary.Data;
using ProjectManagement.Features.MediaLibrary.Domain;
using ProjectManagement.Features.MediaLibrary.Options;
using ProjectManagement.Features.MediaLibrary.Services;
using ProjectManagement.Services.SearchV2.Models;
using ProjectManagement.Utilities;

namespace ProjectManagement.Services.SearchV2.Query;

/// <summary>The words of one photo search, as to_tsquery texts.</summary>
/// <param name="Typed">The words as typed.</param>
/// <param name="Any">The words as typed, in another form ("sml" for "simulator"), or with the last word unfinished.</param>
/// <param name="Excluded">Words typed with a minus; empty when there are none.</param>
public sealed record SearchPhotoWords(string Typed, string Any, string Excluded);

/// <param name="AfterId">The last photo already shown: the page starts after it, wherever it now is.</param>
/// <param name="UpToId">The newest photo when the first page was shown; later ones would move the others.</param>
public sealed record SearchPhotoRequest(
    SearchPhotoWords Words,
    int Page,
    int PageSize,
    IReadOnlyList<int> ProjectIds,
    DateOnly? DateFrom,
    DateOnly? DateTo,
    long? AfterId = null,
    long? UpToId = null);

/// <summary>One matching photo, with what its addresses and labels are made from.</summary>
public sealed record SearchPhoto(int Rank, MediaLibraryQueryItem Item);

/// <param name="Total">Matching photos, up to the service's limit.</param>
/// <param name="Projects">Matching photos per project, for the project filter; the project filter itself is not applied to it.</param>
public sealed record SearchPhotoResult(
    int Total,
    IReadOnlyList<SearchPhoto> Photos,
    bool HasMore,
    IReadOnlyList<SearchFacetValue> Projects,
    long? UpToId = null);

public interface ISearchPhotoService
{
    /// <summary>
    /// The words to look for, or null when there is nothing to search. Await this before anything
    /// else uses the request's ApplicationDbContext: the short forms may be read through it.
    /// </summary>
    Task<SearchPhotoWords?> ReadWordsAsync(string? query, CancellationToken cancellationToken);

    /// <summary>
    /// The matching photos, or null when the photo library is off or cannot answer. It never
    /// throws for a database fault, so photos can never take the other results down, and it uses
    /// only MediaLibraryDbContext, so it can run beside the main search.
    /// </summary>
    Task<SearchPhotoResult?> FindAsync(SearchPhotoRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Photos for the Search page, read live from the photo library's catalogue rather than from the
/// Search V2 index: 30 pictures of one project must not become 30 entries among the records.
/// A photo is found by the name of the project, visit, activity or event it belongs to, its title
/// and captions, and the albums it is in. It is never found by who is in it: people come from
/// face review, which only Admin and HoD see. Which photos may be shown is the Photos page's own
/// rule (<see cref="IMediaAssetVisibilityPolicy"/>).
/// </summary>
public sealed class SearchPhotoService : ISearchPhotoService
{
    private const int MaximumPageSize = 60;
    private const int MaximumSeconds = 3;
    private const int MinimumUnfinishedWordCharacters = 3;

    private readonly MediaLibraryDbContext _media;
    private readonly IMediaAssetVisibilityPolicy _visibility;
    private readonly ISearchQueryNormalizer _normalizer;
    private readonly ISearchAliasProvider _aliases;
    private readonly MediaLibraryOptions _mediaOptions;
    private readonly SearchV2Options _options;
    private readonly ILogger<SearchPhotoService> _logger;

    public SearchPhotoService(
        MediaLibraryDbContext media,
        IMediaAssetVisibilityPolicy visibility,
        ISearchQueryNormalizer normalizer,
        ISearchAliasProvider aliases,
        IOptions<MediaLibraryOptions> mediaOptions,
        IOptions<SearchV2Options> options,
        ILogger<SearchPhotoService> logger)
    {
        _media = media ?? throw new ArgumentNullException(nameof(media));
        _visibility = visibility ?? throw new ArgumentNullException(nameof(visibility));
        _normalizer = normalizer ?? throw new ArgumentNullException(nameof(normalizer));
        _aliases = aliases ?? throw new ArgumentNullException(nameof(aliases));
        _mediaOptions = mediaOptions?.Value ?? throw new ArgumentNullException(nameof(mediaOptions));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The most matches read for one search; the chosen projects' photos are read first.</summary>
    internal int MaximumMatches { get; init; } = 10_000;

    public async Task<SearchPhotoWords?> ReadWordsAsync(string? query, CancellationToken cancellationToken)
    {
        if (!_mediaOptions.IsCatalogueEnabled) return null;

        var normalized = _normalizer.Normalize(query ?? string.Empty);
        if (normalized.Exact.Count(char.IsLetterOrDigit) < SearchGatewayResponse.MinimumQueryCharacters) return null;

        return BuildWords(normalized, await _aliases.GetActiveAsync(cancellationToken));
    }

    internal static SearchPhotoWords? BuildWords(NormalizedSearchQuery normalized, IReadOnlyList<SearchAliasRule> aliases)
    {
        // The same rules as the main search: letter and digit variants (T90 / T-90), short forms,
        // the last word as the start of a longer one unless it is itself a known term standing
        // alone, OR between words, and words in quotation marks together.
        var typed = Either(normalized.Choices.Select(choice => WithPhrase(choice, TypedWords(choice.Words))));
        if (typed.Length == 0) return null;

        return new SearchPhotoWords(
            typed,
            Either(normalized.Choices.Select(choice => WithPhrase(choice, Either(AnyForm(choice.Words))))),
            SearchQueryNormalizer.BuildExclusionTsQuery(normalized.Excluded));

        static string TypedWords(string choice) => Either(SearchQueryNormalizer.AlphanumericVariants(choice)
            .Prepend(choice)
            .Select(SearchQueryNormalizer.BuildTokenTsQuery));

        IEnumerable<string> AnyForm(string choice)
        {
            var expanded = SearchAliasQueryExpander.Expand(choice, aliases);
            var words = choice.Split(' ');
            var isFinished = words[^1].Length < MinimumUnfinishedWordCharacters || (expanded.EndsWithKnownTerm && words.Length == 1);
            return [TypedWords(choice), expanded.AliasTsQuery, isFinished ? string.Empty : SearchQueryNormalizer.BuildPrefixTsQuery(choice)];
        }

        // Each side of an OR keeps its own phrase with its own words.
        static string WithPhrase(SearchChoice choice, string words) =>
            choice.PhraseTsQuery.Length == 0 || words.Length == 0 ? words : $"({words}) & {choice.PhraseTsQuery}";

        static string Either(IEnumerable<string> queries) => string.Join(" | ", queries
            .Where(query => query.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Select(query => $"({query})"));
    }

    public async Task<SearchPhotoResult?> FindAsync(SearchPhotoRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            // Photos are an extra: they may not hold the page as long as the main search may.
            _media.Database.SetCommandTimeout(Math.Clamp(_options.QueryTimeoutSeconds, 1, MaximumSeconds));

            var photos = _visibility.Apply(_media.Assets.AsNoTracking()).Where(asset => asset.Kind == MediaAssetKind.Photo);
            if (request.DateFrom is { } from)
            {
                var start = IstMidnight(from);
                photos = photos.Where(asset => asset.MediaDateUtc >= start);
            }
            if (request.DateTo is { } to)
            {
                var end = IstMidnight(to.AddDays(1));
                photos = photos.Where(asset => asset.MediaDateUtc < end);
            }

            if (request.UpToId is { } newest) photos = photos.Where(asset => asset.Id <= newest);

            // Small rows for every match: the order, the count and the project filter are worked
            // out from them, then only the page shown is read in full.
            var matches = await MatchAsync(photos, request.Words, request.ProjectIds.ToArray(), cancellationToken);

            var projects = matches
                .Where(match => match.ProjectId.HasValue)
                .GroupBy(match => match.ProjectId!.Value)
                .Select(group => new SearchFacetValue(
                    group.Key.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    group.Count(),
                    group.First().Name))
                .OrderByDescending(facet => facet.Count)
                .ThenBy(facet => facet.Label, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var ordered = InDisplayOrder(request.ProjectIds.Count == 0
                ? matches
                : matches.Where(match => match.ProjectId is { } id && request.ProjectIds.Contains(id)));
            var pageSize = Math.Clamp(request.PageSize, 1, MaximumPageSize);
            // By place only when the last photo shown has gone meanwhile.
            var after = request.AfterId is { } shown ? ordered.FindIndex(match => match.Id == shown) : -1;
            var skip = after >= 0 ? after + 1 : (int)Math.Min((long)(Math.Max(1, request.Page) - 1) * pageSize, ordered.Count);
            var ids = ordered.Skip(skip).Take(pageSize).Select(match => match.Id).ToArray();
            var items = await LoadAsync(ids, cancellationToken);

            return new SearchPhotoResult(
                ordered.Count,
                ids.Select((id, index) => (Rank: skip + index + 1, Item: items.GetValueOrDefault(id)))
                    .Where(photo => photo.Item is not null)
                    .Select(photo => new SearchPhoto(photo.Rank, photo.Item!))
                    .ToArray(),
                skip + ids.Length < ordered.Count,
                projects,
                request.UpToId ?? (matches.Count == 0 ? null : matches.Max(match => match.Id)));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "Photos could not be searched; the other results are shown without them.");
            return null;
        }
    }

    private sealed record Match(long Id, string Record, string Name, int? ProjectId, bool IsCover, DateTimeOffset Date, bool AsTyped);

    /// <summary>
    /// One photo of each project, visit or event first, then a second of each, and so on, so that a
    /// project with many pictures does not fill the row. Within that: the words as typed before
    /// their other forms, then the newest.
    /// </summary>
    private static List<Match> InDisplayOrder(IEnumerable<Match> matches) => matches
        .GroupBy(match => match.Record, StringComparer.Ordinal)
        .SelectMany(record => record
            .OrderByDescending(match => match.AsTyped)
            .ThenByDescending(match => match.IsCover)
            .ThenByDescending(match => match.Date)
            .ThenBy(match => match.Id)
            .Select((match, turn) => (Match: match, Turn: turn)))
        .OrderBy(item => item.Turn)
        .ThenByDescending(item => item.Match.AsTyped)
        .ThenByDescending(item => item.Match.Date)
        .ThenBy(item => item.Match.Id)
        .Select(item => item.Match)
        .ToList();

    private async Task<List<Match>> MatchAsync(
        IQueryable<MediaAsset> photos, SearchPhotoWords words, int[] projectIds, CancellationToken cancellationToken)
    {
        // Names are written with hyphens and underscores as well as spaces ("T-90"). A project
        // photo's subtitle is always "Project media", which would match every one of them.
        var described = photos.Select(asset => new
        {
            Asset = asset,
            Text = (asset.ContextTitle + " "
                    + (asset.Origin == MediaAssetOrigin.ProjectPhoto ? "" : asset.ContextSubtitle) + " "
                    + asset.Title + " "
                    + (asset.Caption ?? "") + " "
                    + (asset.EditorialCaption ?? "")).Replace("-", " ").Replace("_", " ")
        });

        var (any, typed, excluded) = (words.Any, words.Typed, words.Excluded);
        if (excluded.Length > 0)
        {
            described = described.Where(photo =>
                !EF.Functions.ToTsVector("english", photo.Text).Matches(EF.Functions.ToTsQuery("english", excluded))
                && !photo.Asset.AlbumItems.Any(item => !item.MediaAlbum.IsArchived
                    && EF.Functions.ToTsVector("english", item.MediaAlbum.Name.Replace("-", " ").Replace("_", " ")).Matches(EF.Functions.ToTsQuery("english", excluded))));
        }

        var rows = await described
            .Where(photo =>
                EF.Functions.ToTsVector("english", photo.Text).Matches(EF.Functions.ToTsQuery("english", any))
                || photo.Asset.AlbumItems.Any(item => !item.MediaAlbum.IsArchived
                    && EF.Functions.ToTsVector("english", item.MediaAlbum.Name.Replace("-", " ").Replace("_", " ")).Matches(EF.Functions.ToTsQuery("english", any))))
            // Before the limit: a chosen project's older photos must not be cut off by newer ones elsewhere.
            .OrderByDescending(photo => photo.Asset.ProjectId != null && projectIds.Contains(photo.Asset.ProjectId.Value))
            .ThenByDescending(photo => photo.Asset.MediaDateUtc)
            .ThenBy(photo => photo.Asset.Id)
            .Take(MaximumMatches)
            .Select(photo => new
            {
                photo.Asset.Id,
                photo.Asset.CollectionKey,
                photo.Asset.ContextTitle,
                photo.Asset.ProjectId,
                photo.Asset.IsCover,
                photo.Asset.MediaDateUtc,
                AsTyped = EF.Functions.ToTsVector("english", photo.Text).Matches(EF.Functions.ToTsQuery("english", typed))
            })
            .ToListAsync(cancellationToken);
        return rows
            .Select(row => new Match(row.Id, row.CollectionKey, row.ContextTitle, row.ProjectId, row.IsCover, row.MediaDateUtc, row.AsTyped))
            .ToList();
    }

    private async Task<Dictionary<long, MediaLibraryQueryItem>> LoadAsync(long[] ids, CancellationToken cancellationToken)
    {
        if (ids.Length == 0) return new Dictionary<long, MediaLibraryQueryItem>();

        return await _visibility.Apply(_media.Assets.AsNoTracking())
            .Where(asset => ids.Contains(asset.Id))
            .Select(ToItem)
            .ToDictionaryAsync(item => item.Id, cancellationToken);
    }

    // People and albums stay empty: Search neither matches nor shows who is in a photo.
    private static readonly Expression<Func<MediaAsset, MediaLibraryQueryItem>> ToItem = asset => new MediaLibraryQueryItem(
        asset.Id,
        asset.SourceId,
        asset.Origin,
        asset.Kind,
        asset.Classification,
        asset.SourceEntityId,
        asset.ParentEntityId,
        asset.ContextKey,
        asset.CollectionKey,
        asset.ContextTitle,
        asset.ContextSubtitle,
        asset.SourceLabel,
        asset.Title,
        asset.Caption,
        asset.EditorialCaption,
        asset.EditorialConcurrencyToken,
        asset.OriginalFileName,
        asset.FileSizeBytes,
        asset.MediaDateUtc,
        asset.Width,
        asset.Height,
        asset.DurationSeconds,
        asset.IsCover,
        asset.SortOrder,
        asset.CacheVersion,
        asset.VersionToken,
        Array.Empty<MediaLibraryPersonSummary>(),
        0,
        Array.Empty<MediaLibraryAlbumSummary>());

    // Filter dates are days in India, as in the main search and as the page shows them.
    private static DateTimeOffset IstMidnight(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, TimeZoneHelper.GetIst().GetUtcOffset(local)).ToUniversalTime();
    }
}
