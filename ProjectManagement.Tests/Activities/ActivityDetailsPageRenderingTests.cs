using ProjectManagement.Tests.Infrastructure;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectManagement.Contracts.Activities;
using ProjectManagement.Models.Activities;
using ProjectManagement.Pages.Activities;
using ProjectManagement.Services.Activities;
using ProjectManagement.ViewModels.Activities;
using Xunit;
using Activity = ProjectManagement.Models.Activities.Activity;

namespace ProjectManagement.Tests.Activities;

public sealed class ActivityDetailsPageRenderingTests
{
    private static readonly IServiceProvider Services = BuildServiceProvider();

    [Fact]
    public async Task DetailsPage_PhotosUseOneSharedViewer()
    {
        // SECTION: Arrange activity details with multiple photo attachments.
        var activity = new Activity
        {
            Id = 42,
            Title = "Stakeholder Workshop",
            Description = "Workshop summary",
            ActivityType = new ActivityType { Id = 7, Name = "Workshop", CreatedByUserId = "seed" },
            ActivityTypeId = 7,
            CreatedByUserId = "owner",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        var attachments = new[]
        {
            new ActivityAttachmentMetadata(123, "opening.jpg", "image/jpeg", 2048, "/files/opening.jpg", "/files/opening.jpg", "activities/42/opening.jpg", DateTimeOffset.UtcNow, "owner"),
            new ActivityAttachmentMetadata(456, "closing.png", "image/png", 4096, "/files/closing.png", "/files/closing.png", "activities/42/closing.png", DateTimeOffset.UtcNow, "owner")
        };

        var page = new DetailsModel(
            new StubActivityService(activity, attachments),
            NullLogger<DetailsModel>.Instance);

        var html = await RenderDetailsPageAsync(page, activity.Id);

        // SECTION: Assert photographs launch one shared, navigable viewer.
        Assert.Contains("data-media-viewer-items=\"activity-photos\"", html, StringComparison.Ordinal);
        Assert.Contains("data-media-viewer-key=\"photo-123\"", html, StringComparison.Ordinal);
        Assert.Contains("data-media-viewer-key=\"photo-456\"", html, StringComparison.Ordinal);
        Assert.Contains("data-media-viewer", html, StringComparison.Ordinal);
        // File names are for documents; a photo is shown without one.
        Assert.DoesNotContain(">opening.jpg<", html, StringComparison.Ordinal);
        Assert.DoesNotContain("photo-modal-123", html, StringComparison.Ordinal);
        Assert.DoesNotContain("photo-modal-456", html, StringComparison.Ordinal);
    }



    [Fact]
    public async Task DetailsPage_UsesInlineUrlsForMediaSourcesAndDownloadUrlsForLinks()
    {
        // SECTION: Arrange media attachments with distinct inline and download URLs.
        var activity = new Activity
        {
            Id = 84,
            Title = "Media Source Review",
            Description = "Verify rendering URLs",
            ActivityType = new ActivityType { Id = 7, Name = "Workshop", CreatedByUserId = "seed" },
            ActivityTypeId = 7,
            CreatedByUserId = "owner",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        var attachments = new[]
        {
            new ActivityAttachmentMetadata(12, "photo.jpg", "image/jpeg", 2048, "/download/photo.jpg", "/inline/photo.jpg", "activities/84/photo.jpg", DateTimeOffset.UtcNow, "owner"),
            new ActivityAttachmentMetadata(13, "clip.mp4", "video/mp4", 4096, "/download/clip.mp4", "/inline/clip.mp4", "activities/84/clip.mp4", DateTimeOffset.UtcNow, "owner")
        };

        var page = new DetailsModel(
            new StubActivityService(activity, attachments),
            NullLogger<DetailsModel>.Instance);

        // SECTION: Act and assert media elements stream inline while actions download files.
        var html = await RenderDetailsPageAsync(page, activity.Id);

        Assert.Contains("<img src=\"/inline/photo.jpg\"", html, StringComparison.Ordinal);
        Assert.Contains("<source src=\"/inline/clip.mp4\" type=\"video/mp4\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/download/photo.jpg\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/download/clip.mp4\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img src=\"/download/photo.jpg\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<source src=\"/download/clip.mp4\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ActivityCard_ShowsInlineThumbnails_AndDoesNotLinkToTheFiles()
    {
        // SECTION: Arrange card media with distinct thumbnail and download URLs.
        var row = new ActivityListRowViewModel(
            90,
            "Card Media Review",
            "Workshop",
            "Main Hall",
            "Review card media rendering.",
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddHours(1),
            DateTimeOffset.UtcNow,
            "Owner",
            "owner@example.com",
            2,
            1,
            1,
            1,
            0,
            new[]
            {
                new ActivityMediaPreviewViewModel(1, "thumb.jpg", "image/jpeg", "Photo", "/inline/thumb.jpg", "/download/thumb.jpg", 1024),
                new ActivityMediaPreviewViewModel(2, "brief.pdf", "application/pdf", "PDF", null, "/download/brief.pdf", 2048)
            },
            HasPendingDelete: false,
            CanEdit: true,
            CanDelete: true);

        // SECTION: Act and assert card thumbnails and file links use the correct URL intent.
        var html = await RenderActivityCardAsync(row);

        Assert.Contains("<img src=\"/inline/thumb.jpg\"", html, StringComparison.Ordinal);
        // The whole card opens the activity; the files themselves are on the activity page.
        Assert.DoesNotContain("href=\"/download/", html, StringComparison.Ordinal);
        Assert.Contains("brief.pdf", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img src=\"/download/thumb.jpg\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DetailsPage_LegacyMissingDateRecordStillRenders()
    {
        // SECTION: Arrange a legacy activity without scheduled dates.
        var activity = new Activity
        {
            Id = 77,
            Title = "Legacy Missing Date",
            Description = null,
            ActivityType = new ActivityType { Id = 6, Name = "Misc", CreatedByUserId = "seed" },
            ActivityTypeId = 6,
            ScheduledStartUtc = null,
            ScheduledEndUtc = null,
            CreatedByUserId = "owner",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        var page = new DetailsModel(
            new StubActivityService(activity, Array.Empty<ActivityAttachmentMetadata>()),
            NullLogger<DetailsModel>.Instance);

        // SECTION: Act and assert the details view renders date placeholders safely.
        var html = await RenderDetailsPageAsync(page, activity.Id);

        Assert.Contains("Legacy Missing Date", html, StringComparison.Ordinal);
        Assert.Contains("<i class=\"bi bi-calendar3\"", html, StringComparison.Ordinal);
        Assert.Contains("—", html, StringComparison.Ordinal);
    }

    private static async Task<string> RenderDetailsPageAsync(DetailsModel page, int activityId)
    {
        // SECTION: Populate the Razor PageModel before rendering the details view.
        using var scope = Services.CreateScope();
        var provider = scope.ServiceProvider;
        var httpContext = new DefaultHttpContext { RequestServices = provider };
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "owner")
        }, "Test"));

        RazorPageTestRouting.EnableEndpointRouting(httpContext);
        var routeData = new RouteData();
        routeData.Values["page"] = "/Activities/Details";
        var descriptor = new PageActionDescriptor
        {
            ViewEnginePath = "/Activities/Details",
            RelativePath = "/Pages/Activities/Details.cshtml"
        };
        descriptor.RouteValues["page"] = "/Activities/Details";
        var actionContext = new ActionContext(httpContext, routeData, descriptor);
        page.PageContext = new PageContext(actionContext);
        page.TempData = new TempDataDictionary(httpContext, provider.GetRequiredService<ITempDataProvider>());

        var result = await page.OnGetAsync(activityId, CancellationToken.None);
        Assert.IsType<PageResult>(result);

        var viewEngine = provider.GetRequiredService<IRazorViewEngine>();
        var viewResult = viewEngine.GetView(executingFilePath: null, viewPath: "/Pages/Activities/Details.cshtml", isMainPage: false);
        if (!viewResult.Success)
        {
            throw new InvalidOperationException("Unable to locate Activities details page view.");
        }

        await using var writer = new StringWriter();
        var viewData = new ViewDataDictionary<DetailsModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        {
            Model = page
        };
        page.PageContext.ViewData = viewData;
        var viewContext = new ViewContext(actionContext, viewResult.View, viewData, page.TempData, writer, new HtmlHelperOptions());
        if (viewResult.View is RazorView razorView && razorView.RazorPage is Page razorPage)
        {
            razorPage.PageContext = page.PageContext;
        }

        await viewResult.View.RenderAsync(viewContext);
        return writer.ToString();
    }


    private static async Task<string> RenderActivityCardAsync(ActivityListRowViewModel row)
    {
        // SECTION: Render the activity card partial with MVC services.
        using var scope = Services.CreateScope();
        var provider = scope.ServiceProvider;
        var httpContext = new DefaultHttpContext { RequestServices = provider };
        RazorPageTestRouting.EnableEndpointRouting(httpContext);
        var routeData = new RouteData();
        routeData.Values["page"] = "/Activities/Details";
        var descriptor = new PageActionDescriptor
        {
            ViewEnginePath = "/Activities/Details",
            RelativePath = "/Pages/Activities/Details.cshtml"
        };
        descriptor.RouteValues["page"] = "/Activities/Details";
        var actionContext = new ActionContext(httpContext, routeData, descriptor);

        var viewEngine = provider.GetRequiredService<IRazorViewEngine>();
        var viewResult = viewEngine.GetView(executingFilePath: null, viewPath: "/Pages/Activities/_ActivityCard.cshtml", isMainPage: false);
        if (!viewResult.Success)
        {
            throw new InvalidOperationException("Unable to locate Activities card partial view.");
        }

        await using var writer = new StringWriter();
        var tempData = new TempDataDictionary(httpContext, provider.GetRequiredService<ITempDataProvider>());
        var viewData = new ViewDataDictionary<ActivityListRowViewModel>(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        {
            Model = row
        };
        var viewContext = new ViewContext(actionContext, viewResult.View, viewData, tempData, writer, new HtmlHelperOptions());

        await viewResult.View.RenderAsync(viewContext);
        return writer.ToString();
    }

    private static IServiceProvider BuildServiceProvider()
    {
        // SECTION: Minimal MVC services required to render Razor Pages in tests.
        var contentRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var webRoot = Path.Combine(contentRoot, "wwwroot");
        var environment = new TestWebHostEnvironment
        {
            ApplicationName = typeof(Program).Assembly.GetName().Name!,
            ContentRootPath = contentRoot,
            WebRootPath = webRoot,
            ContentRootFileProvider = new PhysicalFileProvider(contentRoot),
            WebRootFileProvider = Directory.Exists(webRoot) ? new PhysicalFileProvider(webRoot) : new NullFileProvider(),
            EnvironmentName = Environments.Development
        };

        var services = new ServiceCollection();
        var diagnosticListener = new DiagnosticListener("Microsoft.AspNetCore");
        services.AddSingleton<DiagnosticListener>(diagnosticListener);
        services.AddSingleton<DiagnosticSource>(diagnosticListener);
        services.AddSingleton<IWebHostEnvironment>(environment);
        services.AddSingleton<IHostEnvironment>(environment);
        services.AddLogging();
        services.AddRouting();
        services.AddRazorPages();
        services.AddControllersWithViews();
        RazorPageTestRouting.AddPageEndpoints(services);
        return services.BuildServiceProvider();
    }

    private sealed class StubActivityService : IActivityService
    {
        private readonly Activity _activity;
        private readonly IReadOnlyList<ActivityAttachmentMetadata> _attachments;

        public StubActivityService(Activity activity, IReadOnlyList<ActivityAttachmentMetadata> attachments)
        {
            _activity = activity;
            _attachments = attachments;
        }

        public Task<Activity?> GetAsync(int activityId, CancellationToken cancellationToken = default) => Task.FromResult<Activity?>(_activity);

        public Task<IReadOnlyList<ActivityAttachmentMetadata>> GetAttachmentMetadataAsync(int activityId, CancellationToken cancellationToken = default) => Task.FromResult(_attachments);

        public Task<Activity> CreateAsync(ActivityInput input, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Activity> UpdateAsync(int activityId, ActivityInput input, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteAsync(int activityId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Activity>> ListByTypeAsync(int activityTypeId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ActivityListResult> ListAsync(ActivityListRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ActivityReviewSummaryResult> GetReviewSummaryAsync(ActivityListRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ActivityAttachment> AddAttachmentAsync(int activityId, ActivityAttachmentUpload upload, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RemoveAttachmentAsync(int attachmentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class StubActivityAttachmentManager : IActivityAttachmentManager
    {
        public Task<ActivityAttachment> AddAsync(Activity activity, ActivityAttachmentUpload upload, string userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RemoveAsync(ActivityAttachment attachment, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RemoveAllAsync(Activity activity, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IReadOnlyList<ActivityAttachmentMetadata> CreateMetadata(Activity activity) => Array.Empty<ActivityAttachmentMetadata>();
    }

    private sealed class TestWebHostEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
