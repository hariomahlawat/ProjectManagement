using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ProjectManagement.Features.MediaLibrary.Data;
using ProjectManagement.Features.MediaLibrary.Domain;
using ProjectManagement.Contracts.Activities;
using ProjectManagement.Infrastructure;
using ProjectManagement.Infrastructure.Ui;
using ProjectManagement.Models;
using ProjectManagement.Services.Activities;
using ProjectManagement.Services.Storage;
using ProjectManagement.ViewModels.Activities;

namespace ProjectManagement.Pages.Activities;

[Authorize]
public sealed class IndexModel : PageModel
{
    private static readonly IReadOnlyList<int> AllowedPageSizes = new[] { 10, 25, 50, 100 };

    private readonly IActivityService _activityService;
    private readonly IActivityTypeService _activityTypeService;
    private readonly IActivityExportService _activityExportService;
    private readonly IActivityDeleteRequestService _deleteRequestService;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IProtectedFileUrlBuilder _fileUrlBuilder;
    private readonly MediaLibraryDbContext? _mediaLibraryDb;

    public IndexModel(IActivityService activityService,
                      IActivityTypeService activityTypeService,
                      IActivityExportService activityExportService,
                      IActivityDeleteRequestService deleteRequestService,
                      UserManager<ApplicationUser> userManager,
                      IProtectedFileUrlBuilder? fileUrlBuilder = null,
                      MediaLibraryDbContext? mediaLibraryDb = null)
    {
        _activityService = activityService;
        _activityTypeService = activityTypeService;
        _activityExportService = activityExportService;
        _deleteRequestService = deleteRequestService;
        _userManager = userManager;
        _fileUrlBuilder = fileUrlBuilder ?? new ActivityIndexFallbackUrlBuilder();
        _mediaLibraryDb = mediaLibraryDb;
    }

    // Sent as "PageNumber", as on Visits. Under its own name the value never arrived: "page" is
    // the route value that names the Razor page itself, so links dropped it and it never bound.
    [BindProperty(SupportsGet = true, Name = PageNumberKey)]
    public new int Page { get; set; } = 1;

    public const string PageNumberKey = "PageNumber";

    private const int MaxPageNumber = 1_000_000;

    [BindProperty(SupportsGet = true)]
    public int PageSize { get; set; } = 25;

    [BindProperty(SupportsGet = true)]
    public ActivityListSort SortBy { get; set; } = ActivityListSort.ScheduledStart;

    [BindProperty(SupportsGet = true)]
    public string? SortDir { get; set; } = "desc";

    [BindProperty(SupportsGet = true)]
    public DateOnly? FromDate { get; set; }

    [BindProperty(SupportsGet = true)]
    public DateOnly? ToDate { get; set; }

    // Only activities that have occurred by now; set by the Command desk's activities drill-down
    // so an activity scheduled later today is left out, as the desk leaves it out of its count.
    [BindProperty(SupportsGet = true)]
    public bool UpToNow { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? ActivityTypeId { get; set; }

    [BindProperty(SupportsGet = true)]
    public ActivityAttachmentTypeFilter AttachmentType { get; set; } = ActivityAttachmentTypeFilter.Any;

    [BindProperty(SupportsGet = true)]
    public ActivityMediaFilter MediaFilter { get; set; } = ActivityMediaFilter.Any;

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public string View { get; set; } = "cards";

    public ActivityListViewModel? ViewModel { get; private set; }

    public IReadOnlyList<SelectListItem> ActivityTypeOptions { get; private set; } = Array.Empty<SelectListItem>();

    // SECTION: Legacy query parameter retained only to ignore stale URLs; new UI uses MediaFilter.

    public IReadOnlyList<SelectListItem> PageSizeOptions { get; private set; } = Array.Empty<SelectListItem>();

    public bool CanCreateActivities { get; private set; }

    public bool CanExportActivities { get; private set; }

    public bool IsDeleteApprover { get; private set; }

    public bool IsSortDescending => string.IsNullOrWhiteSpace(SortDir) || !string.Equals(SortDir, "asc", StringComparison.OrdinalIgnoreCase);

    public string SortDirection => IsSortDescending ? "desc" : "asc";

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        PageSize = NormalizePageSize(PageSize);
        // A page number is typed into the address by anyone: keep it where the row offset cannot
        // overflow.
        Page = Math.Clamp(Page, 1, MaxPageNumber);

        // SECTION: User-facing index media filter request
        var request = new ActivityListRequest(Page,
            PageSize,
            SortBy,
            IsSortDescending,
            FromDate,
            ToDate,
            ActivityTypeId,
            CreatedByUserId: null,
            AttachmentType: ActivityAttachmentTypeFilter.Any,
            Search: Search,
            MediaFilter: MediaFilter,
            OccurredByUtc: UpToNow ? DateTimeOffset.UtcNow : null);

        var result = await _activityService.ListAsync(request, cancellationToken);

        // A page past the end (an old link, or Back after the list grew shorter) would show an
        // empty list under a count that says otherwise: open the last page that exists instead.
        if (result.Items.Count == 0 && result.TotalCount > 0 && Page > 1)
        {
            var lastPage = Math.Max(1, (int)Math.Ceiling(result.TotalCount / (double)Math.Max(PageSize, 1)));
            if (Page > lastPage)
            {
                return RedirectToPage("./Index", new RouteValueDictionary(BuildRoute(page: lastPage)));
            }
        }

        var summaryResult = await _activityService.GetReviewSummaryAsync(request, cancellationToken);

        var currentUserId = _userManager.GetUserId(User) ?? string.Empty;
        IsDeleteApprover = ActivityAuthorizationPolicy.IsDeleteApprover(User);

        var photoAttachmentIds = result.Items
            .SelectMany(item => item.MediaPreviews)
            .Where(media => string.Equals(media.MediaKind, "Photo", StringComparison.OrdinalIgnoreCase))
            .Select(media => media.AttachmentId)
            .Distinct()
            .ToArray();
        var photoAssetMap = await LoadPhotoAssetMapAsync(photoAttachmentIds, cancellationToken);

        var rows = result.Items.Select(item =>
        {
            var displayName = string.IsNullOrWhiteSpace(item.CreatedByDisplayName)
                ? (string.IsNullOrWhiteSpace(item.CreatedByEmail) ? item.CreatedByUserId : item.CreatedByEmail)
                : item.CreatedByDisplayName;

            var canManage = ActivityAuthorizationPolicy.CanManage(item.CreatedByUserId, User, currentUserId);
            var canRequestDelete = ActivityAuthorizationPolicy.CanRequestDelete(User);

            return new ActivityListRowViewModel(
                item.Id,
                item.Title,
                item.ActivityTypeName,
                item.Location,
                item.RemarksPreview,
                item.ScheduledStartUtc,
                item.ScheduledEndUtc,
                item.CreatedAtUtc,
                displayName,
                item.CreatedByEmail,
                item.AttachmentCount,
                item.PdfAttachmentCount,
                item.DocumentAttachmentCount,
                item.PhotoAttachmentCount,
                item.VideoAttachmentCount,
                item.MediaPreviews.Select(media => new ActivityMediaPreviewViewModel(
                    media.AttachmentId,
                    media.FileName,
                    media.ContentType,
                    media.MediaKind,
                    string.Equals(media.MediaKind, "Photo", StringComparison.OrdinalIgnoreCase)
                        ? BuildPhotoThumbnailUrl(media, photoAssetMap)
                        : null,
                    _fileUrlBuilder.CreateDownloadUrl(media.StorageKey, media.FileName, media.ContentType),
                    media.SizeBytes)).ToList(),
                item.HasPendingDelete,
                canManage,
                canRequestDelete);
        }).ToList();

        var totalPages = result.PageSize <= 0
            ? (result.TotalCount > 0 ? 1 : 0)
            : (int)Math.Ceiling(result.TotalCount / (double)Math.Max(result.PageSize, 1));

        var normalizedView = string.Equals(View, "table", StringComparison.OrdinalIgnoreCase) ? "table" : "cards";
        View = normalizedView;
        var groups = rows
            .GroupBy(row =>
            {
                // SECTION: Card month groups use the same IST boundary as displayed card dates
                var groupDate = IstClock.ToIst(row.ScheduledStartUtc ?? row.CreatedAtUtc);
                return new { Year = (int?)groupDate.Year, Month = (int?)groupDate.Month, FallbackYear = groupDate.Year, FallbackMonth = groupDate.Month };
            })
            .Select(group => new
            {
                Year = group.Key.Year ?? group.Key.FallbackYear,
                Month = group.Key.Month ?? group.Key.FallbackMonth,
                Items = group.ToList()
            })
            .OrderByDescending(group => group.Year)
            .ThenByDescending(group => group.Month)
            .Select(group => new ActivityMonthGroupViewModel(
                new DateTime(group.Year, group.Month, 1).ToString("MMM yyyy", CultureInfo.CurrentCulture),
                group.Items))
            .ToList();

        // SECTION: Full-result review summary
        var summary = new ActivityReviewSummaryViewModel(
            summaryResult.All,
            summaryResult.WithMedia,
            summaryResult.Photos,
            summaryResult.Documents,
            summaryResult.Videos);

        ViewModel = new ActivityListViewModel(rows,
            result.Page,
            result.PageSize,
            result.TotalCount,
            totalPages,
            result.Sort,
            result.SortDescending,
            ActivityAttachmentTypeFilter.Any,
            FromDate,
            ToDate,
            ActivityTypeId,
            normalizedView,
            Search,
            MediaFilter,
            summary,
            groups);

        await BuildFilterOptionsAsync(cancellationToken);

        CanCreateActivities = ActivityAuthorizationPolicy.CanCreate(User);
        CanExportActivities = result.TotalCount > 0;

        return Page();
    }

    public async Task<IActionResult> OnPostRequestDeleteAsync(int id, CancellationToken cancellationToken, bool fromActivity = false)
    {
        if (id <= 0)
        {
            TempData.ToastError("The selected activity could not be found.");
            return Redirect(BuildIndexRedirectUrl());
        }

        try
        {
            await _deleteRequestService.RequestAsync(id, reason: null, cancellationToken);
            TempData["ToastMessage"] = "Delete request submitted for approval.";
        }
        catch (ActivityAuthorizationException)
        {
            TempData.ToastError("You are not authorised to request deletion for this activity.");
        }
        catch (ActivityValidationException ex)
        {
            var error = ex.Errors.SelectMany(pair => pair.Value).FirstOrDefault();
            TempData.ToastError(error ?? "The delete request could not be submitted.");
        }
        catch (InvalidOperationException)
        {
            TempData.ToastError("A delete request is already pending for this activity.");
        }
        catch (KeyNotFoundException)
        {
            // Gone meanwhile: its own page would be "not found", so the message is shown on the list.
            TempData.ToastError("The selected activity could not be found.");
            return Redirect(BuildIndexRedirectUrl());
        }

        // Asked from the activity's own page: stay there, since the activity is still on record
        // until the request is approved.
        return fromActivity
            ? RedirectToPage("./Details", new { id })
            : Redirect(BuildIndexRedirectUrl());
    }

    public async Task<IActionResult> OnPostExportAsync(CancellationToken cancellationToken)
    {
        var exportRequest = new ActivityExportRequest(
            SortBy,
            IsSortDescending,
            FromDate,
            ToDate,
            ActivityTypeId,
            CreatedByUserId: null,
            AttachmentType: ActivityAttachmentTypeFilter.Any,
            Search: Search,
            MediaFilter: MediaFilter,
            OccurredByUtc: UpToNow ? DateTimeOffset.UtcNow : null);

        var export = await _activityExportService.ExportAsync(exportRequest, cancellationToken);

        if (export is null)
        {
            TempData["ToastMessage"] = "No activities match the selected filters.";
            return RedirectToPage(null, BuildRouteValues());
        }

        return File(export.Content, export.ContentType, export.FileName);
    }

    public Dictionary<string, string?> BuildRoute(int? page = null,
                                                 ActivityListSort? sort = null,
                                                 string? sortDir = null,
                                                 int? pageSize = null)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [PageNumberKey] = (page ?? Page).ToString(CultureInfo.InvariantCulture),
            ["PageSize"] = (pageSize ?? PageSize).ToString(CultureInfo.InvariantCulture),
            ["SortBy"] = (sort ?? SortBy).ToString(),
            ["SortDir"] = sortDir ?? SortDirection,
            ["View"] = View
        };

        if (FromDate.HasValue)
        {
            values["FromDate"] = FromDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (ToDate.HasValue)
        {
            values["ToDate"] = ToDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (UpToNow)
        {
            values["UpToNow"] = "true";
        }

        if (ActivityTypeId.HasValue)
        {
            values["ActivityTypeId"] = ActivityTypeId.Value.ToString(CultureInfo.InvariantCulture);
        }

        if (!string.IsNullOrWhiteSpace(Search))
        {
            values["Search"] = Search;
        }

        if (MediaFilter != ActivityMediaFilter.Any)
        {
            values["MediaFilter"] = MediaFilter.ToString();
        }

        return values;
    }

    public Dictionary<string, string?> BuildMediaFilterRoute(ActivityMediaFilter mediaFilter)
    {
        // SECTION: Summary chip navigation preserves base filters while toggling media buckets
        var target = MediaFilter == mediaFilter && mediaFilter != ActivityMediaFilter.Any
            ? ActivityMediaFilter.Any
            : mediaFilter;

        var values = BuildRoute(page: 1);
        if (target == ActivityMediaFilter.Any)
        {
            values.Remove("MediaFilter");
        }
        else
        {
            values["MediaFilter"] = target.ToString();
        }

        return values;
    }

    public Dictionary<string, string?> BuildRouteForDeleteRequest(int id)
    {
        var values = new Dictionary<string, string?>(BuildRoute(Page, SortBy, SortDirection, PageSize), StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = id.ToString(CultureInfo.InvariantCulture)
        };

        return values;
    }

    public string GetSortDirectionFor(ActivityListSort column)
    {
        if (SortBy == column)
        {
            return IsSortDescending ? "asc" : "desc";
        }

        return column == ActivityListSort.ScheduledStart ? "desc" : "asc";
    }

    public string GetSortIconClass(ActivityListSort column)
    {
        if (SortBy != column)
        {
            return "bi bi-arrow-down-up text-muted";
        }

        return IsSortDescending ? "bi bi-arrow-down" : "bi bi-arrow-up";
    }

    private async Task BuildFilterOptionsAsync(CancellationToken cancellationToken)
    {
        var types = await _activityTypeService.ListAsync(cancellationToken);

        var typeOptions = new List<SelectListItem>
        {
            new("All types", string.Empty, ActivityTypeId is null or <= 0)
        };

        foreach (var type in types.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
        {
            typeOptions.Add(new SelectListItem(type.Name, type.Id.ToString(CultureInfo.InvariantCulture), type.Id == ActivityTypeId));
        }

        ActivityTypeOptions = typeOptions;

        PageSizeOptions = AllowedPageSizes
            .Select(size => new SelectListItem(size.ToString(CultureInfo.InvariantCulture), size.ToString(CultureInfo.InvariantCulture), PageSize == size))
            .ToList();
    }


    private async Task<IReadOnlyDictionary<int, ActivityIndexMediaAssetReference>> LoadPhotoAssetMapAsync(
        IReadOnlyCollection<int> attachmentIds,
        CancellationToken cancellationToken)
    {
        if (_mediaLibraryDb is null || attachmentIds.Count == 0)
        {
            return new Dictionary<int, ActivityIndexMediaAssetReference>();
        }

        var sourceEntityIds = attachmentIds
            .Select(id => $"activity-photo:{id.ToString(CultureInfo.InvariantCulture)}")
            .ToArray();

        try
        {
            var assets = await _mediaLibraryDb.Assets
                .AsNoTracking()
                .Where(asset => asset.Origin == MediaAssetOrigin.ActivityPhoto
                                && !asset.IsDeleted
                                && asset.IsAvailable
                                && sourceEntityIds.Contains(asset.SourceEntityId))
                .Select(asset => new { asset.Id, asset.SourceEntityId, asset.CacheVersion })
                .ToListAsync(cancellationToken);

            var result = new Dictionary<int, ActivityIndexMediaAssetReference>();
            foreach (var asset in assets)
            {
                const string prefix = "activity-photo:";
                if (asset.SourceEntityId.StartsWith(prefix, StringComparison.Ordinal)
                    && int.TryParse(asset.SourceEntityId[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var attachmentId))
                {
                    result[attachmentId] = new ActivityIndexMediaAssetReference(asset.Id, asset.CacheVersion);
                }
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Media derivatives are an optimisation. The Activities register remains usable
            // even while the optional media catalogue is unavailable.
            return new Dictionary<int, ActivityIndexMediaAssetReference>();
        }
    }

    private string BuildPhotoThumbnailUrl(
        ActivityMediaPreview media,
        IReadOnlyDictionary<int, ActivityIndexMediaAssetReference> assetMap)
    {
        if (assetMap.TryGetValue(media.AttachmentId, out var asset))
        {
            var mediaUrl = Url.Page("/Photos/Media", new { id = asset.Id, variant = "thumb", v = asset.CacheVersion });
            if (!string.IsNullOrWhiteSpace(mediaUrl))
            {
                return mediaUrl;
            }
        }

        return _fileUrlBuilder.CreateInlineUrl(media.StorageKey, media.FileName, media.ContentType);
    }

    private sealed record ActivityIndexMediaAssetReference(long Id, int CacheVersion);

    private static int NormalizePageSize(int requested)
    {
        if (requested <= 0)
        {
            return 25;
        }

        if (AllowedPageSizes.Contains(requested))
        {
            return requested;
        }

        var closest = AllowedPageSizes
            .OrderBy(size => Math.Abs(size - requested))
            .ThenBy(size => size)
            .First();

        return closest;
    }

    private RouteValueDictionary BuildRouteValues()
    {
        return new RouteValueDictionary(BuildRoute(Page, SortBy, SortDirection, PageSize));
    }

    private string BuildIndexRedirectUrl()
    {
        var queryString = QueryString.Create(BuildRoute(Page, SortBy, SortDirection, PageSize));
        return string.Concat("/Activities/Index", queryString.HasValue ? queryString.ToUriComponent() : string.Empty);
    }


    private sealed class ActivityIndexFallbackUrlBuilder : IProtectedFileUrlBuilder
    {
        public string CreateDownloadUrl(string storageKey, string? fileName = null, string? contentType = null, TimeSpan? lifetime = null)
        {
            return string.IsNullOrWhiteSpace(storageKey) ? string.Empty : $"/files/{Uri.EscapeDataString(storageKey)}";
        }

        public string CreateInlineUrl(string storageKey, string? fileName = null, string? contentType = null, TimeSpan? lifetime = null)
        {
            return CreateDownloadUrl(storageKey, fileName, contentType, lifetime);
        }
    }
}
