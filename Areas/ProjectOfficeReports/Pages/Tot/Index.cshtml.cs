using System;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Configuration;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Remarks;
using ProjectManagement.Services;
using ProjectManagement.Services.Projects;
using ProjectManagement.Services.Remarks;
using ProjectManagement.ViewModels;

namespace ProjectManagement.Areas.ProjectOfficeReports.Pages.Tot;

/// <summary>
/// The ToT register. Rows open the shared ToT drawer (<see cref="ProjectTotDrawerService"/>) with
/// the register's access rule: Project Office, HoD and Admin for any project, a Project Officer
/// for projects they lead; HoD and Admin save directly and decide requests, others submit for
/// approval.
/// </summary>
[Authorize(Policy = ProjectOfficeReportsPolicies.ViewTotTracker)]
public sealed class IndexModel : PageModel
{
    private readonly ApplicationDbContext _db;
    private readonly ProjectTotTrackerReadService _trackerService;
    private readonly IProjectTotExportService _exportService;
    private readonly IAuthorizationService _authorizationService;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IClock _clock;
    private readonly IRemarkService _remarkService;
    private readonly ILogger<IndexModel> _logger;

    public IndexModel(
        ApplicationDbContext db,
        ProjectTotTrackerReadService trackerService,
        IProjectTotExportService exportService,
        IAuthorizationService authorizationService,
        UserManager<ApplicationUser> userManager,
        IClock clock,
        IRemarkService remarkService,
        ILogger<IndexModel> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _trackerService = trackerService ?? throw new ArgumentNullException(nameof(trackerService));
        _exportService = exportService ?? throw new ArgumentNullException(nameof(exportService));
        _authorizationService = authorizationService ?? throw new ArgumentNullException(nameof(authorizationService));
        _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _remarkService = remarkService ?? throw new ArgumentNullException(nameof(remarkService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [BindProperty(SupportsGet = true)]
    public ProjectTotStatus? TotStatusFilter { get; set; }

    [BindProperty(SupportsGet = true)]
    public ProjectTotRequestDecisionState? RequestStateFilter { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool OnlyPending { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool RequiresTotOnly { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool MetCompletedOnly { get; set; }

    // Inclusive window on the ToT completion date (yyyy-MM-dd); set by Command desk drill-downs.
    [BindProperty(SupportsGet = true)]
    public DateOnly? CompletedFrom { get; set; }

    [BindProperty(SupportsGet = true)]
    public DateOnly? CompletedTo { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? SelectedProjectId { get; set; }

    /// <summary>Register order: name (default; the recent view opens with the projects still to finish), status, tot (ToT completion), project (project completion).</summary>
    [BindProperty(SupportsGet = true)]
    public string? Sort { get; set; }

    /// <summary>asc (default) or desc.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Dir { get; set; }

    /// <summary>
    /// Which part of the page: "recent" (projects completed since <see cref="RecentSinceYear"/>),
    /// "all", "noyear" (no completion year recorded), or "years" (the completed-per-year tab). Nothing given: recent, unless a filter or a
    /// search is in use, which always covers every project.
    /// </summary>
    [BindProperty(SupportsGet = true)]
    public string? Show { get; set; }

    public bool ShowYears => ShowIs("years");

    /// <summary>Projects that need ToT but have no completion year, so the recent view cannot place them.</summary>
    public bool IsNoYearView => ShowIs("noyear");

    public bool IsRecentView => ShowIs("recent") || (!ShowIs("all") && !IsNoYearView && !ShowYears && !HasStatusFilter && !HasOtherFilter);

    private bool HasStatusFilter => TotStatusFilter.HasValue || RequiresTotOnly || OnlyPending;

    /// <summary>A filter the status buttons keep.</summary>
    public bool HasOtherFilter => SearchTerm is not null || RequestStateFilter.HasValue || MetCompletedOnly || CompletedFrom.HasValue || CompletedTo.HasValue;

    private bool ShowIs(string value) => string.Equals(Show, value, StringComparison.OrdinalIgnoreCase);

    /// <summary>First project completion year of the recent view.</summary>
    public int RecentSinceYear { get; private set; }

    [BindProperty(SupportsGet = true)]
    public ViewModeOption ViewMode { get; set; } = ViewModeOption.Cards;

    private string? _searchTerm;

    [BindProperty(SupportsGet = true)]
    public string? SearchTerm
    {
        get => _searchTerm;
        set => _searchTerm = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public IReadOnlyList<ProjectTotTrackerRow> Projects { get; private set; } = Array.Empty<ProjectTotTrackerRow>();

    public TotTrackerSummary Summary { get; private set; } = TotTrackerSummary.Empty;

    /// <summary>The overview over every ToT project, whatever the register's filters.</summary>
    public ProjectTotPosition Position { get; private set; } = ProjectTotPosition.Empty;

    public string Narrative { get; private set; } = string.Empty;

    /// <summary>Who is reading decides the top section: decide, maintain, or check.</summary>
    public enum TotRoleView
    {
        Approver,
        Maintainer,
        Viewer
    }

    public TotRoleView RoleView { get; private set; } = TotRoleView.Viewer;

    /// <summary>A Project Officer maintains only the projects they lead, so only their own updates are named as waiting.</summary>
    public bool OwnProjectsOnly { get; private set; }

    /// <summary>Requests waiting for the HoD, oldest first.</summary>
    public IReadOnlyList<ProjectTotRegisterFacts> WaitingForDecision { get; private set; } = Array.Empty<ProjectTotRegisterFacts>();

    /// <summary>Completions per year for the second tab (<see cref="ShowYears"/>).</summary>
    public IReadOnlyList<(int Year, int Count)> YearlyCompletions { get; private set; } = Array.Empty<(int, int)>();

    /// <summary>The name on the drawer when the address opens a project, whether or not it is listed.</summary>
    public string? SelectedProjectName { get; private set; }

    /// <summary>The listed projects' facts, for the Project completed and Note columns.</summary>
    public IReadOnlyDictionary<int, ProjectTotRegisterFacts> RowFacts { get; private set; } = new Dictionary<int, ProjectTotRegisterFacts>();

    /// <summary>
    /// Started matters only while ToT is under way, so it appears when an In progress project is
    /// listed (a column of dashes otherwise). The latest request is told in the Note.
    /// </summary>
    public bool ShowStartedColumn { get; private set; }

    /// <summary>MET appears only when some listed project has a MET date.</summary>
    public bool ShowMetColumn { get; private set; }

    /// <summary>Counts for the status buttons: every filter except the status ones (search included).</summary>
    public ProjectTotPosition StatusCounts { get; private set; } = ProjectTotPosition.Empty;

    public int StatusCountAll { get; private set; }

    public string SortKey => Sort?.ToLowerInvariant() switch
    {
        "status" => "status",
        "tot" => "tot",
        "project" => "project",
        "name" => "name",
        // The recent view opens with the projects still to finish.
        _ => IsRecentView ? "progress" : "name"
    };

    public bool SortDescending => SortKey != "progress" && string.Equals(Dir, "desc", StringComparison.OrdinalIgnoreCase);

    /// <summary>The register's current filters and order, as link values (no selected project).</summary>
    public Dictionary<string, object?> RegisterRoute()
    {
        var route = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        void Add(string key, object? value)
        {
            if (value is null || value is false || value is string { Length: 0 })
            {
                return;
            }

            route[key] = value;
        }

        Add(nameof(SearchTerm), SearchTerm);
        Add(nameof(TotStatusFilter), TotStatusFilter?.ToString());
        Add(nameof(RequestStateFilter), RequestStateFilter?.ToString());
        Add(nameof(OnlyPending), OnlyPending ? "true" : null);
        Add(nameof(RequiresTotOnly), RequiresTotOnly ? "true" : null);
        Add(nameof(MetCompletedOnly), MetCompletedOnly ? "true" : null);
        Add(nameof(Show), ShowIs("recent") ? "recent" : ShowIs("all") ? "all" : IsNoYearView ? "noyear" : null);
        Add(nameof(CompletedFrom), DayValue(CompletedFrom));
        Add(nameof(CompletedTo), DayValue(CompletedTo));
        Add(nameof(Sort), SortKey == "progress" || (SortKey == "name" && !IsRecentView) ? null : SortKey);
        Add(nameof(Dir), SortDescending ? "desc" : null);
        return route;
    }

    /// <summary>The current route with some keys changed or removed (null removes).</summary>
    public Dictionary<string, object?> RegisterRouteWith(params (string Key, object? Value)[] changes)
    {
        var route = RegisterRoute();
        foreach (var (key, value) in changes)
        {
            if (value is null)
            {
                route.Remove(key);
            }
            else
            {
                route[key] = value;
            }
        }

        return route;
    }

    public bool CanSubmit { get; private set; }

    public bool CanApprove { get; private set; }

    [BindProperty]
    public ExportRequestInput Export { get; set; } = new();

    /// <summary>The shared drawer as the register hosts it; a selected project opens on load.</summary>
    public ProjectTotDrawerViewModel TotDrawerView => new()
    {
        Endpoint = Url.Page("/Tot/Index", new { area = "ProjectOfficeReports" }) ?? "/ProjectOfficeReports/Tot",
        ProjectId = SelectedProjectId,
        CanManage = CanSubmit,
        SaveNeedsApproval = !CanApprove,
        CanDecide = CanApprove,
        LinkToProject = true
    };

    public sealed class ExportRequestInput
    {
        public ProjectTotStatus? TotStatus { get; set; }

        public DateOnly? StartedFrom { get; set; }

        public DateOnly? StartedTo { get; set; }

        public DateOnly? CompletedFrom { get; set; }

        public DateOnly? CompletedTo { get; set; }
    }

    public sealed class TotTrackerSummary
    {
        public static TotTrackerSummary Empty { get; } = new();

        public int TotalProjects { get; init; }

        public int TotNotRequired { get; init; }

        public int TotNotStarted { get; init; }

        public int TotInProgress { get; init; }

        public int TotCompleted { get; init; }

        public int PendingApprovals { get; init; }

        public int ApprovedRequests { get; init; }

        public int RejectedRequests { get; init; }

        public int ProjectsRequiringTot { get; init; }

        public int ProjectsWithMetCompleted { get; init; }

        public int ProjectsWithFirstProductionModel { get; init; }

        public static TotTrackerSummary FromProjects(IReadOnlyList<ProjectTotTrackerRow>? projects)
        {
            var items = projects ?? Array.Empty<ProjectTotTrackerRow>();

            var total = items.Count;
            var notRequired = items.Count(p => p.TotStatus == ProjectTotStatus.NotRequired);
            var notStarted = items.Count(p => p.TotStatus == ProjectTotStatus.NotStarted);
            var inProgress = items.Count(p => p.TotStatus == ProjectTotStatus.InProgress);
            var completed = items.Count(p => p.TotStatus == ProjectTotStatus.Completed);
            var pending = items.Count(p => p.RequestState == ProjectTotRequestDecisionState.Pending);
            var approved = items.Count(p => p.RequestState == ProjectTotRequestDecisionState.Approved);
            var rejected = items.Count(p => p.RequestState == ProjectTotRequestDecisionState.Rejected);
            var metCompleted = items.Count(p => p.TotMetCompletedOn.HasValue);
            var firstProduction = items.Count(p => p.TotFirstProductionModelManufactured == true);

            return new TotTrackerSummary
            {
                TotalProjects = total,
                TotNotRequired = notRequired,
                TotNotStarted = notStarted,
                TotInProgress = inProgress,
                TotCompleted = completed,
                PendingApprovals = pending,
                ApprovedRequests = approved,
                RejectedRequests = rejected,
                ProjectsRequiringTot = total - notRequired,
                ProjectsWithMetCompleted = metCompleted,
                ProjectsWithFirstProductionModel = firstProduction
            };
        }
    }

    public enum ViewModeOption
    {
        Cards,
        List
    }

    // Redirects carry the completion window as yyyy-MM-dd, not the server culture's short date.
    private static string? DayValue(DateOnly? date)
        => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        await PopulateAsync(cancellationToken);
        Export = new ExportRequestInput
        {
            TotStatus = TotStatusFilter,
            CompletedFrom = CompletedFrom,
            CompletedTo = CompletedTo
        };
    }

    public async Task<IActionResult> OnPostExportAsync(CancellationToken cancellationToken)
    {
        await PopulatePermissionsAsync();
        if (!CanSubmit)
        {
            return PermissionDenied(
                "export Transfer of Technology data",
                ProjectOfficeReportsPolicies.ManageTotTracker,
                SelectedProjectId);
        }

        if (!ModelState.IsValid)
        {
            await PopulateAsync(cancellationToken);
            ViewData["ShowTotExportModal"] = true;
            return Page();
        }

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? _userManager.GetUserId(User);
        if (string.IsNullOrWhiteSpace(userId))
        {
            TempData["ToastError"] = "You are not signed in or your session has expired. Please sign in again.";
            _logger.LogWarning("Blocked Transfer of Technology export because the user is not authenticated.");
            return Challenge();
        }

        // The export carries the same filters as the register on screen.
        var request = new ProjectTotExportRequest(
            Export.TotStatus ?? TotStatusFilter,
            Export.StartedFrom,
            Export.StartedTo,
            Export.CompletedFrom ?? CompletedFrom,
            Export.CompletedTo ?? CompletedTo,
            SearchTerm,
            userId,
            RequestStateFilter,
            OnlyPending,
            RequiresTotOnly || IsRecentView || IsNoYearView,
            MetCompletedOnly,
            IsRecentView ? ProjectTotRegisterFactsBuilder.RecentSinceYear(Today()) : null,
            IsNoYearView);

        var result = await _exportService.ExportAsync(request, cancellationToken);
        if (!result.Success || result.File is null)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(string.Empty, error);
            }

            if (result.Errors.Count > 0)
            {
                TempData["ToastError"] = result.Errors[0];
            }

            await PopulateAsync(cancellationToken);
            ViewData["ShowTotExportModal"] = true;
            return Page();
        }

        return File(result.File.Content, result.File.ContentType, result.File.FileName);
    }

    // GET ?handler=Register: just the register (buttons, chips, table), for the live search.
    public async Task<IActionResult> OnGetRegisterAsync(CancellationToken cancellationToken)
    {
        await PopulateAsync(cancellationToken);
        return Partial("_TotRegister", this);
    }

    // GET ?handler=Yearly: [{ "year": 2021, "count": 4 }, ...] for the "completed per year" chart.
    public async Task<JsonResult> OnGetYearlyAsync(CancellationToken cancellationToken)
    {
        var projects = await _trackerService.GetAsync(new ProjectTotTrackerFilter(), cancellationToken);
        return new JsonResult(ProjectTotOverview.BuildYearlyCompletions(projects)
            .Select(point => new { year = point.Year, count = point.Count })
            .ToList());
    }

    // SECTION: The shared ToT drawer, with the register's access rule.

    public async Task<IActionResult> OnGetTotDetailsAsync(int id, CancellationToken ct)
        => ToJson(await TotDrawer().GetDetailsAsync(id, await DrawerAccessAsync(), ct));

    public async Task<IActionResult> OnPostTotAsync(int id, [FromForm] ProjectTotDrawerInput? input, CancellationToken ct)
    {
        var response = await TotDrawer().SaveAsync(id, input, await DrawerAccessAsync(), ct);
        if (response.StatusCode == 200)
        {
            _logger.LogInformation(
                "Project ToT saved from the register. ProjectId={ProjectId}, UserId={UserId}, Status={Status}",
                id,
                CurrentUserId(),
                input?.Status);
        }

        return ToJson(response);
    }

    public async Task<IActionResult> OnPostTotDecideAsync(
        int id,
        [FromForm] bool approve,
        [FromForm] string? rowVersion,
        [FromForm] string? reason,
        CancellationToken ct)
    {
        var response = await TotDrawer().DecideAsync(id, approve, rowVersion, reason, await DrawerAccessAsync(), ct);
        if (response.StatusCode == 200)
        {
            _logger.LogInformation(
                "Project ToT request {Decision} from the register. ProjectId={ProjectId}, UserId={UserId}",
                approve ? "approved" : "rejected",
                id,
                CurrentUserId());
        }

        return ToJson(response);
    }

    public async Task<IActionResult> OnPostTotRemarkAsync(
        int id,
        [FromForm] int projectId,
        [FromForm] string? body,
        [FromForm] RemarkType? type,
        CancellationToken ct)
    {
        return ToJson(await TotDrawer().AddRemarkAsync(id, projectId, body, type, _remarkService, await DrawerAccessAsync(), ct));
    }

    private ProjectTotDrawerService TotDrawer()
        => new(_db, _clock, HttpContext?.RequestServices?.GetService<ProjectTotNotices>());

    private async Task<ProjectTotDrawerAccess> DrawerAccessAsync()
    {
        await PopulatePermissionsAsync();
        var userId = CurrentUserId();
        var canSubmit = CanSubmit;
        return new ProjectTotDrawerAccess(
            userId,
            (project, _) => Task.FromResult(
                canSubmit
                && !project.IsArchived
                && ProjectOfficeReportsPolicies.CanSubmitTotFor(User, userId, project.LeadPoUserId)),
            CanApprove,
            User.IsInRole(RoleNames.Admin),
            User.IsInRole(RoleNames.HoD))
        {
            RoleNames = User.FindAll(ClaimTypes.Role).Select(claim => claim.Value).ToArray()
        };
    }

    private static JsonResult ToJson(ProjectTotDrawerResponse response)
        => new(response.Body) { StatusCode = response.StatusCode };

    private async Task PopulateAsync(CancellationToken cancellationToken)
    {
        await PopulatePermissionsAsync();

        // Waiting for decision already means "latest request pending"; a latest-request filter
        // carried alongside it is ignored, so drop it rather than carry it to the next click.
        if (OnlyPending)
        {
            RequestStateFilter = null;
        }

        var today = Today();
        RecentSinceYear = ProjectTotRegisterFactsBuilder.RecentSinceYear(today);
        var filter = new ProjectTotTrackerFilter
        {
            TotStatus = TotStatusFilter,
            RequestState = OnlyPending ? null : RequestStateFilter,
            OnlyPendingRequests = OnlyPending,
            RequiresTotOnly = RequiresTotOnly || IsRecentView || IsNoYearView,
            ProjectCompletedSinceYear = IsRecentView ? RecentSinceYear : null,
            NoProjectCompletionYear = IsNoYearView,
            MetCompletedOnly = MetCompletedOnly,
            CompletedFrom = CompletedFrom,
            CompletedTo = CompletedTo,
            SearchTerm = SearchTerm
        };

        // SECTION: Every ToT project, whatever the filters: the sentence, what is waiting, the years.
        var allRows = await _trackerService.GetAsync(new ProjectTotTrackerFilter(), cancellationToken);
        var register = ProjectTotRegisterFactsBuilder.Build(allRows, today);
        Position = register.Position;
        Narrative = ProjectTotOverview.Narrative(Position, RecentSinceYear);
        if (ShowYears)
        {
            YearlyCompletions = ProjectTotOverview.BuildYearlyCompletions(allRows);
        }

        RoleView = CanApprove ? TotRoleView.Approver : CanSubmit ? TotRoleView.Maintainer : TotRoleView.Viewer;
        OwnProjectsOnly = RoleView == TotRoleView.Maintainer && !ProjectOfficeReportsPolicies.CanSubmitTotForAnyProject(User);
        var userId = CurrentUserId();
        WaitingForDecision = register.Projects
            .Where(p => p.Pending is not null)
            .Where(p => !OwnProjectsOnly || ProjectOfficeReportsPolicies.CanSubmitTotFor(User, userId, p.LeadPoUserId))
            .OrderBy(p => p.Pending!.SubmittedOnUtc)
            .ThenBy(p => p.ProjectName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        SelectedProjectName = register.Projects.FirstOrDefault(p => p.ProjectId == SelectedProjectId)?.ProjectName;

        // SECTION: The register table: facts per row, optional columns, order, status counts.
        Projects = await _trackerService.GetAsync(filter, cancellationToken);
        Summary = TotTrackerSummary.FromProjects(Projects);
        var rowFacts = Projects.ToDictionary(row => row.ProjectId, row => ProjectTotRegisterFactsBuilder.BuildFacts(row, today));
        RowFacts = rowFacts;
        ShowStartedColumn = rowFacts.Values.Any(f => f.Status == ProjectTotStatus.InProgress);
        ShowMetColumn = Projects.Any(row => row.TotMetCompletedOn.HasValue);
        Projects = OrderRows(Projects, rowFacts);

        // Each count describes the page its button opens. Waiting for decision drops any
        // latest-request filter, so it is counted without one; the other buttons keep it.
        var countRows = !HasOtherFilter
            ? allRows
            : await _trackerService.GetAsync(filter with { TotStatus = null, RequiresTotOnly = false, OnlyPendingRequests = false, RequestState = null, ProjectCompletedSinceYear = null, NoProjectCompletionYear = false }, cancellationToken);
        var requestRows = RequestStateFilter is { } requestState
            ? countRows.Where(row => row.RequestState == requestState).ToList()
            : countRows;
        var counted = ProjectTotRegisterFactsBuilder.Build(requestRows, today);
        var waiting = ReferenceEquals(requestRows, countRows)
            ? counted.Position.WaitingForDecision
            : ProjectTotRegisterFactsBuilder.Build(countRows, today).Position.WaitingForDecision;
        StatusCounts = counted.Position with { WaitingForDecision = waiting };
        StatusCountAll = counted.Projects.Count;
    }

    private DateOnly Today()
        => DateOnly.FromDateTime(ProjectManagement.Infrastructure.IstClock.ToIst(_clock.UtcNow.UtcDateTime));

    public static string StatusChipClass(ProjectTotStatus status) => status switch
    {
        ProjectTotStatus.NotRequired => "chip-status-not-required",
        ProjectTotStatus.NotStarted => "chip-status-not-started",
        ProjectTotStatus.InProgress => "chip-status-in-progress",
        ProjectTotStatus.Completed => "chip-status-completed",
        ProjectTotStatus.NotKnown => "chip-status-not-required",
        _ => "chip-status-not-started"
    };

    public static string RequestStateLabel(ProjectTotRequestDecisionState state) => state switch
    {
        ProjectTotRequestDecisionState.Pending => "Pending approval",
        ProjectTotRequestDecisionState.Approved => "Approved",
        ProjectTotRequestDecisionState.Rejected => "Rejected",
        _ => state.ToString()
    };


    private IReadOnlyList<ProjectTotTrackerRow> OrderRows(
        IReadOnlyList<ProjectTotTrackerRow> rows,
        IReadOnlyDictionary<int, ProjectTotRegisterFacts> facts)
    {
        IOrderedEnumerable<ProjectTotTrackerRow> ordered = SortKey switch
        {
            // Still to finish first (In progress, Not started, Not known), then the completed ones;
            // the latest completed project first in each.
            "progress" => rows
                .OrderBy(row => ProgressRank(facts[row.ProjectId].Status))
                .ThenByDescending(row => facts[row.ProjectId].ProjectCompletedYear),
            // The order a reader expects: Completed, In progress, Not started, Not known, Not required.
            "status" => Order(rows, row => StatusRank(facts[row.ProjectId].Status)),
            "tot" => Order(rows, row => row.TotStatus == ProjectTotStatus.Completed ? row.TotCompletedOn : null),
            "project" => Order(rows, row => facts[row.ProjectId].ProjectCompletedYear),
            _ => SortDescending
                ? rows.OrderByDescending(row => row.ProjectName, StringComparer.OrdinalIgnoreCase)
                : rows.OrderBy(row => row.ProjectName, StringComparer.OrdinalIgnoreCase)
        };
        return ordered.ThenBy(row => row.ProjectName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // Projects without a value go last in either direction.
    private IOrderedEnumerable<ProjectTotTrackerRow> Order<TKey>(IReadOnlyList<ProjectTotTrackerRow> rows, Func<ProjectTotTrackerRow, TKey?> key)
    {
        var withValue = rows.OrderBy(row => key(row) is null ? 1 : 0);
        return SortDescending ? withValue.ThenByDescending(key) : withValue.ThenBy(key);
    }

    private static int StatusRank(ProjectTotStatus status) => status switch
    {
        ProjectTotStatus.Completed => 0,
        ProjectTotStatus.InProgress => 1,
        ProjectTotStatus.NotStarted => 2,
        ProjectTotStatus.NotKnown => 3,
        _ => 4
    };

    private static int ProgressRank(ProjectTotStatus status) => status switch
    {
        ProjectTotStatus.InProgress => 0,
        ProjectTotStatus.NotStarted => 1,
        ProjectTotStatus.NotKnown => 2,
        _ => 3
    };

    private IActionResult PermissionDenied(string actionDescription, string policy, int? projectId)
    {
        var userId = _userManager.GetUserId(User) ?? "anonymous";
        var roleClaims = User?.Claims
            .Where(c => c.Type == ClaimTypes.Role)
            .Select(c => c.Value)
            .ToArray() ?? Array.Empty<string>();

        _logger.LogWarning(
            "User {UserId} ({UserName}) lacks policy {Policy} when attempting to {Action}. Roles: {Roles}",
            userId,
            User?.Identity?.Name ?? "unknown",
            policy,
            actionDescription,
            roleClaims.Length == 0 ? "(none)" : string.Join(", ", roleClaims));

        // Policy names and role lists stay in the server log; the user gets a plain message.
        TempData["ToastError"] = $"You do not have permission to {actionDescription}.";

        return RedirectToPage(new
        {
            TotStatusFilter,
            RequestStateFilter,
            SearchTerm,
            Show,
            OnlyPending,
            RequiresTotOnly,
            MetCompletedOnly,
            CompletedFrom = DayValue(CompletedFrom),
            CompletedTo = DayValue(CompletedTo),
            SelectedProjectId = projectId ?? SelectedProjectId,
            ViewMode
        });
    }

    private async Task PopulatePermissionsAsync()
    {
        var submitResult = await _authorizationService.AuthorizeAsync(User, null, ProjectOfficeReportsPolicies.ManageTotTracker);
        CanSubmit = submitResult.Succeeded;

        var approveResult = await _authorizationService.AuthorizeAsync(User, null, ProjectOfficeReportsPolicies.ApproveTotTracker);
        CanApprove = approveResult.Succeeded;
    }

    private string? CurrentUserId()
        => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? _userManager.GetUserId(User);
}
