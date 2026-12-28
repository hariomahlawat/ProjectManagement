using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Logging;
using ProjectManagement.Contracts.Activities;
using ProjectManagement.Features.MediaLibrary.Data;
using ProjectManagement.Infrastructure;
using ProjectManagement.Infrastructure.Ui;
using ProjectManagement.Models.Activities;
using ProjectManagement.Services.Activities;

namespace ProjectManagement.Pages.Activities;

[Authorize]
public sealed class EditModel : PageModel
{
    // The name the page shows file errors under; plain "Files" is shown nowhere.
    private const string FilesFieldKey = $"{nameof(Input)}.{nameof(InputModel.Files)}";

    private static readonly IReadOnlyList<string> AttachmentExtensions = new[]
    {
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "png", "jpg", "jpeg", "mp4", "mov", "webm"
    };

    private static readonly IReadOnlyList<string> AttachmentContentTypes = new[]
    {
        "application/pdf",
        "application/msword",
        "application/vnd.ms-excel",
        "application/vnd.ms-powerpoint",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        "image/png",
        "image/jpeg",
        "video/mp4",
        "video/quicktime",
        "video/webm"
    };

    private static readonly IReadOnlyList<string> AttachmentSummaryLabels = new[]
    {
        "PDF", "DOC/DOCX", "XLS/XLSX", "PPT/PPTX", "PNG", "JPG/JPEG", "MP4", "MOV", "WEBM"
    };

    private readonly IActivityService _activityService;
    private readonly IActivityTypeService _activityTypeService;
    private readonly IActivityAttachmentValidator _attachmentValidator;
    private readonly ILogger<EditModel> _logger;
    private readonly MediaLibraryDbContext? _mediaLibraryDb;

    public EditModel(IActivityService activityService,
                     IActivityTypeService activityTypeService,
                     IActivityAttachmentValidator attachmentValidator,
                     ILogger<EditModel> logger,
                     MediaLibraryDbContext? mediaLibraryDb = null)
    {
        _mediaLibraryDb = mediaLibraryDb;
        _activityService = activityService;
        _activityTypeService = activityTypeService;
        _attachmentValidator = attachmentValidator;
        _logger = logger;
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public IReadOnlyList<SelectListItem> ActivityTypeOptions { get; private set; } = Array.Empty<SelectListItem>();

    [BindProperty]
    public string? SaveMode { get; set; }

    public bool IsEdit => Input?.Id is int id && id > 0;

    public int ExistingAttachmentCount { get; private set; }

    /// <summary>The activity's title as saved, for the breadcrumb; what is typed may differ.</summary>
    public string? SavedTitle { get; private set; }

    public int ExistingPhotoCount { get; private set; }

    /// <summary>Small copies of the first few photos already attached, shown beside the form.</summary>
    public IReadOnlyList<string> ExistingPhotoThumbnails { get; private set; } = Array.Empty<string>();

    public int RemainingAttachmentSlots => Math.Max(0, ActivityAttachmentManager.MaxAttachmentsPerActivity - ExistingAttachmentCount);

    public long MaxStandardAttachmentSizeBytes => ActivityAttachmentValidator.MaxStandardAttachmentSizeBytes;

    public long MaxVideoAttachmentSizeBytes => ActivityAttachmentValidator.MaxVideoAttachmentSizeBytes;

    public long MaxUploadBatchSizeBytes => ActivityAttachmentValidator.MaxUploadBatchSizeBytes;

    public int MaxStandardAttachmentSizeMegabytes => (int)Math.Ceiling(MaxStandardAttachmentSizeBytes / (1024m * 1024m));

    public int MaxVideoAttachmentSizeMegabytes => (int)Math.Ceiling(MaxVideoAttachmentSizeBytes / (1024m * 1024m));

    public int MaxUploadBatchSizeMegabytes => (int)(MaxUploadBatchSizeBytes / (1024 * 1024));

    public IReadOnlyList<string> AllowedAttachmentExtensions => AttachmentExtensions;

    public IReadOnlyList<string> AllowedAttachmentContentTypes => AttachmentContentTypes;

    public string AllowedAttachmentSummary => string.Join(", ", AttachmentSummaryLabels);

    public string AttachmentAcceptAttribute => string.Join(',', new[]
    {
        "application/pdf",
        "application/msword",
        "application/vnd.ms-excel",
        "application/vnd.ms-powerpoint",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        "image/png",
        "image/jpeg",
        "video/mp4",
        "video/quicktime",
        "video/webm",
        ".pdf",
        ".doc",
        ".docx",
        ".xls",
        ".xlsx",
        ".ppt",
        ".pptx",
        ".png",
        ".jpg",
        ".jpeg",
        ".mp4",
        ".mov",
        ".webm"
    });

    // Whenever the form is shown for a saved activity, on first load or after a refused save,
    // say what is already attached.
    public override async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var executed = await next();
        if (executed.Result is PageResult && Input?.Id is int id && id > 0)
        {
            await LoadExistingAttachmentSummaryAsync(id, context.HttpContext.RequestAborted);
        }
    }

    private async Task LoadExistingAttachmentSummaryAsync(int activityId, CancellationToken cancellationToken)
    {
        const int thumbnailLimit = 4;

        var activity = await _activityService.GetAsync(activityId, cancellationToken);
        if (activity is null)
        {
            return;
        }

        SavedTitle = activity.Title;
        var attachments = await _activityService.GetAttachmentMetadataAsync(activityId, cancellationToken);
        ExistingAttachmentCount = attachments.Count;
        var photos = attachments
            .Where(a => ActivityAttachmentClassifier.Classify(a.FileName, a.ContentType) == ActivityAttachmentKind.Photo)
            .ToList();
        ExistingPhotoCount = photos.Count;

        var shown = photos.Take(thumbnailLimit).ToList();
        var assets = await ActivityPhotoAssetLookup.LoadAsync(_mediaLibraryDb, shown.Select(photo => photo.Id), _logger, cancellationToken);
        ExistingPhotoThumbnails = shown
            .Select(photo => assets.TryGetValue(photo.Id, out var asset)
                ? Url.Page("/Photos/Media", new { id = asset.Id, variant = "thumb", v = asset.CacheVersion }) ?? photo.InlineUrl
                : photo.InlineUrl)
            .ToList();
    }

    public async Task<IActionResult> OnGetAsync(int? id, CancellationToken cancellationToken)
    {
        if (id.HasValue)
        {
            var activity = await _activityService.GetAsync(id.Value, cancellationToken);
            if (activity is null)
            {
                return NotFound();
            }

            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!ActivityAuthorizationPolicy.CanManage(activity, User, userId))
            {
                return Forbid();
            }

            ApplyActivityToInput(activity);
        }
        else
        {
            if (!ActivityAuthorizationPolicy.CanCreate(User))
            {
                return Forbid();
            }

            Input = new InputModel();
            ExistingAttachmentCount = 0;
        }

        await PopulateActivityTypesAsync(Input.ActivityTypeId, cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int? id, CancellationToken cancellationToken)
    {
        Input ??= new InputModel();
        // Section: Resolve activity identity
        if (!Input.Id.HasValue && id.HasValue)
        {
            Input.Id = id;
        }
        Activity? existing = null;

        if (Input.Id.HasValue)
        {
            existing = await _activityService.GetAsync(Input.Id.Value, cancellationToken);
            if (existing is null)
            {
                TempData.ToastError("The selected activity could not be found.");
                return RedirectToPage("./Index");
            }

            ExistingAttachmentCount = existing.Attachments?.Count ?? 0;
            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!ActivityAuthorizationPolicy.CanManage(existing, User, userId))
            {
                return Forbid();
            }
        }
        else
        {
            if (!ActivityAuthorizationPolicy.CanCreate(User))
            {
                return Forbid();
            }

            ExistingAttachmentCount = 0;
        }

        ValidateEventDate(existing);
        ValidateUploadedFiles(existing);

        if (!ModelState.IsValid)
        {
            await PopulateActivityTypesAsync(Input.ActivityTypeId, cancellationToken);
            return Page();
        }

        byte[]? expectedRowVersion = null;
        if (Input.Id.HasValue && !string.IsNullOrWhiteSpace(Input.RowVersion))
        {
            try
            {
                expectedRowVersion = Convert.FromBase64String(Input.RowVersion);
            }
            catch (FormatException)
            {
                ModelState.AddModelError(string.Empty, "The activity version token is invalid. Reload the page and try again.");
                await PopulateActivityTypesAsync(Input.ActivityTypeId, cancellationToken);
                return Page();
            }
        }

        var input = new ActivityInput(
            Input.Title ?? string.Empty,
            Input.Description,
            Input.Location,
            Input.ActivityTypeId!.Value,
            ConvertToUtc(Input.ScheduledStart),
            ConvertToUtc(Input.ScheduledEnd),
            ExpectedRowVersion: expectedRowVersion);

        Activity activity;
        var isNew = !Input.Id.HasValue;

        try
        {
            activity = isNew
                ? await _activityService.CreateAsync(input, cancellationToken)
                : await _activityService.UpdateAsync(Input.Id!.Value, input, cancellationToken);
        }
        catch (ActivityValidationException ex)
        {
            AddErrorsToModelState(ex);
            await PopulateActivityTypesAsync(Input.ActivityTypeId, cancellationToken);
            ExistingAttachmentCount = existing?.Attachments?.Count ?? 0;
            return Page();
        }
        catch (ActivityConcurrencyException ex)
        {
            // Keep the originally posted row-version token. Advancing it here would allow
            // the same stale form to be submitted again and overwrite the newer edit. The
            // operator can retain the entered values for reference, but must explicitly
            // reload the page before a subsequent save can succeed.
            ModelState.AddModelError(string.Empty, ex.Message);
            ExistingAttachmentCount = existing?.Attachments?.Count ?? 0;
            await PopulateActivityTypesAsync(Input.ActivityTypeId, cancellationToken);
            return Page();
        }
        catch (ActivityAuthorizationException)
        {
            TempData.ToastError("You are not authorised to manage this activity.");
            return RedirectToPage("./Index");
        }
        catch (KeyNotFoundException)
        {
            TempData.ToastError("The selected activity could not be found.");
            return RedirectToPage("./Index");
        }

        try
        {
            await SaveAttachmentsAsync(activity, cancellationToken);
        }
        catch (ActivityValidationException ex)
        {
            return SavedWithoutAllFiles(activity.Id, ex.Errors.SelectMany(pair => pair.Value).FirstOrDefault());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to upload attachments for activity {ActivityId}", activity.Id);
            return SavedWithoutAllFiles(activity.Id, reason: null);
        }

        if (isNew && string.Equals(SaveMode, "save-add-another", StringComparison.OrdinalIgnoreCase))
        {
            TempData["ToastMessage"] = "Activity saved. Add another activity.";
            return RedirectToPage("./Edit");
        }

        TempData["ToastMessage"] = isNew ? "Activity created." : "Activity updated.";
        return RedirectToPage("./Index");
    }

    // The activity exists by now, so the form is not shown again: saving it twice would add a
    // second activity. The activity's own page shows which files were added.
    private IActionResult SavedWithoutAllFiles(int activityId, string? reason)
    {
        TempData.ToastError($"Activity saved, but not all files were added. {reason} Check the files here and add the rest.".Replace("  ", " "));
        return RedirectToPage("./Details", new { id = activityId });
    }

    private async Task PopulateActivityTypesAsync(int? selectedTypeId, CancellationToken cancellationToken)
    {
        var types = await _activityTypeService.ListAsync(cancellationToken);
        var sorted = types
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var items = new List<SelectListItem>
        {
            new("Select an activity type", string.Empty, selectedTypeId is null or <= 0)
        };

        foreach (var type in sorted)
        {
            var item = new SelectListItem(type.Name, type.Id.ToString(CultureInfo.InvariantCulture), type.Id == selectedTypeId)
            {
                Disabled = !type.IsActive && type.Id != selectedTypeId
            };
            items.Add(item);
        }

        ActivityTypeOptions = items;
    }

    private void ValidateEventDate(Activity? existingActivity)
    {
        // New activities require an event date. A genuinely historical imported row that
        // has never had one remains editable without forcing the operator to invent a date;
        // once a date exists, it cannot be cleared. The same invariant is enforced again
        // by ActivityInputValidator at the service boundary.
        if (!Input.ScheduledStart.HasValue
            && (existingActivity is null || existingActivity.ScheduledStartUtc.HasValue))
        {
            ModelState.AddModelError(
                $"{nameof(Input)}.{nameof(InputModel.ScheduledStart)}",
                "Event date is required.");
        }
    }

    private void ValidateUploadedFiles(Activity? existingActivity)
    {
        var files = Input?.Files;

        if (files is null || files.Count == 0)
        {
            return;
        }

        var problems = new List<string>();
        CollectFileProblems(files, existingActivity, problems);
        if (problems.Count == 0)
        {
            return;
        }

        // One entry, because the page shows only the first error of a field.
        ModelState.AddModelError(FilesFieldKey, string.Join(" ", problems));
        ModelState.AddModelError(string.Empty, "The files were not accepted. See the reason under Media / Documents, then choose the files again.");
    }

    private void CollectFileProblems(IList<IFormFile> files, Activity? existingActivity, List<string> problems)
    {
        var existingCount = existingActivity?.Attachments?.Count ?? 0;
        var remainingSlots = ActivityAttachmentManager.MaxAttachmentsPerActivity - existingCount;

        if (remainingSlots <= 0)
        {
            problems.Add("This activity already has the maximum number of attachments.");
            return;
        }

        if (files.Count > remainingSlots)
        {
            var message = remainingSlots == 1
                ? "Only one additional attachment can be uploaded."
                : $"Only {remainingSlots} additional attachments can be uploaded.";
            problems.Add(message);
        }

        if (files.Where(file => file is not null).Sum(file => file!.Length) > ActivityAttachmentValidator.MaxUploadBatchSizeBytes)
        {
            problems.Add($"Together these files exceed {ActivityAttachmentValidator.MaxUploadBatchSizeBytes / (1024 * 1024)} MB. Add fewer now and the rest afterwards.");
        }

        foreach (var file in files)
        {
            if (file is null)
            {
                continue;
            }

            if (file.Length <= 0)
            {
                problems.Add($"{file.FileName} is empty.");
                continue;
            }

            try
            {
                using var stream = file.OpenReadStream();
                var upload = new ActivityAttachmentUpload(stream, file.FileName, file.ContentType ?? string.Empty, file.Length);
                _attachmentValidator.Validate(upload);
            }
            catch (ActivityValidationException ex)
            {
                foreach (var error in ex.Errors.SelectMany(pair => pair.Value))
                {
                    problems.Add($"{file.FileName}: {error}");
                }
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Failed to read uploaded file {FileName}", file.FileName);
                problems.Add($"Could not read {file.FileName}.");
            }
        }
    }

    private async Task SaveAttachmentsAsync(Activity activity, CancellationToken cancellationToken)
    {
        var files = Input?.Files;

        if (files is null || files.Count == 0)
        {
            ExistingAttachmentCount = activity.Attachments?.Count ?? 0;
            return;
        }

        foreach (var file in files)
        {
            if (file is null || file.Length <= 0)
            {
                continue;
            }

            using var stream = file.OpenReadStream();
            var upload = new ActivityAttachmentUpload(stream, file.FileName, file.ContentType ?? string.Empty, file.Length);
            await _activityService.AddAttachmentAsync(activity.Id, upload, cancellationToken);
        }

        ExistingAttachmentCount = activity.Attachments?.Count ?? 0;
    }

    private void ApplyActivityToInput(Activity activity)
    {
        Input = new InputModel
        {
            Id = activity.Id,
            Title = activity.Title,
            Description = activity.Description,
            Location = activity.Location,
            ActivityTypeId = activity.ActivityTypeId,
            ScheduledStart = ConvertToLocal(activity.ScheduledStartUtc),
            ScheduledEnd = ConvertToLocal(activity.ScheduledEndUtc),
            RowVersion = Convert.ToBase64String(activity.RowVersion ?? Array.Empty<byte>())
        };

        ExistingAttachmentCount = activity.Attachments?.Count ?? 0;
    }

    private void AddErrorsToModelState(ActivityValidationException ex)
    {
        foreach (var (key, errors) in ex.Errors)
        {
            var modelKey = key switch
            {
                nameof(ActivityInput.Title) => $"{nameof(Input)}.{nameof(Input.Title)}",
                nameof(ActivityInput.Description) => $"{nameof(Input)}.{nameof(Input.Description)}",
                nameof(ActivityInput.Location) => $"{nameof(Input)}.{nameof(Input.Location)}",
                nameof(ActivityInput.ActivityTypeId) => $"{nameof(Input)}.{nameof(Input.ActivityTypeId)}",
                nameof(ActivityInput.ScheduledStartUtc) => $"{nameof(Input)}.{nameof(Input.ScheduledStart)}",
                nameof(ActivityInput.ScheduledEndUtc) => $"{nameof(Input)}.{nameof(Input.ScheduledEnd)}",
                nameof(Activity.Attachments) => FilesFieldKey,
                nameof(ActivityAttachmentUpload.FileName) => FilesFieldKey,
                nameof(ActivityAttachmentUpload.ContentType) => FilesFieldKey,
                nameof(ActivityAttachmentUpload.Length) => FilesFieldKey,
                _ => string.Empty
            };

            foreach (var error in errors)
            {
                ModelState.AddModelError(modelKey, error);
            }
        }
    }

    private static DateTime? ConvertToLocal(DateTimeOffset? value)
    {
        if (!value.HasValue)
        {
            return null;
        }

        var ist = IstClock.ToIst(value.Value);
        var date = ist.Date;
        return DateTime.SpecifyKind(date, DateTimeKind.Unspecified);
    }

    private static DateTimeOffset? ConvertToUtc(DateTime? value)
    {
        if (!value.HasValue)
        {
            return null;
        }

        var localDate = DateOnly.FromDateTime(value.Value.Date);
        return IstClock.StartOfDayIstToUtc(localDate);
    }

    public sealed class InputModel : IValidatableObject
    {
        public int? Id { get; set; }

        public string? RowVersion { get; set; }

        [Required]
        [StringLength(200)]
        [Display(Name = "Activity title")]
        public string? Title { get; set; }

        [StringLength(2000)]
        [Display(Name = "Remarks / Brief")]
        public string? Description { get; set; }

        [StringLength(450)]
        [Display(Name = "Location (optional)")]
        public string? Location { get; set; }

        [Required]
        [Display(Name = "Activity type")]
        public int? ActivityTypeId { get; set; }

        [Display(Name = "Event date")]
        public DateTime? ScheduledStart { get; set; }

        [Display(Name = "End date (optional)")]
        public DateTime? ScheduledEnd { get; set; }

        [Display(Name = "Media / Documents")]
        public IList<IFormFile>? Files { get; set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            // SECTION: Optional end date chronology validation
            if (ScheduledStart.HasValue && ScheduledEnd.HasValue && ScheduledEnd.Value.Date < ScheduledStart.Value.Date)
            {
                yield return new ValidationResult(
                    "End date must be on or after the event date.",
                    new[] { nameof(ScheduledEnd) });
            }
        }
    }
}
