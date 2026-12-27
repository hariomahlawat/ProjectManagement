using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectManagement.Contracts.Activities;
using ProjectManagement.Models.Activities;
using ProjectManagement.Pages.Activities;
using ProjectManagement.Services.Activities;
using Xunit;

namespace ProjectManagement.Tests.Activities;

/// <summary>
/// The page shows file errors under "Input.Files". Under any other name the form comes
/// back with no reason given.
/// </summary>
public sealed class ActivityEditUploadErrorTests
{
    private const int Megabyte = 1024 * 1024;

    [Fact]
    public async Task FilesOverTheTotal_AreRefusedUnderTheFileField()
    {
        var page = await PostAsync(File("a.mp4", 150 * Megabyte), File("b.mp4", 60 * Megabyte));

        Assert.Equal("Together these files exceed 200 MB. Add fewer now and the rest afterwards.", OnlyFileError(page));
    }

    [Fact]
    public async Task EmptyFile_IsRefusedUnderTheFileField()
        => Assert.Equal("a.pdf is empty.", OnlyFileError(await PostAsync(File("a.pdf", 0))));

    [Fact]
    public async Task FileTheValidatorRefuses_IsRefusedUnderTheFileField()
        => Assert.Equal("refused.pdf: Not this one.", OnlyFileError(await PostAsync(File("refused.pdf", 10))));

    [Fact]
    public async Task EveryReason_IsShown()
        => Assert.Equal("a.pdf is empty. refused.pdf: Not this one.", OnlyFileError(await PostAsync(File("a.pdf", 0), File("refused.pdf", 10))));

    [Fact]
    public async Task ActivitySavedButAFileFailed_SaysSoOnTheActivity()
    {
        var service = new FailingFiles();
        var page = CreatePage(service, File("a.pdf", 10));

        var redirect = Assert.IsType<RedirectToPageResult>(await page.OnPostAsync(null, CancellationToken.None));

        Assert.Equal("./Details", redirect.PageName);
        Assert.Equal(7, redirect.RouteValues!["id"]);
        Assert.Equal("Activity saved, but not all files were added. Check the files here and add the rest.", page.TempData["ToastError"]);
    }

    [Fact]
    public async Task AddingToAnActivity_NamesTheRefusedFilesAndKeepsTheOthers()
    {
        var service = new RefusingFiles();
        var page = CreateDetails(service, "a.pdf", "refused1.pdf", "b.pdf", "refused2.pdf");

        await page.OnPostUploadAsync(7, CancellationToken.None);

        Assert.Equal(new[] { "a.pdf", "b.pdf" }, service.Added);
        Assert.Equal("Not added. refused1.pdf: Not this one. refused2.pdf: Not this one.", page.TempData["ToastError"]);
        Assert.Equal("2 attachments uploaded.", page.TempData["ToastMessage"]);
    }

    [Fact]
    public async Task AddingToAnActivity_StopsWhenStorageFails_AndSaysWhichFilesAreMissing()
    {
        var service = new RefusingFiles();
        var page = CreateDetails(service, "a.pdf", "diskfull.pdf", "b.pdf");

        await page.OnPostUploadAsync(7, CancellationToken.None);

        Assert.Equal(new[] { "a.pdf" }, service.Added);
        Assert.Equal("Not added. Could not read diskfull.pdf. Files after it were not added.", page.TempData["ToastError"]);
        Assert.Equal("Attachment uploaded.", page.TempData["ToastMessage"]);
    }

    [Fact]
    public async Task AddingToAnActivity_KeepsALongListOfReasonsShort()
    {
        var page = CreateDetails(new RefusingFiles(), Enumerable.Range(1, 8).Select(n => $"refused{n}.pdf").ToArray());

        await page.OnPostUploadAsync(7, CancellationToken.None);

        Assert.EndsWith("refused8.pdf: Not this one. And 3 more.", (string)page.TempData["ToastError"]!);
        Assert.Null(page.TempData["ToastMessage"]);
    }

    [Fact]
    public async Task TooManyFiles_AreRefusedUnderTheFileField()
    {
        var files = Enumerable.Range(1, ActivityAttachmentManager.MaxAttachmentsPerActivity + 1).Select(n => File($"{n}.pdf", 1)).ToArray();

        Assert.Equal("Only 50 additional attachments can be uploaded.", OnlyFileError(await PostAsync(files)));
    }

    private static string OnlyFileError(EditModel page)
    {
        Assert.Equal(new[] { "", "Input.Files" }, page.ModelState.Where(entry => entry.Value!.Errors.Count > 0).Select(entry => entry.Key).Order());
        return Assert.Single(page.ModelState["Input.Files"]!.Errors).ErrorMessage;
    }

    private static async Task<EditModel> PostAsync(params IFormFile[] files)
    {
        // The activity service is never reached: the files are refused before anything is saved.
        var page = CreatePage(null!, files);
        Assert.IsType<PageResult>(await page.OnPostAsync(null, CancellationToken.None));
        return page;
    }

    private static PageContext AdminContext() => new()
    {
        HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "user"),
                new Claim(ClaimTypes.Role, "Admin")
            }, "Test"))
        }
    };

    private static DetailsModel CreateDetails(IActivityService service, params string[] names)
        => new(service, NullLogger<DetailsModel>.Instance)
        {
            PageContext = AdminContext(),
            TempData = new TempDataDictionary(new DefaultHttpContext(), new NoTempData()),
            Uploads = names.Select(name => File(name, 10)).ToList()
        };

    private static EditModel CreatePage(IActivityService service, params IFormFile[] files)
        => new(service, new NoActivityTypes(), new RefusingValidator(), NullLogger<EditModel>.Instance)
        {
            PageContext = AdminContext(),
            TempData = new TempDataDictionary(new DefaultHttpContext(), new NoTempData()),
            Input = new EditModel.InputModel
            {
                Title = "Demonstration",
                ActivityTypeId = 1,
                ScheduledStart = new DateTime(2026, 6, 14),
                Files = files.ToList()
            }
        };

    private static IFormFile File(string name, long length) => new FormFile(Stream.Null, 0, length, "Input.Files", name)
    {
        Headers = new HeaderDictionary(),
        ContentType = "application/pdf"
    };

    private sealed class RefusingValidator : IActivityAttachmentValidator
    {
        public void Validate(ActivityAttachmentUpload upload)
        {
            if (upload.FileName == "refused.pdf")
            {
                throw new ActivityValidationException(new Dictionary<string, List<string>> { ["ContentType"] = new() { "Not this one." } });
            }
        }
    }

    private sealed class NoTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();

        public void SaveTempData(HttpContext context, IDictionary<string, object> values)
        {
        }
    }

    private sealed class RefusingFiles : FailingFiles
    {
        public List<string> Added { get; } = new();

        public override Task<Activity?> GetAsync(int activityId, CancellationToken cancellationToken = default) => Task.FromResult<Activity?>(new Activity { Id = activityId });

        public override Task<ActivityAttachment> AddAttachmentAsync(int activityId, ActivityAttachmentUpload upload, CancellationToken cancellationToken = default)
        {
            if (upload.FileName == "diskfull.pdf")
            {
                throw new IOException("Disk full.");
            }

            if (upload.FileName.StartsWith("refused", StringComparison.Ordinal))
            {
                throw new ActivityValidationException(new Dictionary<string, List<string>> { ["ContentType"] = new() { "Not this one." } });
            }

            Added.Add(upload.FileName);
            return Task.FromResult(new ActivityAttachment());
        }
    }

    private class FailingFiles : IActivityService
    {
        public Task<Activity> CreateAsync(ActivityInput input, CancellationToken cancellationToken = default) => Task.FromResult(new Activity { Id = 7 });

        public virtual Task<ActivityAttachment> AddAttachmentAsync(int activityId, ActivityAttachmentUpload upload, CancellationToken cancellationToken = default) => throw new IOException("Disk full.");

        public Task<Activity> UpdateAsync(int activityId, ActivityInput input, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteAsync(int activityId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public virtual Task<Activity?> GetAsync(int activityId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<Activity>> ListByTypeAsync(int activityTypeId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ActivityListResult> ListAsync(ActivityListRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ActivityReviewSummaryResult> GetReviewSummaryAsync(ActivityListRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ActivityAttachmentMetadata>> GetAttachmentMetadataAsync(int activityId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RemoveAttachmentAsync(int attachmentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class NoActivityTypes : IActivityTypeService
    {
        public Task<ActivityType> CreateAsync(ActivityTypeInput input, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ActivityType> UpdateAsync(int activityTypeId, ActivityTypeInput input, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ActivityType>> ListAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ActivityType>>(Array.Empty<ActivityType>());
    }
}
