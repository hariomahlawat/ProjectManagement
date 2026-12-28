using System.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectManagement.Contracts.Activities;
using ProjectManagement.Models;
using ProjectManagement.Models.Activities;
using ProjectManagement.Pages.Activities;
using ProjectManagement.Services.Activities;
using Xunit;

namespace ProjectManagement.Tests.Activities;

public sealed class ActivityIndexPageTests
{
    [Fact]
    public async Task OnGetAsync_BuildsViewModelWithManagerPermissions()
    {
        var now = DateTimeOffset.UtcNow;
        var result = new ActivityListResult(new List<ActivityListItem>
        {
            new ActivityListItem(
                Id: 1,
                Title: "Engagement A",
                ActivityTypeName: "Briefing",
                ActivityTypeId: 1,
                Location: "HQ",
                RemarksPreview: "Executive briefing with stakeholders.",
                ScheduledStartUtc: now.AddDays(1),
                ScheduledEndUtc: now.AddDays(1).AddHours(2),
                CreatedAtUtc: now.AddDays(-2),
                CreatedByUserId: "user-1",
                CreatedByDisplayName: "Avery Manager",
                CreatedByEmail: "avery@example.test",
                AttachmentCount: 3,
                PdfAttachmentCount: 1,
                DocumentAttachmentCount: 1,
                PhotoAttachmentCount: 1,
                VideoAttachmentCount: 1,
                MediaPreviews: new[]
                {
                    new ActivityMediaPreview(
                        AttachmentId: 10,
                        FileName: "briefing-photo.jpg",
                        ContentType: "image/jpeg",
                        MediaKind: "Photo",
                        StorageKey: "activities/1/briefing-photo.jpg",
                        SizeBytes: 2048)
                },
                HasPendingDelete: false)
        }, 1, 1, 25, ActivityListSort.ScheduledStart, true);

        var activityService = new StubActivityService(result);
        var typeService = new StubActivityTypeService(new List<ActivityType>
        {
            new() { Id = 1, Name = "Briefing", CreatedByUserId = "seed" }
        });
        var exportService = new StubActivityExportService();
        var deleteRequestService = new StubActivityDeleteRequestService();

        var services = new ServiceCollection().BuildServiceProvider();
        var user = new ApplicationUser { Id = "user-1", UserName = "manager" };
        using var userManager = new StubUserManager(user, services, "Admin");

        var page = new IndexModel(activityService, typeService, exportService, deleteRequestService, userManager);
        ConfigurePage(page, CreatePrincipal("user-1", new[] { new Claim(ClaimTypes.Role, "Admin") }));

        var actionResult = await page.OnGetAsync(CancellationToken.None);

        Assert.IsType<PageResult>(actionResult);
        Assert.NotNull(page.ViewModel);
        Assert.True(page.CanCreateActivities);
        Assert.True(page.CanExportActivities);
        var row = Assert.Single(page.ViewModel!.Rows);
        Assert.True(row.CanEdit);
        Assert.True(row.CanDelete);
        Assert.Equal("Engagement A", row.Title);
        Assert.Equal("Briefing", row.ActivityType);
        Assert.Equal(3, row.AttachmentCount);
    }

    [Fact]
    public async Task OnGetAsync_AllowsProjectOfficerToManage()
    {
        var now = DateTimeOffset.UtcNow;
        var result = new ActivityListResult(new List<ActivityListItem>
        {
            new ActivityListItem(
                Id: 5,
                Title: "Stakeholder Sync",
                ActivityTypeName: "Briefing",
                ActivityTypeId: 3,
                Location: "HQ",
                RemarksPreview: "Coordinate stakeholder updates.",
                ScheduledStartUtc: now.AddDays(3),
                ScheduledEndUtc: null,
                CreatedAtUtc: now.AddDays(-1),
                CreatedByUserId: "po-user",
                CreatedByDisplayName: "Poppy Officer",
                CreatedByEmail: "poppy@example.test",
                AttachmentCount: 2,
                PdfAttachmentCount: 0,
                DocumentAttachmentCount: 0,
                PhotoAttachmentCount: 1,
                VideoAttachmentCount: 1,
                MediaPreviews: Array.Empty<ActivityMediaPreview>(),
                HasPendingDelete: false)
        }, 1, 1, 25, ActivityListSort.ScheduledStart, true);

        var activityService = new StubActivityService(result);
        var typeService = new StubActivityTypeService(new List<ActivityType>
        {
            new() { Id = 3, Name = "Briefing", CreatedByUserId = "seed" }
        });
        var exportService = new StubActivityExportService();
        var deleteRequestService = new StubActivityDeleteRequestService();

        var services = new ServiceCollection().BuildServiceProvider();
        var user = new ApplicationUser { Id = "po-user", UserName = "projectofficer" };
        using var userManager = new StubUserManager(user, services, "Project Officer");

        var page = new IndexModel(activityService, typeService, exportService, deleteRequestService, userManager);
        ConfigurePage(page, CreatePrincipal("po-user", new[] { new Claim(ClaimTypes.Role, "Project Officer") }));

        var actionResult = await page.OnGetAsync(CancellationToken.None);

        Assert.IsType<PageResult>(actionResult);
        Assert.NotNull(page.ViewModel);
        Assert.True(page.CanCreateActivities);
        var row = Assert.Single(page.ViewModel!.Rows);
        Assert.True(row.CanEdit);
        Assert.True(row.CanDelete);
    }

    [Fact]
    public async Task OnGetAsync_DisablesManagementForOtherUser()
    {
        var now = DateTimeOffset.UtcNow;
        var result = new ActivityListResult(new List<ActivityListItem>
        {
            new ActivityListItem(
                Id: 2,
                Title: "Workshop",
                ActivityTypeName: "Training",
                ActivityTypeId: 2,
                Location: null,
                RemarksPreview: null,
                ScheduledStartUtc: now.AddDays(2),
                ScheduledEndUtc: null,
                CreatedAtUtc: now.AddDays(-3),
                CreatedByUserId: "owner-2",
                CreatedByDisplayName: "Olivia Owner",
                CreatedByEmail: "olivia@example.test",
                AttachmentCount: 1,
                PdfAttachmentCount: 0,
                DocumentAttachmentCount: 0,
                PhotoAttachmentCount: 1,
                VideoAttachmentCount: 0,
                MediaPreviews: Array.Empty<ActivityMediaPreview>(),
                HasPendingDelete: false)
        }, 1, 1, 25, ActivityListSort.ScheduledStart, true);

        var activityService = new StubActivityService(result);
        var typeService = new StubActivityTypeService(new List<ActivityType>
        {
            new() { Id = 2, Name = "Training", CreatedByUserId = "seed" }
        });
        var exportService = new StubActivityExportService();
        var deleteRequestService = new StubActivityDeleteRequestService();

        var services = new ServiceCollection().BuildServiceProvider();
        var user = new ApplicationUser { Id = "viewer-1", UserName = "viewer" };
        using var userManager = new StubUserManager(user, services);

        var page = new IndexModel(activityService, typeService, exportService, deleteRequestService, userManager);
        ConfigurePage(page, CreatePrincipal("viewer-1", null));

        var actionResult = await page.OnGetAsync(CancellationToken.None);

        Assert.IsType<PageResult>(actionResult);
        Assert.NotNull(page.ViewModel);
        Assert.False(page.CanCreateActivities);
        var row = Assert.Single(page.ViewModel!.Rows);
        Assert.False(row.CanEdit);
        Assert.False(row.CanDelete);
    }


    [Fact]
    public async Task OnGetAsync_LegacyMissingDateRecordStillBuildsViewModel()
    {
        // SECTION: Arrange a legacy activity row without scheduled dates.
        var now = DateTimeOffset.UtcNow;
        var result = new ActivityListResult(new List<ActivityListItem>
        {
            new ActivityListItem(
                Id: 9,
                Title: "Legacy Activity",
                ActivityTypeName: "Misc",
                ActivityTypeId: 6,
                Location: null,
                RemarksPreview: null,
                ScheduledStartUtc: null,
                ScheduledEndUtc: null,
                CreatedAtUtc: now.AddDays(-5),
                CreatedByUserId: "legacy-owner",
                CreatedByDisplayName: "Legacy Owner",
                CreatedByEmail: "legacy@example.test",
                AttachmentCount: 0,
                PdfAttachmentCount: 0,
                DocumentAttachmentCount: 0,
                PhotoAttachmentCount: 0,
                VideoAttachmentCount: 0,
                MediaPreviews: Array.Empty<ActivityMediaPreview>(),
                HasPendingDelete: false)
        }, 1, 1, 25, ActivityListSort.ScheduledStart, true);

        var activityService = new StubActivityService(result);
        var typeService = new StubActivityTypeService(new List<ActivityType>
        {
            new() { Id = 6, Name = "Misc", CreatedByUserId = "seed" }
        });
        var exportService = new StubActivityExportService();
        var deleteRequestService = new StubActivityDeleteRequestService();

        var services = new ServiceCollection().BuildServiceProvider();
        var user = new ApplicationUser { Id = "legacy-owner", UserName = "legacy" };
        using var userManager = new StubUserManager(user, services, "Admin");

        var page = new IndexModel(activityService, typeService, exportService, deleteRequestService, userManager);
        ConfigurePage(page, CreatePrincipal("legacy-owner", new[] { new Claim(ClaimTypes.Role, "Admin") }));

        // SECTION: Act and assert the index can present the legacy row safely.
        var actionResult = await page.OnGetAsync(CancellationToken.None);

        Assert.IsType<PageResult>(actionResult);
        var row = Assert.Single(page.ViewModel!.Rows);
        Assert.Equal("Legacy Activity", row.Title);
        Assert.Null(row.ScheduledStartUtc);
        Assert.NotEmpty(page.ViewModel.Groups);
    }

    [Fact]
    public async Task OnGetAsync_IgnoresStaleAttachmentTypeWhenBuildingMediaFilterRequest()
    {
        // SECTION: Arrange a stale legacy AttachmentType query value alongside the redesigned media filter.
        var activityService = new StubActivityService(new ActivityListResult(Array.Empty<ActivityListItem>(), 0, 1, 25, ActivityListSort.ScheduledStart, true));
        var typeService = new StubActivityTypeService(Array.Empty<ActivityType>());
        var exportService = new StubActivityExportService();
        var deleteRequestService = new StubActivityDeleteRequestService();

        var services = new ServiceCollection().BuildServiceProvider();
        var user = new ApplicationUser { Id = "viewer", UserName = "viewer" };
        using var userManager = new StubUserManager(user, services);

        var page = new IndexModel(activityService, typeService, exportService, deleteRequestService, userManager)
        {
            AttachmentType = ActivityAttachmentTypeFilter.Photo,
            MediaFilter = ActivityMediaFilter.WithMedia
        };
        ConfigurePage(page, CreatePrincipal("viewer", null));

        // SECTION: Act and assert only ActivityMediaFilter scopes the index request.
        await page.OnGetAsync(CancellationToken.None);

        Assert.NotNull(activityService.LastListRequest);
        Assert.Equal(ActivityAttachmentTypeFilter.Any, activityService.LastListRequest!.AttachmentType);
        Assert.Equal(ActivityMediaFilter.WithMedia, activityService.LastListRequest.MediaFilter);
        Assert.False(page.BuildRoute().ContainsKey("AttachmentType"));
    }

    [Fact]
    public async Task OnPostExportAsync_UsesFiltersAndReturnsFile()
    {
        var activityService = new StubActivityService(new ActivityListResult(Array.Empty<ActivityListItem>(), 0, 1, 25, ActivityListSort.ScheduledStart, true));
        var typeService = new StubActivityTypeService(Array.Empty<ActivityType>());
        var exportFile = new ActivityExportResult("MiscActivities_20240101_1200.xlsx", ActivityExportService.ExcelContentType, new byte[] { 0x01, 0x02 });
        var exportService = new StubActivityExportService(exportFile);
        var deleteRequestService = new StubActivityDeleteRequestService();

        var services = new ServiceCollection().BuildServiceProvider();
        var user = new ApplicationUser { Id = "viewer", UserName = "viewer" };
        using var userManager = new StubUserManager(user, services);

        var page = new IndexModel(activityService, typeService, exportService, deleteRequestService, userManager)
        {
            SortBy = ActivityListSort.Title,
            SortDir = "asc",
            FromDate = new DateOnly(2024, 1, 1),
            ToDate = new DateOnly(2024, 1, 31),
            ActivityTypeId = 7,
            AttachmentType = ActivityAttachmentTypeFilter.Photo,
            MediaFilter = ActivityMediaFilter.Photos
        };
        ConfigurePage(page, CreatePrincipal("viewer", null));

        var result = await page.OnPostExportAsync(CancellationToken.None);

        var fileResult = Assert.IsType<FileContentResult>(result);
        Assert.Equal(exportFile.ContentType, fileResult.ContentType);
        Assert.Equal(exportFile.FileName, fileResult.FileDownloadName);
        Assert.Equal(exportFile.Content, fileResult.FileContents);

        Assert.NotNull(exportService.LastRequest);
        var request = exportService.LastRequest!;
        Assert.Equal(ActivityListSort.Title, request.Sort);
        Assert.False(request.SortDescending);
        Assert.Equal(new DateOnly(2024, 1, 1), request.FromDate);
        Assert.Equal(new DateOnly(2024, 1, 31), request.ToDate);
        Assert.Equal(7, request.ActivityTypeId);
        Assert.Equal(ActivityAttachmentTypeFilter.Any, request.AttachmentType);
        Assert.Equal(ActivityMediaFilter.Photos, request.MediaFilter);
    }

    [Fact]
    public async Task OnPostExportAsync_ShowsToastWhenNoResults()
    {
        var activityService = new StubActivityService(new ActivityListResult(Array.Empty<ActivityListItem>(), 0, 1, 25, ActivityListSort.ScheduledStart, true));
        var typeService = new StubActivityTypeService(Array.Empty<ActivityType>());
        var exportService = new StubActivityExportService(null);
        var deleteRequestService = new StubActivityDeleteRequestService();

        var services = new ServiceCollection().BuildServiceProvider();
        var user = new ApplicationUser { Id = "viewer", UserName = "viewer" };
        using var userManager = new StubUserManager(user, services);

        var page = new IndexModel(activityService, typeService, exportService, deleteRequestService, userManager);
        ConfigurePage(page, CreatePrincipal("viewer", null));

        var result = await page.OnPostExportAsync(CancellationToken.None);

        Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("No activities match the selected filters.", page.TempData?["ToastMessage"]);
    }


    [Fact]
    public void FilterMarkup_AppliesFiltersTogether_AndOnlyTheSortOnChange()
    {
        // SECTION: Arrange
        var pageMarkup = ReadRepoFile("Pages", "Activities", "Index.cshtml");

        // SECTION: Assert
        string Element(string field) => Regex.Match(pageMarkup,
            $"<(?:input|select)\\b[^>]*asp-for=\"{field}\"[^>]*>").Value;

        // The sort sits on the result line, outside the filter row, and applies at once.
        var sort = Regex.Match(pageMarkup, "<select\\b[^>]*asp-for=\"SortBy\"[^>]*>").Value;
        Assert.NotEmpty(sort);
        Assert.Contains("data-activities-autosubmit", sort, StringComparison.Ordinal);

        // The filters wait for Apply, as on Visits.
        foreach (var field in new[] { "Search", "ActivityTypeId", "FromDate", "ToDate", "MediaFilter" })
        {
            var element = Element(field);
            Assert.NotEmpty(element);
            Assert.DoesNotContain("data-activities-autosubmit", element, StringComparison.Ordinal);
            if (field is "FromDate" or "ToDate")
            {
                Assert.Contains("type=\"date\"", element, StringComparison.Ordinal);
            }
        }
        Assert.Contains("<button type=\"submit\" class=\"btn btn-primary\">Apply</button>", pageMarkup, StringComparison.Ordinal);
    }

    private static IndexModel CreateListPage(ActivityListResult result, out StubActivityService activityService, StubActivityDeleteRequestService? deleteRequests = null)
    {
        activityService = new StubActivityService(result);
        var typeService = new StubActivityTypeService(new List<ActivityType> { new() { Id = 1, Name = "Briefing", CreatedByUserId = "seed" } });
        var services = new ServiceCollection().BuildServiceProvider();
        var userManager = new StubUserManager(new ApplicationUser { Id = "user-1", UserName = "manager" }, services, "Admin");
        var page = new IndexModel(activityService, typeService, new StubActivityExportService(), deleteRequests ?? new StubActivityDeleteRequestService(), userManager);
        ConfigurePage(page, CreatePrincipal("user-1", new[] { new Claim(ClaimTypes.Role, "Admin") }));
        return page;
    }

    private static ActivityListResult NoRowsOf(int total, int page, int pageSize)
        => new(new List<ActivityListItem>(), total, page, pageSize, ActivityListSort.ScheduledStart, true);

    [Fact]
    public async Task OnGetAsync_PagePastTheEnd_OpensTheLastPageThatExists()
    {
        // 60 activities at 25 a page is three pages; an old link asks for the fifth.
        var page = CreateListPage(NoRowsOf(60, 5, 25), out _);
        page.Page = 5;
        page.Search = "sim";

        var result = await page.OnGetAsync(CancellationToken.None);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.Equal("3", redirect.RouteValues![IndexModel.PageNumberKey]);
        Assert.Equal("sim", redirect.RouteValues["Search"]);
        Assert.False(redirect.RouteValues.ContainsKey("page"));
    }

    [Fact]
    public async Task OnGetAsync_NothingRecorded_ShowsThePageAndDoesNotRedirect()
    {
        var page = CreateListPage(NoRowsOf(0, 1, 25), out _);
        page.Page = 4;

        var result = await page.OnGetAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Equal(0, page.ViewModel!.TotalCount);
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(-3)]
    public async Task OnGetAsync_KeepsATypedPageNumberWhereTheRowOffsetCannotOverflow(int typed)
    {
        var page = CreateListPage(NoRowsOf(0, 1, 100), out var service);
        page.Page = typed;
        page.PageSize = 100;

        await page.OnGetAsync(CancellationToken.None);

        var asked = service.LastListRequest!.Page;
        Assert.InRange(asked, 1, 1_000_000);
        // (page - 1) * pageSize must stay inside an int.
        Assert.True((long)(asked - 1) * 100 <= int.MaxValue);
    }

    [Fact]
    public void BuildRoute_CarriesEveryFilter_SoAChipCanDropOnlyItsOwn()
    {
        var page = CreateListPage(NoRowsOf(0, 1, 25), out _);
        page.Page = 3;
        page.Search = "sim";
        page.ActivityTypeId = 1;
        page.FromDate = new DateOnly(2026, 1, 1);
        page.MediaFilter = ActivityMediaFilter.WithMedia;
        page.UpToNow = true;

        var route = page.BuildRoute(page: 1);

        Assert.Equal("1", route[IndexModel.PageNumberKey]);
        Assert.Equal("sim", route["Search"]);
        Assert.Equal("1", route["ActivityTypeId"]);
        Assert.Equal("2026-01-01", route["FromDate"]);
        Assert.Equal("WithMedia", route["MediaFilter"]);
        Assert.Equal("true", route["UpToNow"]);
        Assert.False(route.ContainsKey("ToDate"));
        Assert.False(route.ContainsKey("Page"));

        // What a chip's link does: the same route without one key.
        route.Remove("FromDate");
        Assert.Equal(new[] { "ActivityTypeId", "MediaFilter", "PageNumber", "PageSize", "Search", "SortBy", "SortDir", "UpToNow", "View" },
            route.Keys.OrderBy(key => key, StringComparer.Ordinal));
    }

    [Fact]
    public async Task RequestDelete_FromTheActivityPage_StaysOnThatPage()
    {
        var page = CreateListPage(NoRowsOf(0, 1, 25), out _);

        var result = await page.OnPostRequestDeleteAsync(12, CancellationToken.None, fromActivity: true);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Details", redirect.PageName);
        Assert.Equal(12, redirect.RouteValues!["id"]);
    }

    [Fact]
    public async Task RequestDelete_ForAnActivityThatIsGone_ReturnsToTheListWithTheMessage()
    {
        // Its own page would answer "not found" and the message would be lost.
        var deleteRequests = new StubActivityDeleteRequestService { Throws = new KeyNotFoundException() };
        var page = CreateListPage(NoRowsOf(0, 1, 25), out _, deleteRequests);

        var result = await page.OnPostRequestDeleteAsync(12, CancellationToken.None, fromActivity: true);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.StartsWith("/Activities/Index", redirect.Url, StringComparison.Ordinal);
        Assert.Contains("could not be found", page.TempData.Values.OfType<string>().FirstOrDefault(value => value.Contains("could not be found")) ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void PageNumber_IsNotSentUnderTheRazorPageRouteKey()
    {
        // "page" names the Razor page in route values, so a page number sent as "Page" is
        // dropped from every link and never binds. It travels as "PageNumber", as on Visits.
        var property = typeof(IndexModel).GetProperty(nameof(IndexModel.Page), System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)!;
        var bind = (BindPropertyAttribute)Attribute.GetCustomAttribute(property, typeof(BindPropertyAttribute))!;
        Assert.Equal("PageNumber", bind.Name);
        Assert.True(bind.SupportsGet);

        var source = ReadRepoFile("Pages", "Activities", "Index.cshtml.cs");
        Assert.Contains("[PageNumberKey] = (page ?? Page)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("[\"Page\"]", source, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"Page\"", ReadRepoFile("Pages", "Activities", "Index.cshtml"), StringComparison.Ordinal);
    }

    [Fact]
    public void ActivitiesScript_BindsAutoSubmitOnlyToExplicitOptInFields()
    {
        // SECTION: Arrange
        var script = ReadRepoFile("wwwroot", "js", "pages", "activities-index.js");

        // SECTION: Assert
        Assert.Contains("querySelectorAll('[data-activities-autosubmit]')", script, StringComparison.Ordinal);
        Assert.Contains("control.addEventListener('change'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("input[name=\"FromDate\"]", script, StringComparison.Ordinal);
        Assert.DoesNotContain("input[name=\"ToDate\"]", script, StringComparison.Ordinal);
    }

    private static ClaimsPrincipal CreatePrincipal(string userId, IEnumerable<Claim>? additionalClaims)
    {
        var identityClaims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId)
        };

        if (additionalClaims is not null)
        {
            identityClaims.AddRange(additionalClaims);
        }

        return new ClaimsPrincipal(new ClaimsIdentity(identityClaims, "TestAuth"));
    }

    private static void ConfigurePage(IndexModel page, ClaimsPrincipal user)
    {
        var httpContext = new DefaultHttpContext { User = user };
        var actionContext = new ActionContext(httpContext, new RouteData(), new PageActionDescriptor());

        page.PageContext = new PageContext(actionContext)
        {
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        };

        page.TempData = new TempDataDictionary(httpContext, new DictionaryTempDataProvider());
    }


    private static string ReadRepoFile(params string[] relativePathParts)
    {
        // SECTION: Source assertions locate files from either repository-root or test-output working directories.
        var relativePath = Path.Combine(relativePathParts);
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Could not locate repository file {relativePath}.", relativePath);
    }

    private sealed class StubActivityService : IActivityService
    {
        private readonly ActivityListResult _result;

        public StubActivityService(ActivityListResult result)
        {
            _result = result;
        }

        public Task<Activity> CreateAsync(ActivityInput input, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<Activity> UpdateAsync(int activityId, ActivityInput input, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task DeleteAsync(int activityId, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<Activity?> GetAsync(int activityId, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<IReadOnlyList<Activity>> ListByTypeAsync(int activityTypeId, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public ActivityListRequest? LastListRequest { get; private set; }

        public Task<ActivityListResult> ListAsync(ActivityListRequest request, CancellationToken cancellationToken = default)
        {
            LastListRequest = request;
            return Task.FromResult(_result);
        }

        public Task<ActivityReviewSummaryResult> GetReviewSummaryAsync(ActivityListRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ActivityReviewSummaryResult(_result.TotalCount, 0, 0, 0, 0));

        public Task<IReadOnlyList<ActivityAttachmentMetadata>> GetAttachmentMetadataAsync(int activityId, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<ActivityAttachment> AddAttachmentAsync(int activityId, ActivityAttachmentUpload upload, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task RemoveAttachmentAsync(int attachmentId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class StubActivityTypeService : IActivityTypeService
    {
        private readonly IReadOnlyList<ActivityType> _types;

        public StubActivityTypeService(IReadOnlyList<ActivityType> types)
        {
            _types = types;
        }

        public Task<ActivityType> CreateAsync(ActivityTypeInput input, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<ActivityType> UpdateAsync(int activityTypeId, ActivityTypeInput input, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<IReadOnlyList<ActivityType>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult(_types);
    }

    private sealed class StubActivityExportService : IActivityExportService
    {
        private readonly ActivityExportResult? _result;

        public StubActivityExportService(ActivityExportResult? result = null)
        {
            _result = result;
        }

        public ActivityExportRequest? LastRequest { get; private set; }

        public Task<ActivityExportResult?> ExportAsync(ActivityExportRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(_result);
        }
    }

    private sealed class StubActivityDeleteRequestService : IActivityDeleteRequestService
    {
        public Exception? Throws { get; set; }

        public Task<int> RequestAsync(int activityId, string? reason, CancellationToken cancellationToken = default)
            => Throws is null ? Task.FromResult(0) : Task.FromException<int>(Throws);

        public Task ApproveAsync(int requestId, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task RejectAsync(int requestId, string? reason, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<IReadOnlyList<ActivityDeleteRequestSummary>> GetPendingAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ActivityDeleteRequestSummary>>(Array.Empty<ActivityDeleteRequestSummary>());
    }

    private sealed class StubUserManager : UserManager<ApplicationUser>
    {
        public StubUserManager(ApplicationUser user, IServiceProvider services, params string[] roles)
            : base(new StubUserStore(),
                   Microsoft.Extensions.Options.Options.Create(new IdentityOptions()),
                   new PasswordHasher<ApplicationUser>(),
                   Array.Empty<IUserValidator<ApplicationUser>>(),
                   Array.Empty<IPasswordValidator<ApplicationUser>>(),
                   new UpperInvariantLookupNormalizer(),
                   new IdentityErrorDescriber(),
                   services,
                   NullLogger<UserManager<ApplicationUser>>.Instance)
        {
            _user = user;
            _roles = new List<string>(roles);
        }

        private readonly ApplicationUser _user;
        private readonly IList<string> _roles;

        public override Task<ApplicationUser?> GetUserAsync(ClaimsPrincipal principal) => Task.FromResult<ApplicationUser?>(_user);

        public override Task<IList<string>> GetRolesAsync(ApplicationUser user) => Task.FromResult(_roles);
    }

    private sealed class StubUserStore : IUserStore<ApplicationUser>
    {
        public Task<IdentityResult> CreateAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);

        public Task<IdentityResult> DeleteAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);

        public Task<IdentityResult> UpdateAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);

        public void Dispose()
        {
        }

        public Task<ApplicationUser?> FindByIdAsync(string userId, CancellationToken cancellationToken) => Task.FromResult<ApplicationUser?>(null);

        public Task<ApplicationUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => Task.FromResult<ApplicationUser?>(null);

        public Task<string?> GetNormalizedUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(user.UserName);

        public Task<string> GetUserIdAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(user.Id!);

        public Task<string?> GetUserNameAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(user.UserName);

        public Task SetNormalizedUserNameAsync(ApplicationUser user, string? normalizedName, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SetUserNameAsync(ApplicationUser user, string? userName, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class DictionaryTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object?> LoadTempData(HttpContext context) => new Dictionary<string, object?>();

        public void SaveTempData(HttpContext context, IDictionary<string, object?> values)
        {
        }
    }
}
