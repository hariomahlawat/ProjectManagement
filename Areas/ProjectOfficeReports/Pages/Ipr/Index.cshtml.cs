using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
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
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProjectManagement.Application.Ipr;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.ViewModels;
using ProjectManagement.Configuration;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure.Data;
using ProjectManagement.Models;
using ProjectManagement.Utilities;

namespace ProjectManagement.Areas.ProjectOfficeReports.Pages.Ipr;

[Authorize(Policy = Policies.Ipr.View)]
public sealed partial class IndexModel : PageModel
{
    private readonly ApplicationDbContext _db;
    private readonly IIprReadService _readService;
    private readonly IIprWriteService _writeService;
    private readonly IAuthorizationService _authorizationService;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IIprExportService _exportService;
    private readonly IprAttachmentOptions _attachmentOptions;
    private readonly ILogger<IndexModel> _logger;

    private string? _query;
    private string? _mode;

    public IndexModel(
        ApplicationDbContext db,
        IIprReadService readService,
        IIprWriteService writeService,
        IAuthorizationService authorizationService,
        UserManager<ApplicationUser> userManager,
        IIprExportService exportService,
        IOptions<IprAttachmentOptions> attachmentOptions,
        ILogger<IndexModel>? logger = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _readService = readService ?? throw new ArgumentNullException(nameof(readService));
        _writeService = writeService ?? throw new ArgumentNullException(nameof(writeService));
        _authorizationService = authorizationService ?? throw new ArgumentNullException(nameof(authorizationService));
        _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
        _exportService = exportService ?? throw new ArgumentNullException(nameof(exportService));
        _attachmentOptions = attachmentOptions?.Value ?? throw new ArgumentNullException(nameof(attachmentOptions));
        _logger = logger ?? NullLogger<IndexModel>.Instance;
    }

    [BindProperty(SupportsGet = true)]
    public string? Query
    {
        get => _query;
        set => _query = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    [BindProperty(SupportsGet = true)]
    public List<IprType> Types { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public List<IprStatus> Statuses { get; set; } = new();

    // Single-choice status scope from the filter drawer. "Closed" stands for Rejected and
    // Withdrawn together, which a single select cannot submit as two Statuses values.
    // NormalizeFilters expands it into Statuses; links and state fields carry Statuses.
    [BindProperty(SupportsGet = true)]
    public string? StatusScope { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? ProjectId { get; set; }

    [BindProperty(SupportsGet = true)]
    public IprDateBasis DateBasis { get; set; } = IprDateBasis.Filed;

    [BindProperty(SupportsGet = true)]
    public int? Year { get; set; }

    // Inclusive date window (yyyy-MM-dd) on the DateBasis date: filed, or granted / registered
    // when the basis is Protected. Set by Command desk drill-downs; shown as a removable chip.
    [BindProperty(SupportsGet = true)]
    public DateOnly? From { get; set; }

    [BindProperty(SupportsGet = true)]
    public DateOnly? To { get; set; }

    public bool HasDateWindow => From.HasValue || To.HasValue;

    [BindProperty(SupportsGet = true)]
    public IprLinkageFilter Linkage { get; set; } = IprLinkageFilter.All;

    [BindProperty(SupportsGet = true)]
    public IprEvidenceFilter Evidence { get; set; } = IprEvidenceFilter.All;

    [BindProperty(SupportsGet = true)]
    public IprPendingAge PendingAge { get; set; } = IprPendingAge.Any;

    [BindProperty(SupportsGet = true)]
    public string? AttentionIssue { get; set; }

    [BindProperty(SupportsGet = true)]
    public string Tab { get; set; } = "records";

    // Register grouping: none, project, status or year. The retired Projects tab maps to "project".
    [BindProperty(SupportsGet = true)]
    public string? Group { get; set; }

    // Order of the register: a column key, with "-" in front for descending. Empty is the
    // register's own order (filed, newest first). Sorting itself happens in the browser.
    [BindProperty(SupportsGet = true)]
    public string? Sort { get; set; }

    public static readonly IReadOnlyList<(string Key, string Label)> SortColumns = new[]
    {
        ("title", "IPR record"),
        ("project", "Project"),
        ("type", "Category"),
        ("status", "Status"),
        ("filed", "Filed"),
        ("granted", "Granted")
    };

    [BindProperty(SupportsGet = true)]
    public string? Mode
    {
        get => _mode;
        set => _mode = value;
    }

    [BindProperty(SupportsGet = true)]
    public int? SelectedRecordId { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? Id { get; set; }

    [BindProperty]
    public RecordInput Input { get; set; } = new();

    [BindProperty]
    public GrantInput Grant { get; set; } = new();

    [BindProperty]
    public DeleteInput DeleteRequest { get; set; } = new();

    [BindProperty]
    public UploadAttachmentInput UploadInput { get; set; } = new();

    [BindProperty]
    public RemoveAttachmentInput RemoveAttachment { get; set; } = new();

    public IReadOnlyList<SelectListItem> TypeFormOptions { get; private set; } = Array.Empty<SelectListItem>();

    public IReadOnlyList<SelectListItem> StatusFormOptions { get; private set; } = Array.Empty<SelectListItem>();

    public IReadOnlyList<SelectListItem> ProjectOptions { get; private set; } = Array.Empty<SelectListItem>();

    public IReadOnlyList<ProjectPickerOption> ProjectPickerOptions { get; private set; } = Array.Empty<ProjectPickerOption>();

    private static readonly TimeZoneInfo IstTimeZone = TimeZoneHelper.GetIst();

    public IReadOnlyList<IprRecordRowViewModel> Records { get; private set; } = Array.Empty<IprRecordRowViewModel>();

    public IprKpis Kpis { get; private set; } = new(0, 0, 0, 0, 0, 0);

    public IReadOnlyList<TypeBreakdownRow> TypeBreakdown { get; private set; } = Array.Empty<TypeBreakdownRow>();

    public IReadOnlyList<AttentionGroup> AttentionGroups { get; private set; } = Array.Empty<AttentionGroup>();

    public IReadOnlyList<AgeBandRow> AwaitingAgeBands { get; private set; } = Array.Empty<AgeBandRow>();

    public IReadOnlyList<FilingCohortRow> FilingCohorts { get; private set; } = Array.Empty<FilingCohortRow>();

    public AnalyticsSummaryModel AnalyticsSummary { get; private set; } = new(0, null, null, 0, 0, 0);

    public int ProjectsWithIpr { get; private set; }

    public int AttentionRecordCount { get; private set; }

    public int VisibleAttentionRecordCount { get; private set; }

    // Follow-up records in the view's filter scope (the tab badge counts the whole register).
    public int FollowUpTotalCount { get; private set; }

    // Filings carrying each issue (overdue, data, linkage, evidence), for the Action list filter.
    public IReadOnlyDictionary<string, int> AttentionIssueCounts { get; private set; } = new Dictionary<string, int>();

    public int OverdueAttentionCount { get; private set; }

    public int UnassignedCount { get; private set; }

    public int MissingAttachmentCount { get; private set; }

    public IReadOnlyList<AttachmentViewModel> Attachments { get; private set; } = Array.Empty<AttachmentViewModel>();

    public int TotalCount { get; private set; }


    public bool CanEdit { get; private set; }

    public long AttachmentMaxBytes => _attachmentOptions.MaxFileSizeBytes;

    public string AttachmentMaxLabel => FormatFileSize(_attachmentOptions.MaxFileSizeBytes);

    public static string TodayValue
        => DayValue(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, IstTimeZone).DateTime))!;

    public string AttachmentUploadHint
        => $"PDF only · Maximum {FormatFileSize(_attachmentOptions.MaxFileSizeBytes)}";

    public bool HasStructuredFilters
        => Types.Count > 0
            || Statuses.Count > 0
            || ProjectId.HasValue
            || Year.HasValue
            || HasDateWindow
            || Linkage != IprLinkageFilter.All
            || Evidence != IprEvidenceFilter.All
            || PendingAge != IprPendingAge.Any;

    public bool HasAnyFilter
        => !string.IsNullOrWhiteSpace(Query) || HasStructuredFilters;

    public IReadOnlyList<ActiveFilterChip> ActiveFilterChips { get; private set; } = Array.Empty<ActiveFilterChip>();

    public static string FormatAge(int days)
    {
        if (days <= 0)
        {
            return "<1d";
        }

        if (days < 30)
        {
            return $"{days}d";
        }

        if (days < 365)
        {
            return $"{Math.Max(1, days / 30)}m";
        }

        var years = days / 365;
        var remainingMonths = (days % 365) / 30;
        return remainingMonths == 0
            ? $"{years}y"
            : $"{years}y {remainingMonths}m";
    }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        NormalizeFilters();
        await EvaluateAuthorizationAsync();
        NormalizeMode();

        await LoadPageAsync(cancellationToken, loadRecordInput: true);

        return Page();
    }

    public async Task<IActionResult> OnGetSummaryAsync(CancellationToken cancellationToken)
    {
        NormalizeFilters();
        var filter = BuildFilter();
        var kpis = await _readService.GetKpisAsync(filter, cancellationToken);
        return new JsonResult(new { filed = kpis.Total, granted = kpis.Granted, awaitingGrant = kpis.Filed });
    }

    public async Task<IActionResult> OnGetExportAsync(CancellationToken cancellationToken)
    {
        NormalizeFilters();
        var filter = BuildFilter();
        var file = await _exportService.ExportAsync(filter, cancellationToken);

        return File(file.Content, file.ContentType, file.FileName);
    }

    public RouteValueDictionary GetRouteValues(object? additionalValues = null, bool includeModeAndId = true)
    {
        var values = new RouteValueDictionary();

        if (!string.IsNullOrWhiteSpace(Query))
        {
            values["query"] = Query;
        }

        if (Types.Count > 0)
        {
            values["types"] = Types.Select(x => x.ToString()).ToArray();
        }

        if (Statuses.Count > 0)
        {
            values["statuses"] = Statuses.Select(x => x.ToString()).ToArray();
        }

        if (ProjectId.HasValue)
        {
            values["projectId"] = ProjectId.Value;
        }

        if (DateBasis != IprDateBasis.Filed || Year.HasValue)
        {
            values["dateBasis"] = DateBasis.ToString();
        }

        if (Year.HasValue)
        {
            values["year"] = Year.Value;
        }

        if (From.HasValue)
        {
            values["from"] = DayValue(From);
        }

        if (To.HasValue)
        {
            values["to"] = DayValue(To);
        }

        if (Linkage != IprLinkageFilter.All)
        {
            values["linkage"] = Linkage.ToString();
        }

        if (Evidence != IprEvidenceFilter.All)
        {
            values["evidence"] = Evidence.ToString();
        }

        if (PendingAge != IprPendingAge.Any)
        {
            values["pendingAge"] = PendingAge.ToString();
        }

        if (!string.IsNullOrEmpty(Group) && string.Equals(Tab, "records", StringComparison.Ordinal))
        {
            values["group"] = Group;
        }

        if (!string.IsNullOrEmpty(Sort) && string.Equals(Tab, "records", StringComparison.Ordinal))
        {
            values["sort"] = Sort;
        }

        if (!string.IsNullOrWhiteSpace(AttentionIssue) && string.Equals(Tab, "followup", StringComparison.Ordinal))
        {
            values["attentionIssue"] = AttentionIssue;
        }

        if (!string.IsNullOrWhiteSpace(Tab))
        {
            values["tab"] = Tab;
        }

        if (includeModeAndId)
        {
            if (SelectedRecordId.HasValue)
            {
                values["selectedRecordId"] = SelectedRecordId.Value;
            }

            if (!string.IsNullOrEmpty(Mode))
            {
                values["mode"] = Mode;
            }

            if (Id.HasValue)
            {
                values["id"] = Id.Value;
            }
        }

        if (additionalValues is not null)
        {
            var additionalRouteValues = additionalValues as RouteValueDictionary
                ?? new RouteValueDictionary(additionalValues);
            foreach (var kvp in additionalRouteValues)
            {
                values[kvp.Key] = kvp.Value;
            }
        }

        return values;
    }

    public IDictionary<string, string?> GetRouteValuesForLinks(
        object? additionalValues = null,
        bool includeModeAndId = true)
    {
        var values = GetRouteValues(additionalValues, includeModeAndId);
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (var (key, value) in values)
        {
            switch (value)
            {
                case null:
                    result[key] = null;
                    break;
                case string str:
                    result[key] = str;
                    break;
                case string[] array:
                    AddIndexedValues(result, key, array);
                    break;
                case IEnumerable<string> enumerable:
                    AddIndexedValues(result, key, enumerable);
                    break;
                default:
                    result[key] = Convert.ToString(value, CultureInfo.InvariantCulture);
                    break;
            }
        }

        return result;
    }

    public IDictionary<string, string?> BuildRemoveFilterRoute(ActiveFilterChip chip)
    {
        ArgumentNullException.ThrowIfNull(chip);
        var overrides = new RouteValueDictionary
        {
            ["pageNumber"] = 1,
            ["selectedRecordId"] = null,
            ["mode"] = null,
            ["id"] = null
        };

        switch (chip.Key)
        {
            case "query":
                overrides["query"] = null;
                break;
            case "type":
                overrides["types"] = Types
                    .Where(type => !string.Equals(type.ToString(), chip.Value, StringComparison.OrdinalIgnoreCase))
                    .Select(type => type.ToString())
                    .ToArray();
                break;
            case "status":
                overrides["statuses"] = Statuses
                    .Where(status => !string.Equals(status.ToString(), chip.Value, StringComparison.OrdinalIgnoreCase))
                    .Select(status => status.ToString())
                    .ToArray();
                break;
            case "project":
                overrides["projectId"] = null;
                break;
            case "year":
                overrides["year"] = null;
                // The basis stays while a date window still needs it.
                overrides["dateBasis"] = HasDateWindow ? DateBasis.ToString() : null;
                break;
            case "range":
                overrides["from"] = null;
                overrides["to"] = null;
                overrides["dateBasis"] = Year.HasValue ? DateBasis.ToString() : null;
                break;
            case "linkage":
                overrides["linkage"] = null;
                break;
            case "evidence":
                overrides["evidence"] = null;
                break;
            case "pendingAge":
                overrides["pendingAge"] = null;
                break;
        }

        return GetRouteValuesForLinks(overrides, includeModeAndId: false);
    }

    public IDictionary<string, string?> BuildClearFiltersRoute(bool includeQuery = true)
    {
        var overrides = new RouteValueDictionary
        {
            ["types"] = null,
            ["statuses"] = null,
            ["projectId"] = null,
            ["dateBasis"] = null,
            ["year"] = null,
            ["from"] = null,
            ["to"] = null,
            ["linkage"] = null,
            ["evidence"] = null,
            ["pendingAge"] = null,
            ["attentionIssue"] = null,
            ["pageNumber"] = 1,
            ["selectedRecordId"] = null,
            ["mode"] = null,
            ["id"] = null
        };
        if (includeQuery)
        {
            overrides["query"] = null;
        }

        return GetRouteValuesForLinks(overrides, includeModeAndId: false);
    }

    private static void AddIndexedValues(IDictionary<string, string?> destination, string key, IEnumerable<string> values)
    {
        var index = 0;
        foreach (var item in values)
        {
            destination[$"{key}[{index}]"] = item;
            index++;
        }

        if (index == 0)
        {
            return;
        }
    }

}
