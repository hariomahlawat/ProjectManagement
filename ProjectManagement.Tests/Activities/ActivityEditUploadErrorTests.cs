using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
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
        => Assert.Equal("Not this one.", OnlyFileError(await PostAsync(File("refused.pdf", 10))));

    [Fact]
    public async Task TooManyFiles_AreRefusedUnderTheFileField()
    {
        var files = Enumerable.Range(1, ActivityAttachmentManager.MaxAttachmentsPerActivity + 1).Select(n => File($"{n}.pdf", 1)).ToArray();

        Assert.Equal("Only 50 additional attachments can be uploaded.", OnlyFileError(await PostAsync(files)));
    }

    private static string OnlyFileError(EditModel page)
    {
        Assert.Equal("Input.Files", Assert.Single(page.ModelState, entry => entry.Value!.Errors.Count > 0).Key);
        return Assert.Single(page.ModelState["Input.Files"]!.Errors).ErrorMessage;
    }

    private static async Task<EditModel> PostAsync(params IFormFile[] files)
    {
        // The activity service is never reached: the files are refused before anything is saved.
        var page = new EditModel(null!, new NoActivityTypes(), new RefusingValidator(), NullLogger<EditModel>.Instance)
        {
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, "user"),
                        new Claim(ClaimTypes.Role, "Admin")
                    }, "Test"))
                }
            },
            Input = new EditModel.InputModel
            {
                Title = "Demonstration",
                ActivityTypeId = 1,
                ScheduledStart = new DateTime(2026, 6, 14),
                Files = files.ToList()
            }
        };

        Assert.IsType<PageResult>(await page.OnPostAsync(null, CancellationToken.None));
        return page;
    }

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

    private sealed class NoActivityTypes : IActivityTypeService
    {
        public Task<ActivityType> CreateAsync(ActivityTypeInput input, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ActivityType> UpdateAsync(int activityTypeId, ActivityTypeInput input, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ActivityType>> ListAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ActivityType>>(Array.Empty<ActivityType>());
    }
}
