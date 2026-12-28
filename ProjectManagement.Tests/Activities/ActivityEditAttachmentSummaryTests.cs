using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectManagement.Contracts.Activities;
using ProjectManagement.Models.Activities;
using ProjectManagement.Pages.Activities;
using ProjectManagement.Services.Activities;
using Xunit;

namespace ProjectManagement.Tests.Activities;

/// <summary>
/// The edit form says what is already attached. That summary is built from the activity the
/// handler loaded and checked, whenever the form is shown, and never for a user who was refused.
/// </summary>
public sealed class ActivityEditAttachmentSummaryTests
{
    [Fact]
    public async Task OpeningTheForm_SaysWhatIsAttached_AndReadsTheActivityOnce()
    {
        var service = new OneActivity();
        var page = CreatePage(service, "Admin");

        var result = await RunAsync(page, () => page.OnGetAsync(5, CancellationToken.None));

        Assert.IsType<PageResult>(result);
        Assert.Equal("Saved title", page.SavedTitle);
        Assert.Equal(3, page.ExistingAttachmentCount);
        Assert.Equal(2, page.ExistingPhotoCount);
        // No photo library in this test, so there are no small copies to show: the counts stand alone.
        Assert.Empty(page.ExistingPhotoThumbnails);
        Assert.Equal(1, service.Reads);
    }

    [Fact]
    public async Task RefusedSave_KeepsTheSavedTitle_AndReadsTheActivityOnce()
    {
        var service = new OneActivity();
        var page = CreatePage(service, "Admin");
        page.Input = new EditModel.InputModel
        {
            Id = 5,
            Title = "Typed title",
            ActivityTypeId = 1,
            ScheduledStart = new DateTime(2026, 6, 14),
            Files = new List<IFormFile> { new FormFile(Stream.Null, 0, 0, "Input.Files", "empty.pdf") { Headers = new HeaderDictionary(), ContentType = "application/pdf" } }
        };

        var result = await RunAsync(page, () => page.OnPostAsync(5, CancellationToken.None));

        Assert.IsType<PageResult>(result);
        Assert.Equal("Saved title", page.SavedTitle);
        Assert.Equal(3, page.ExistingAttachmentCount);
        Assert.Equal(1, service.Reads);
    }

    [Fact]
    public async Task UserWhoMayNotManage_IsRefused_AndGetsNoSummary()
    {
        var page = CreatePage(new OneActivity(), role: null);

        var result = await RunAsync(page, () => page.OnGetAsync(5, CancellationToken.None));

        Assert.IsType<ForbidResult>(result);
        Assert.Null(page.SavedTitle);
        Assert.Equal(0, page.ExistingPhotoCount);
    }

    [Fact]
    public async Task NewActivity_HasNoSummary()
    {
        var page = CreatePage(new OneActivity(), "Admin");

        var result = await RunAsync(page, () => page.OnGetAsync(null, CancellationToken.None));

        Assert.IsType<PageResult>(result);
        Assert.Null(page.SavedTitle);
        Assert.Equal(0, page.ExistingAttachmentCount);
    }

    [Theory]
    [InlineData(null, "save", "./Details", 77)]
    [InlineData(5, "save", "./Details", 5)]
    [InlineData(null, "save-add-another", "./Edit", null)]
    public async Task Save_OpensTheActivity_AndSaveAndAddAnotherReturnsToAnEmptyForm(int? id, string mode, string expectedPage, int? expectedId)
    {
        var page = CreatePage(new OneActivity(), "Admin");
        page.SaveMode = mode;
        page.Input = new EditModel.InputModel
        {
            Id = id,
            Title = "Typed title",
            ActivityTypeId = 1,
            ScheduledStart = new DateTime(2026, 6, 14)
        };

        var result = await RunAsync(page, () => page.OnPostAsync(id, CancellationToken.None));

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal(expectedPage, redirect.PageName);
        if (expectedId is null)
        {
            Assert.True(redirect.RouteValues is null || !redirect.RouteValues.ContainsKey("id"));
        }
        else
        {
            Assert.Equal(expectedId, redirect.RouteValues!["id"]);
        }
    }

    // Runs a handler the way the framework does: through the page's own filter.
    private static async Task<IActionResult?> RunAsync(EditModel page, Func<Task<IActionResult>> handler)
    {
        var filters = new List<IFilterMetadata>();
        var executing = new PageHandlerExecutingContext(page.PageContext, filters, handlerMethod: null, new Dictionary<string, object?>(), page);
        IActionResult? result = null;

        await page.OnPageHandlerExecutionAsync(executing, async () =>
        {
            result = await handler();
            return new PageHandlerExecutedContext(page.PageContext, filters, handlerMethod: null, page) { Result = result };
        });

        return result;
    }

    private static EditModel CreatePage(IActivityService service, string? role)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "someone-else") };
        if (role is not null)
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
        }

        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) };
        return new EditModel(service, new NoActivityTypes(), new AcceptingValidator(), NullLogger<EditModel>.Instance)
        {
            PageContext = new PageContext
            {
                HttpContext = http,
                RouteData = new RouteData(),
                ActionDescriptor = new CompiledPageActionDescriptor()
            },
            TempData = new TempDataDictionary(http, new NoTempData())
        };
    }

    private sealed class OneActivity : IActivityService
    {
        public int Reads { get; private set; }

        public Task<Activity?> GetAsync(int activityId, CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult<Activity?>(new Activity
            {
                Id = activityId,
                Title = "Saved title",
                ActivityTypeId = 1,
                CreatedByUserId = "owner",
                Attachments = new List<ActivityAttachment>
                {
                    new() { Id = 1, OriginalFileName = "one.jpg", ContentType = "image/jpeg" },
                    new() { Id = 2, OriginalFileName = "two.png", ContentType = "image/png" },
                    new() { Id = 3, OriginalFileName = "note.pdf", ContentType = "application/pdf" }
                }
            });
        }

        public Task<Activity> CreateAsync(ActivityInput input, CancellationToken cancellationToken = default)
            => Task.FromResult(new Activity { Id = 77, Title = input.Title, ActivityTypeId = input.ActivityTypeId, CreatedByUserId = "owner" });

        public Task<ActivityAttachment> AddAttachmentAsync(int activityId, ActivityAttachmentUpload upload, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Activity> UpdateAsync(int activityId, ActivityInput input, CancellationToken cancellationToken = default)
            => Task.FromResult(new Activity { Id = activityId, Title = input.Title, ActivityTypeId = input.ActivityTypeId, CreatedByUserId = "owner" });

        public Task DeleteAsync(int activityId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<Activity>> ListByTypeAsync(int activityTypeId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ActivityListResult> ListAsync(ActivityListRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ActivityReviewSummaryResult> GetReviewSummaryAsync(ActivityListRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ActivityAttachmentMetadata>> GetAttachmentMetadataAsync(int activityId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RemoveAttachmentAsync(int attachmentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class AcceptingValidator : IActivityAttachmentValidator
    {
        public void Validate(ActivityAttachmentUpload upload)
        {
        }
    }

    private sealed class NoActivityTypes : IActivityTypeService
    {
        public Task<ActivityType> CreateAsync(ActivityTypeInput input, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ActivityType> UpdateAsync(int activityTypeId, ActivityTypeInput input, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ActivityType>> ListAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ActivityType>>(Array.Empty<ActivityType>());
    }

    private sealed class NoTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();

        public void SaveTempData(HttpContext context, IDictionary<string, object> values)
        {
        }
    }
}
