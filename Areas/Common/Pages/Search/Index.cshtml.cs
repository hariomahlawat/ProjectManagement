using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Hosting;
using ProjectManagement.Features.MediaLibrary.Services;
using ProjectManagement.Services.SearchV2.Models;
using ProjectManagement.Services.SearchV2.Query;

namespace ProjectManagement.Areas.Common.Pages.Search;

[Authorize]
public sealed class IndexModel : PageModel
{
    /// <summary>The tab of photos. Unlike the others it is not a category of the search index.</summary>
    public const string PhotosCategory = "Photos";

    private const int PhotoPageSize = 40;
    // As many as the row can show on the widest screen (search.css shows the ones that fit).
    private const int PhotoRowSize = 8;

    /// <summary>A common surname can be tagged for many people; the rest are on the Photos page.</summary>
    private const int TaggedPeopleShown = 5;

    private readonly ISearchGateway _search;
    private readonly IWebHostEnvironment _environment;
    private readonly IAuthorizationService _authorization;
    private readonly ApplicationDbContext _db;
    private readonly ISearchPhotoService _photos;

    public IndexModel(
        ISearchGateway search,
        IWebHostEnvironment environment,
        IAuthorizationService authorization,
        ApplicationDbContext db,
        ISearchPhotoService photos)
    {
        _photos = photos ?? throw new ArgumentNullException(nameof(photos));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _search = search ?? throw new ArgumentNullException(nameof(search));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
    }

    public bool ShowEngineDiagnostics => _environment.IsDevelopment();

    // Query latency is an operator detail: shown to those who can open Search diagnostics.
    public bool ShowLatency { get; private set; }

    // Names for the project filters in the URL, so the active-filter chips can name a project
    // even when it is not among the returned facets (for example when nothing matches).
    public IReadOnlyDictionary<int, string> SelectedProjectNames { get; private set; } = new Dictionary<int, string>();

    [BindProperty(SupportsGet = true)]
    public string? Q { get; set; }

    [BindProperty(SupportsGet = true)]
    public string[]? Category { get; set; }

    [BindProperty(SupportsGet = true)]
    public string[]? Source { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Cursor { get; set; }

    [BindProperty(SupportsGet = true)]
    public int[]? Project { get; set; }

    [BindProperty(SupportsGet = true)]
    public string[]? Status { get; set; }

    [BindProperty(SupportsGet = true)]
    public string[]? FileType { get; set; }

    [BindProperty(SupportsGet = true)]
    public string[]? Stage { get; set; }

    [BindProperty(SupportsGet = true)]
    public DateOnly? DateFrom { get; set; }

    [BindProperty(SupportsGet = true)]
    public DateOnly? DateTo { get; set; }

    /// <summary>Which page of the Photos tab.</summary>
    [BindProperty(SupportsGet = true)]
    public int PhotoPage { get; set; } = 1;

    /// <summary>Show more photos: the last photo shown, and the newest when the first page was.</summary>
    [BindProperty(SupportsGet = true)]
    public long? PhotoAfter { get; set; }

    [BindProperty(SupportsGet = true)]
    public long? PhotoUpTo { get; set; }

    /// <summary>
    /// The photos to show: a page of them on the Photos tab, a row on the first page of All.
    /// Empty on the other tabs, which only show <see cref="PhotoTotal"/>.
    /// </summary>
    public IReadOnlyList<SearchPhotoTile> Photos { get; private set; } = Array.Empty<SearchPhotoTile>();

    /// <summary>Matching photos, or null when photos were not or could not be searched.</summary>
    public int? PhotoTotal { get; private set; }

    /// <summary>All matched photos and no records, so the page counts the photos, not "0 results".</summary>
    public bool OnlyPhotosMatch => !IsPhotosTab && Photos.Count > 0 && Search.FilteredHits == 0 && Search.Results.Count == 0;

    public bool HasMorePhotos { get; private set; }

    /// <summary>People with the searched-for name who are tagged in the photos; each has a link to all of theirs.</summary>
    public IReadOnlyList<MediaLibraryPersonSummary> TaggedPeople { get; private set; } = Array.Empty<MediaLibraryPersonSummary>();

    /// <summary>All would show a row of photos, but they could not be searched: the page says so.</summary>
    public bool PhotosFailed { get; private set; }

    /// <summary>The Photos tab was opened (an old link), but the photo library is switched off.</summary>
    public bool PhotosOff { get; private set; }

    public bool IsPhotosTab => string.Equals(
        Category?.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)),
        PhotosCategory,
        StringComparison.OrdinalIgnoreCase);

    public SearchGatewayResponse Search { get; private set; } = SearchGatewayResponse.Empty(string.Empty);

    /// <summary>
    /// Cover thumbnail of each project result on this page, by project id: the same small
    /// cover the dashboard shows. Looked up per page, not stored in the index, so a new cover
    /// shows at once. Projects without a cover have no entry and their card stays text-only.
    /// </summary>
    public IReadOnlyDictionary<int, string> ProjectCovers { get; private set; } = new Dictionary<int, string>();

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Q)) return;

        NormalizeDateRange();
        // The photo library has its own database context, so both searches run together. The words
        // are read first because the short forms may come from the context the main search uses.
        var words = HasRecordOnlyFilters() ? null : await _photos.ReadWordsAsync(Q, cancellationToken);
        var photoSearch = words is null
            ? Task.FromResult<SearchPhotoResult?>(null)
            : _photos.FindAsync(BuildPhotoRequest(words), cancellationToken);
        try
        {
            Search = await _search.SearchAsync(
                BuildSearchRequest(includeDetailedFacets: HasAdvancedFilters() && !IsPhotosTab, facetsOnly: false) with
                {
                    OtherMatches = async () => (await photoSearch)?.Total ?? 0
                },
                User,
                cancellationToken);
        }
        finally
        {
            // Never left running once the request ends and its context is disposed.
            await ((Task)photoSearch).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        ShowPhotos(await photoSearch, asked: words is not null);
        ShowLatency = ShowEngineDiagnostics
            || (await _authorization.AuthorizeAsync(User, AdminPolicies.SecurityView)).Succeeded;
        SelectedProjectNames = await LoadSelectedProjectNamesAsync(cancellationToken);
        Search = Search with { Facets = WithAppliedFilters(Search.Facets) };
        ProjectCovers = await LoadProjectCoversAsync(cancellationToken);
    }

    private SearchPhotoRequest BuildPhotoRequest(SearchPhotoWords words) => new(
        words,
        IsPhotosTab ? PhotoPage : 1,
        IsPhotosTab ? PhotoPageSize : PhotoRowSize,
        Project?.Where(value => value > 0).Distinct().ToArray() ?? Array.Empty<int>(),
        DateFrom,
        DateTo,
        IsPhotosTab ? PhotoAfter : null,
        IsPhotosTab ? PhotoUpTo : null);

    private void ShowPhotos(SearchPhotoResult? found, bool asked)
    {
        PhotoTotal = found?.Total;
        var isFirstPageOfAll = string.IsNullOrWhiteSpace(Cursor)
            && !(Category?.Any(value => !string.IsNullOrWhiteSpace(value)) ?? false);
        PhotosFailed = asked && found is null && isFirstPageOfAll;
        if (found is not null && (IsPhotosTab || isFirstPageOfAll))
        {
            Photos = found.Photos.Select(photo => SearchPhotoTile.From(photo, Url)).ToArray();
            TaggedPeople = found.People.Take(TaggedPeopleShown).ToArray();
        }

        if (!IsPhotosTab) return;

        // On this tab the photos are the results; the main search only fills the other tabs' counts.
        // It is available when photos are, even if the main search is not.
        HasMorePhotos = found?.HasMore ?? false;
        PhotoAfter = found is { Photos.Count: > 0 } ? found.Photos[^1].Item.Id : null;
        PhotoUpTo = found?.UpToId;
        PhotosOff = !asked && !Search.IsTooShort && !HasRecordOnlyFilters();
        Search = Search with
        {
            Results = Array.Empty<SearchResult>(),
            FilteredHits = found?.Total ?? 0,
            NextCursor = null,
            IsUnavailable = asked && found is null,
            Facets = SearchFacets.Empty with
            {
                Categories = Search.Facets.Categories,
                Projects = found?.Projects ?? Array.Empty<SearchFacetValue>(),
                DetailedLoaded = true
            }
        };
    }

    /// <summary>
    /// The filter panel's values, with every applied one among them. An applied filter that no
    /// longer matches anything has no count of its own; left out, it had no tick box, so the
    /// next Apply silently removed it. They come first, at 0, where the reader can untick them.
    /// </summary>
    private SearchFacets WithAppliedFilters(SearchFacets facets)
    {
        if (!facets.DetailedLoaded) return facets;

        return facets with
        {
            Sources = With(facets.Sources, Source),
            Projects = With(
                facets.Projects,
                Project?.Where(id => id > 0).Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                value => SelectedProjectNames.TryGetValue(int.Parse(value, System.Globalization.CultureInfo.InvariantCulture), out var name) ? name : $"Project {value}"),
            Statuses = With(facets.Statuses, Status),
            FileTypes = With(facets.FileTypes, FileType),
            Stages = With(facets.Stages, Stage)
        };

        static IReadOnlyList<SearchFacetValue> With(
            IReadOnlyList<SearchFacetValue> found, IEnumerable<string>? applied, Func<string, string>? label = null)
        {
            var missing = (applied ?? Array.Empty<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(value => !found.Any(facet => string.Equals(facet.Value, value, StringComparison.OrdinalIgnoreCase)))
                .Select(value => new SearchFacetValue(value, 0, label?.Invoke(value)))
                .ToArray();
            return missing.Length == 0 ? found : missing.Concat(found).ToArray();
        }
    }

    /// <summary>Filters a photo has no value for (source, status, file type, stage): none can match.</summary>
    private bool HasRecordOnlyFilters() =>
        new[] { Source, Status, FileType, Stage }.Any(values => values?.Any(value => !string.IsNullOrWhiteSpace(value)) ?? false);

    private async Task<IReadOnlyDictionary<int, string>> LoadProjectCoversAsync(CancellationToken cancellationToken)
    {
        var ids = Search.Results
            .Where(hit => string.Equals(hit.EntityType, "Project", StringComparison.Ordinal))
            .Select(hit => int.TryParse(hit.EntityKey, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(id => id > 0)
            .Distinct()
            .ToArray();
        if (ids.Length == 0) return new Dictionary<int, string>();

        // Project photos are open to every signed-in user (/Projects/Photos/View is [Authorize]),
        // like the project names above.
        var covers = await _db.Projects
            .AsNoTracking()
            .Where(project => ids.Contains(project.Id) && !project.IsDeleted && project.CoverPhotoId != null)
            .Select(project => new { project.Id, PhotoId = project.CoverPhotoId!.Value, project.CoverPhotoVersion })
            .ToListAsync(cancellationToken);

        var urls = new Dictionary<int, string>();
        foreach (var cover in covers)
        {
            var url = Url.Page("/Projects/Photos/View", new { area = "", id = cover.Id, photoId = cover.PhotoId, size = "xs", v = cover.CoverPhotoVersion });
            if (!string.IsNullOrEmpty(url)) urls[cover.Id] = url;
        }
        return urls;
    }

    public async Task<IActionResult> OnGetFacetsAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Q))
        {
            return new JsonResult(new { ok = false, detailedLoaded = false });
        }

        NormalizeDateRange();
        var response = await _search.SearchAsync(
            BuildSearchRequest(includeDetailedFacets: true, facetsOnly: true),
            User,
            cancellationToken);

        if (!response.UsedSearchV2 || !response.Facets.DetailedLoaded)
        {
            return new JsonResult(new { ok = false, detailedLoaded = false });
        }

        SelectedProjectNames = await LoadSelectedProjectNamesAsync(cancellationToken);
        var filters = WithAppliedFilters(response.Facets);
        static object Values(IReadOnlyList<SearchFacetValue> facets) => facets.Select(facet => new
        {
            facet.Value,
            facet.Count,
            facet.Label
        }).ToArray();

        return new JsonResult(new
        {
            ok = true,
            detailedLoaded = true,
            sources = Values(filters.Sources),
            projects = Values(filters.Projects),
            statuses = Values(filters.Statuses),
            fileTypes = Values(filters.FileTypes),
            stages = Values(filters.Stages)
        });
    }

    public async Task<IActionResult> OnGetSuggestionsAsync(string? q, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2)
        {
            return new JsonResult(Array.Empty<object>());
        }

        var suggestions = await _search.SuggestAsync(q, User, 6, cancellationToken);
        return new JsonResult(suggestions.Select(suggestion => new
        {
            suggestion.Title,
            suggestion.Subtitle,
            suggestion.Url,
            suggestion.SourceModule,
            suggestion.Category,
            suggestion.Identifier
        }));
    }

    public async Task<IActionResult> OnPostClickAsync(
        string? query,
        string? entityType,
        string? entityKey,
        int rank,
        string? sourceModule,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query)
            || string.IsNullOrWhiteSpace(entityType)
            || string.IsNullOrWhiteSpace(entityKey)
            || string.IsNullOrWhiteSpace(sourceModule)
            || rank <= 0)
        {
            return new JsonResult(new { ok = false }) { StatusCode = StatusCodes.Status400BadRequest };
        }

        // Click rows are telemetry: past the per-user limit they are dropped quietly, so a
        // script cannot fill the table.
        if (SearchClickThrottle.TryTake(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous", DateTimeOffset.UtcNow))
        {
            await _search.LogClickAsync(query, entityType, entityKey, rank, sourceModule, cancellationToken);
        }

        return new JsonResult(new { ok = true });
    }

    private SearchRequest BuildSearchRequest(bool includeDetailedFacets, bool facetsOnly) => new(
        Query: Q ?? string.Empty,
        // One tab at a time: the page shows the first category as the selected tab, so only
        // that one filters (a hand-edited URL with two must not filter on a tab not shown).
        // Photos is not a category of the index: its search only fills the other tabs' counts.
        Categories: IsPhotosTab ? null : Category?.Where(value => !string.IsNullOrWhiteSpace(value)).Take(1).ToArray(),
        Sources: Source?.Where(value => !string.IsNullOrWhiteSpace(value)).ToArray(),
        Cursor: facetsOnly || IsPhotosTab ? null : Cursor,
        PageSize: facetsOnly || IsPhotosTab ? 5 : null,
        ProjectIds: Project?.Where(value => value > 0).Distinct().ToArray(),
        Statuses: Status?.Where(value => !string.IsNullOrWhiteSpace(value)).ToArray(),
        FileTypes: FileType?.Where(value => !string.IsNullOrWhiteSpace(value)).ToArray(),
        Stages: Stage?.Where(value => !string.IsNullOrWhiteSpace(value)).ToArray(),
        DateFrom: DateFrom,
        DateTo: DateTo,
        IncludeDetailedFacets: includeDetailedFacets,
        FacetsOnly: facetsOnly);

    /// <summary>
    /// The parent project a non-project result belongs to, read from the indexed match fields
    /// (stored as "Name · Case"). Null for projects themselves and for Legacy results.
    /// </summary>
    public static string? ProjectNameFor(SearchResult hit)
    {
        if (string.Equals(hit.EntityType, "Project", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(hit.MetadataJson))
        {
            return null;
        }

        try
        {
            using var metadata = JsonDocument.Parse(hit.MetadataJson);
            if (metadata.RootElement.ValueKind == JsonValueKind.Object
                && metadata.RootElement.TryGetProperty("matchFields", out var fields)
                && fields.ValueKind == JsonValueKind.Object
                && fields.TryGetProperty("Project", out var project)
                && project.ValueKind == JsonValueKind.String)
            {
                var name = project.GetString()?.Split(" · ", 2)[0].Trim();
                return string.IsNullOrWhiteSpace(name) ? null : name;
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private async Task<IReadOnlyDictionary<int, string>> LoadSelectedProjectNamesAsync(CancellationToken cancellationToken)
    {
        var ids = Project?.Where(value => value > 0).Distinct().Take(50).ToArray() ?? Array.Empty<int>();
        if (ids.Length == 0)
        {
            return new Dictionary<int, string>();
        }

        // Project names are visible to every signed-in user (Projects pages are [Authorize] only).
        return await _db.Projects
            .AsNoTracking()
            .Where(project => ids.Contains(project.Id) && !project.IsDeleted)
            .ToDictionaryAsync(project => project.Id, project => project.Name, cancellationToken);
    }

    public bool HasAdvancedFilters() =>
        (Source?.Any(value => !string.IsNullOrWhiteSpace(value)) ?? false)
        || (Project?.Any(value => value > 0) ?? false)
        || (Status?.Any(value => !string.IsNullOrWhiteSpace(value)) ?? false)
        || (FileType?.Any(value => !string.IsNullOrWhiteSpace(value)) ?? false)
        || (Stage?.Any(value => !string.IsNullOrWhiteSpace(value)) ?? false)
        || DateFrom.HasValue
        || DateTo.HasValue;

    private void NormalizeDateRange()
    {
        if (DateFrom.HasValue && DateTo.HasValue && DateFrom.Value > DateTo.Value)
        {
            (DateFrom, DateTo) = (DateTo, DateFrom);
        }
    }
}

/// <summary>At most <see cref="PerMinute"/> logged result clicks per user per minute, in this process.</summary>
internal static class SearchClickThrottle
{
    internal const int PerMinute = 60;
    private static readonly ConcurrentDictionary<string, (long Minute, int Count)> Counts = new(StringComparer.Ordinal);

    public static bool TryTake(string user, DateTimeOffset now)
    {
        var minute = now.ToUnixTimeSeconds() / 60;
        var entry = Counts.AddOrUpdate(
            user,
            _ => (minute, 1),
            (_, current) => current.Minute == minute ? (minute, current.Count + 1) : (minute, 1));
        if (Counts.Count > 10_000)
        {
            foreach (var stale in Counts.Where(pair => pair.Value.Minute < minute).Select(pair => pair.Key).ToArray())
            {
                Counts.TryRemove(stale, out _);
            }
        }

        return entry.Count <= PerMinute;
    }
}
