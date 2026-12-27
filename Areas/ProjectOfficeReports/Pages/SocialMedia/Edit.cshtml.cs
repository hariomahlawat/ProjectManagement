using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Areas.ProjectOfficeReports.SocialMedia.ViewModels;
using ProjectManagement.Models;

namespace ProjectManagement.Areas.ProjectOfficeReports.Pages.SocialMedia;

[Authorize(Policy = ProjectOfficeReportsPolicies.ManageSocialMediaEvents)]
public sealed class EditModel : PageModel
{
    // SECTION: Dependencies
    private readonly SocialMediaEventService _eventService;
    private readonly SocialMediaPlatformService _platformService;
    private readonly ISocialMediaEventPhotoService _photoService;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SocialMediaPhotoOptions _photoOptions;
    private readonly ILogger<EditModel> _logger;

    public EditModel(
        SocialMediaEventService eventService,
        SocialMediaPlatformService platformService,
        ISocialMediaEventPhotoService photoService,
        UserManager<ApplicationUser> userManager,
        IOptions<SocialMediaPhotoOptions> photoOptions,
        ILogger<EditModel> logger)
    {
        _eventService = eventService ?? throw new ArgumentNullException(nameof(eventService));
        _platformService = platformService ?? throw new ArgumentNullException(nameof(platformService));
        _photoService = photoService ?? throw new ArgumentNullException(nameof(photoService));
        _userManager = userManager ?? throw new ArgumentNullException(nameof(userManager));
        _photoOptions = photoOptions.Value;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // SECTION: Upload configuration helpers
    public long SocialPhotoMaxBytes => _photoOptions.MaxFileSizeBytes;

    public int SocialPhotoMaxFiles => _photoOptions.MaxFilesPerUpload;

    public int SocialPhotoMaxMb => Math.Max(1, (int)Math.Floor(SocialPhotoMaxBytes / 1024d / 1024d));

    public long SocialPhotoMaxBatchBytes => _photoOptions.MaxBatchSizeBytes;

    public int SocialPhotoMaxBatchMb => Math.Max(1, (int)Math.Floor(SocialPhotoMaxBatchBytes / 1024d / 1024d));

    public string SocialPhotoHelpText =>
        $"JPEG, PNG, or WebP images up to {SocialPhotoMaxMb} MB each. You can select up to {SocialPhotoMaxFiles} files, {SocialPhotoMaxBatchMb} MB in all.";

    [BindProperty]
    public SocialMediaEventEditModel Input { get; set; } = new();

    [BindProperty]
    [StringLength(512)]
    public string? UploadCaption { get; set; }

    [BindProperty]
    public List<IFormFile> Uploads { get; set; } = new();

    public IReadOnlyList<SelectListItem> EventTypeOptions { get; private set; } = Array.Empty<SelectListItem>();

    public IReadOnlyList<SelectListItem> PlatformOptions { get; private set; } = Array.Empty<SelectListItem>();

    public SocialMediaEventPhotoGalleryModel PhotoGallery { get; private set; } = new(Guid.Empty, Array.Empty<SocialMediaEventPhotoItem>(), true);

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await LoadAsync(id, cancellationToken))
        {
            return NotFound();
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await EnsureEventExistsAsync(id, cancellationToken))
        {
            return NotFound();
        }

        ValidateSelectionsAndUploads();
        if (!ModelState.IsValid)
        {
            await LoadAsync(id, cancellationToken);
            return Page();
        }

        if (Input.RowVersion is null || Input.RowVersion.Length == 0)
        {
            ModelState.AddModelError(string.Empty, "We could not verify your request. Please reload and try again.");
            await LoadAsync(id, cancellationToken);
            return Page();
        }

        var userId = _userManager.GetUserId(User);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Challenge();
        }

        var updateResult = await _eventService.UpdateAsync(
            id,
            Input.EventTypeId!.Value,
            Input.PlatformId!.Value,
            Input.DateOfEvent!.Value,
            Input.Title,
            Input.Description,
            Input.RowVersion,
            userId,
            cancellationToken);

        if (updateResult.Outcome != SocialMediaEventMutationOutcome.Success)
        {
            AddUpdateError(updateResult);
            await LoadAsync(id, cancellationToken);
            return Page();
        }

        var uploadResult = await UploadSelectedFilesAsync(id, userId, cancellationToken);
        if (uploadResult.Errors.Count > 0)
        {
            TempData["ToastError"] = uploadResult.Successful > 0
                ? $"Activity updated and {uploadResult.Successful} photograph(s) added. Some photographs could not be uploaded."
                : "Activity updated, but the selected photographs could not be uploaded.";
        }
        else
        {
            TempData["ToastMessage"] = uploadResult.Successful > 0
                ? $"Activity updated and {uploadResult.Successful} photograph(s) added."
                : "Social media activity updated.";
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostUploadAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!await EnsureEventExistsAsync(id, cancellationToken))
        {
            TempData["ToastError"] = "Event not found.";
            return RedirectToPage("Index");
        }

        // SECTION: Upload guardrails
        var uploads = Uploads?.Where(file => file != null).ToList() ?? new List<IFormFile>();
        if (uploads.Count == 0)
        {
            ModelState.AddModelError(nameof(Uploads), "Please select at least one photo to upload.");
            await LoadAsync(id, cancellationToken);
            return Page();
        }

        var maxBytes = SocialPhotoMaxBytes;
        var maxMb = SocialPhotoMaxMb;

        if (uploads.Count > SocialPhotoMaxFiles)
        {
            ModelState.AddModelError(nameof(Uploads), $"You can upload up to {SocialPhotoMaxFiles} photos at a time.");
            await LoadAsync(id, cancellationToken);
            return Page();
        }

        if (uploads.Any(file => file.Length == 0))
        {
            ModelState.AddModelError(nameof(Uploads), "One or more selected photos were empty. Please choose valid images.");
            await LoadAsync(id, cancellationToken);
            return Page();
        }

        if (uploads.Any(file => file.Length > maxBytes))
        {
            ModelState.AddModelError(nameof(Uploads), $"One or more photos exceed {maxMb} MB. Please choose smaller files.");
            await LoadAsync(id, cancellationToken);
            return Page();
        }

        if (uploads.Sum(file => file.Length) > SocialPhotoMaxBatchBytes)
        {
            ModelState.AddModelError(nameof(Uploads), $"Together these photographs exceed {SocialPhotoMaxBatchMb} MB. Choose fewer and add the rest afterwards.");
            await LoadAsync(id, cancellationToken);
            return Page();
        }

        var caption = string.IsNullOrWhiteSpace(UploadCaption) ? null : UploadCaption!.Trim();
        var userId = _userManager.GetUserId(User) ?? string.Empty;
        var successfulUploads = 0;
        var errors = new List<string>();

        // SECTION: Upload processing
        foreach (var file in uploads)
        {
            if (file.Length > maxBytes)
            {
                errors.Add($"File exceeds the maximum size of {maxMb} MB.");
                continue;
            }

            await using var stream = file.OpenReadStream();
            var result = await _photoService.UploadAsync(id, stream, file.FileName, file.ContentType, caption, userId, cancellationToken);
            switch (result.Outcome)
            {
                case SocialMediaEventPhotoUploadOutcome.Success:
                    successfulUploads++;
                    break;
                case SocialMediaEventPhotoUploadOutcome.NotFound:
                    TempData["ToastError"] = "Event not found.";
                    return RedirectToPage("Index");
                default:
                    if (result.Errors.Count > 0)
                    {
                        errors.AddRange(result.Errors);
                    }
                    else
                    {
                        errors.Add("Unable to upload one of the selected photos. Please try again.");
                    }
                    break;
            }
        }

        if (errors.Count == 0)
        {
            TempData["ToastMessage"] = successfulUploads == 1
                ? "1 photograph uploaded."
                : $"{successfulUploads} photographs uploaded.";
            return RedirectToPage(new { id });
        }

        TempData["ToastError"] = successfulUploads > 0
            ? $"{successfulUploads} photograph(s) uploaded. Some files could not be processed."
            : errors.First();
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDeletePhotoAsync(Guid id, Guid photoId, string rowVersion, CancellationToken cancellationToken)
    {
        if (!await EnsureEventExistsAsync(id, cancellationToken))
        {
            TempData["ToastError"] = "Event not found.";
            return RedirectToPage("Index");
        }

        var rowVersionBytes = DecodeRowVersion(rowVersion);
        if (rowVersionBytes is null)
        {
            TempData["ToastError"] = "We could not verify your request. Please reload and try again.";
            return RedirectToPage(new { id });
        }

        var userId = _userManager.GetUserId(User) ?? string.Empty;
        var result = await _photoService.RemoveAsync(id, photoId, rowVersionBytes, userId, cancellationToken);
        switch (result.Outcome)
        {
            case SocialMediaEventPhotoDeletionOutcome.Success:
                TempData["ToastMessage"] = "Photo deleted.";
                break;
            case SocialMediaEventPhotoDeletionOutcome.ConcurrencyConflict:
                TempData["ToastError"] = result.Errors.FirstOrDefault() ?? "The photo was modified. Please refresh.";
                break;
            default:
                TempData["ToastError"] = result.Errors.FirstOrDefault() ?? "Photo not found.";
                break;
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostSetCoverAsync(Guid id, Guid photoId, string rowVersion, CancellationToken cancellationToken)
    {
        if (!await EnsureEventExistsAsync(id, cancellationToken))
        {
            TempData["ToastError"] = "Event not found.";
            return RedirectToPage("Index");
        }

        var rowVersionBytes = DecodeRowVersion(rowVersion);
        if (rowVersionBytes is null)
        {
            TempData["ToastError"] = "We could not verify your request. Please reload and try again.";
            return RedirectToPage(new { id });
        }

        var userId = _userManager.GetUserId(User) ?? string.Empty;
        var result = await _photoService.SetCoverAsync(id, photoId, rowVersionBytes, userId, cancellationToken);
        switch (result.Outcome)
        {
            case SocialMediaEventPhotoSetCoverOutcome.Success:
                TempData["ToastMessage"] = "Cover photo updated.";
                break;
            case SocialMediaEventPhotoSetCoverOutcome.ConcurrencyConflict:
                TempData["ToastError"] = result.Errors.FirstOrDefault() ?? "The photo was modified. Please refresh.";
                break;
            case SocialMediaEventPhotoSetCoverOutcome.NotFound:
                TempData["ToastError"] = "Photo not found.";
                break;
            default:
                TempData["ToastError"] = result.Errors.FirstOrDefault() ?? "Unable to update the cover photo.";
                break;
        }

        return RedirectToPage(new { id });
    }

    private void ValidateSelectionsAndUploads()
    {
        if (Input.EventTypeId is null)
        {
            ModelState.AddModelError(nameof(Input.EventTypeId), "Please select an event type.");
        }

        if (Input.DateOfEvent is null)
        {
            ModelState.AddModelError(nameof(Input.DateOfEvent), "Please select a date.");
        }

        if (Input.PlatformId is null)
        {
            ModelState.AddModelError(nameof(Input.PlatformId), "Please select a platform.");
        }

        var uploads = Uploads?.Where(file => file is not null).ToList() ?? new List<IFormFile>();
        if (uploads.Count > SocialPhotoMaxFiles)
        {
            ModelState.AddModelError(nameof(Uploads), $"You can add up to {SocialPhotoMaxFiles} photographs at a time.");
        }

        if (uploads.Sum(file => file.Length) > SocialPhotoMaxBatchBytes)
        {
            ModelState.AddModelError(nameof(Uploads), $"Together these photographs exceed {SocialPhotoMaxBatchMb} MB. Choose fewer and add the rest afterwards.");
        }

        foreach (var file in uploads)
        {
            if (file.Length == 0)
            {
                ModelState.AddModelError(nameof(Uploads), $"{file.FileName}: the selected file is empty.");
            }
            else if (file.Length > SocialPhotoMaxBytes)
            {
                ModelState.AddModelError(nameof(Uploads), $"{file.FileName}: the file exceeds {SocialPhotoMaxMb} MB.");
            }
        }
    }

    private void AddUpdateError(SocialMediaEventMutationResult result)
    {
        if (result.Outcome is SocialMediaEventMutationOutcome.EventTypeInactive or SocialMediaEventMutationOutcome.EventTypeNotFound)
        {
            ModelState.AddModelError(nameof(Input.EventTypeId), "Please choose an active event type.");
        }
        else if (result.Outcome is SocialMediaEventMutationOutcome.PlatformInactive or SocialMediaEventMutationOutcome.PlatformNotFound)
        {
            ModelState.AddModelError(nameof(Input.PlatformId), "Please choose an active platform.");
        }
        else if (result.Outcome == SocialMediaEventMutationOutcome.ConcurrencyConflict)
        {
            ModelState.AddModelError(string.Empty, "Another user updated this activity. Please reload and try again.");
        }
        else if (result.Errors.Count > 0)
        {
            ModelState.AddModelError(string.Empty, result.Errors[0]);
        }
        else
        {
            ModelState.AddModelError(string.Empty, "Unable to update the activity.");
        }
    }

    private async Task<(int Successful, List<string> Errors)> UploadSelectedFilesAsync(
        Guid id,
        string userId,
        CancellationToken cancellationToken)
    {
        var files = Uploads?.Where(file => file is not null && file.Length > 0).ToList() ?? new List<IFormFile>();
        var errors = new List<string>();
        var successful = 0;
        var caption = string.IsNullOrWhiteSpace(UploadCaption) ? null : UploadCaption.Trim();

        foreach (var file in files)
        {
            try
            {
                await using var stream = file.OpenReadStream();
                var result = await _photoService.UploadAsync(
                    id,
                    stream,
                    file.FileName,
                    file.ContentType,
                    caption,
                    userId,
                    cancellationToken);

                if (result.Outcome == SocialMediaEventPhotoUploadOutcome.Success)
                {
                    successful++;
                }
                else
                {
                    errors.AddRange(result.Errors.Count > 0
                        ? result.Errors
                        : new[] { $"{file.FileName}: the photograph could not be processed." });
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to upload social media photograph {FileName} for activity {EventId}.", file.FileName, id);
                errors.Add($"{file.FileName}: the photograph could not be processed.");
            }
        }

        return (successful, errors.Distinct().ToList());
    }

    // SECTION: Page data loading
    private async Task<bool> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var details = await _eventService.GetDetailsAsync(id, cancellationToken);
        if (details is null)
        {
            return false;
        }

        Input = new SocialMediaEventEditModel
        {
            Id = details.Event.Id,
            EventTypeId = details.Event.SocialMediaEventTypeId,
            DateOfEvent = details.Event.DateOfEvent,
            Title = details.Event.Title,
            PlatformId = details.Event.SocialMediaPlatformId,
            Description = details.Event.Description,
            RowVersion = details.Event.RowVersion
        };

        var eventTypes = await _eventService.GetEventTypesAsync(includeInactive: true, cancellationToken);
        var options = new List<SelectListItem>();
        foreach (var type in eventTypes)
        {
            options.Add(new SelectListItem(type.Name, type.Id.ToString())
            {
                Selected = type.Id == details.Event.SocialMediaEventTypeId,
                Disabled = !type.IsActive && type.Id != details.Event.SocialMediaEventTypeId
            });
        }

        EventTypeOptions = options;

        var platforms = await _platformService.GetAllAsync(includeInactive: true, cancellationToken);
        var platformOptions = new List<SelectListItem>();
        foreach (var platform in platforms)
        {
            platformOptions.Add(new SelectListItem(platform.Name, platform.Id.ToString())
            {
                Selected = platform.Id == details.Event.SocialMediaPlatformId,
                Disabled = !platform.IsActive && platform.Id != details.Event.SocialMediaPlatformId
            });
        }

        PlatformOptions = platformOptions;

        var photos = details.Photos
            .OrderBy(x => x.CreatedAtUtc)
            .Select(photo => new SocialMediaEventPhotoItem(
                photo.Id,
                photo.Caption,
                photo.VersionStamp,
                photo.IsCover,
                Convert.ToBase64String(photo.RowVersion)))
            .ToList();

        PhotoGallery = new SocialMediaEventPhotoGalleryModel(details.Event.Id, photos, true);
        UploadCaption = null;
        Uploads = new List<IFormFile>();
        return true;
    }

    // SECTION: Existence helpers
    private async Task<bool> EnsureEventExistsAsync(Guid id, CancellationToken cancellationToken)
    {
        var details = await _eventService.GetDetailsAsync(id, cancellationToken);
        return details != null;
    }

    private static byte[]? DecodeRowVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
