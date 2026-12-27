using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ProjectManagement.Contracts.Activities;
using ProjectManagement.Models.Activities;
using ProjectManagement.Services.DocRepo;
using ProjectManagement.Services.Storage;

namespace ProjectManagement.Services.Activities;

public sealed class ActivityAttachmentManager : IActivityAttachmentManager
{
    public const int MaxAttachmentsPerActivity = 50;

    private readonly IActivityRepository _activityRepository;
    private readonly IActivityAttachmentStorage _storage;
    private readonly IActivityAttachmentValidator _validator;
    private readonly IClock _clock;
    private readonly IDocRepoIngestionService _docRepoIngestionService;
    private readonly IUploadRootProvider _uploadRootProvider;
    private readonly ILogger<ActivityAttachmentManager>? _logger;
    private readonly IProtectedFileUrlBuilder _fileUrlBuilder;

    public ActivityAttachmentManager(IActivityRepository activityRepository,
                                     IActivityAttachmentStorage storage,
                                     IActivityAttachmentValidator validator,
                                     IClock clock,
                                     IDocRepoIngestionService docRepoIngestionService,
                                     IUploadRootProvider uploadRootProvider,
                                     IProtectedFileUrlBuilder fileUrlBuilder,
                                     ILogger<ActivityAttachmentManager>? logger = null)
    {
        _activityRepository = activityRepository ?? throw new ArgumentNullException(nameof(activityRepository));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _docRepoIngestionService = docRepoIngestionService ?? throw new ArgumentNullException(nameof(docRepoIngestionService));
        _uploadRootProvider = uploadRootProvider ?? throw new ArgumentNullException(nameof(uploadRootProvider));
        _fileUrlBuilder = fileUrlBuilder ?? throw new ArgumentNullException(nameof(fileUrlBuilder));
        _logger = logger;
    }

    public async Task<ActivityAttachment> AddAsync(Activity activity,
                                                   ActivityAttachmentUpload upload,
                                                   string userId,
                                                   CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        _validator.Validate(upload);
        // Stored with its real type, so that a video plays and a PDF opens.
        upload = upload with { ContentType = ActivityAttachmentValidator.ResolveContentType(upload.FileName, upload.ContentType) };

        if (activity.Attachments.Count >= MaxAttachmentsPerActivity)
        {
            throw CreateCountExceededException();
        }

        var storageResult = await _storage.SaveAsync(activity.Id, upload, cancellationToken);
        var now = _clock.UtcNow;
        var attachment = new ActivityAttachment
        {
            ActivityId = activity.Id,
            StorageKey = storageResult.StorageKey,
            OriginalFileName = storageResult.FileName,
            ContentType = upload.ContentType,
            FileSize = storageResult.FileSize,
            UploadedByUserId = userId,
            UploadedAtUtc = now
        };

        try
        {
            await _activityRepository.AddAttachmentAsync(attachment, cancellationToken);
        }
        catch
        {
            try
            {
                await _storage.DeleteAsync(storageResult.StorageKey, cancellationToken);
            }
            catch (Exception cleanupException)
            {
                _logger?.LogWarning(
                    cleanupException,
                    "Failed to roll back activity attachment file {StorageKey} after database persistence failed.",
                    storageResult.StorageKey);
            }

            throw;
        }

        // EF relationship fixup may already have added this instance during persistence.
        if (!activity.Attachments.Contains(attachment))
        {
            activity.Attachments.Add(attachment);
        }

        if (ActivityAttachmentClassifier.Classify(storageResult.FileName, upload.ContentType) == ActivityAttachmentKind.Pdf)
        {
            try
            {
                var absolutePath = ResolveAbsolutePath(storageResult.StorageKey);
                await using var pdfStream = new FileStream(absolutePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                await _docRepoIngestionService.IngestExternalPdfAsync(
                    pdfStream,
                    attachment.OriginalFileName,
                    "Activities",
                    attachment.Id.ToString(CultureInfo.InvariantCulture),
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to ingest activity attachment {AttachmentId} for activity {ActivityId}.", attachment.Id, activity.Id);
            }
        }

        return attachment;
    }

    public async Task RemoveAsync(ActivityAttachment attachment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attachment);

        // Remove the authoritative database reference first. If physical storage is
        // temporarily unavailable, the UI remains consistent and the leftover file is
        // merely an orphan that can be cleaned safely later.
        await _activityRepository.RemoveAttachmentAsync(attachment, cancellationToken);

        try
        {
            await _storage.DeleteAsync(attachment.StorageKey, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(
                ex,
                "Database attachment {AttachmentId} was removed, but an orphaned activity attachment file {StorageKey} could not be deleted.",
                attachment.Id,
                attachment.StorageKey);
        }

        if (attachment.Activity is { Attachments: { } attachments })
        {
            attachments.Remove(attachment);
        }
    }

    public async Task RemoveAllAsync(Activity activity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(activity);

        if (activity.Attachments.Count == 0)
        {
            return;
        }

        var attachments = activity.Attachments.ToList();
        foreach (var attachment in attachments)
        {
            await RemoveAsync(attachment, cancellationToken);
        }
    }

    public IReadOnlyList<ActivityAttachmentMetadata> CreateMetadata(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);

        if (activity.Attachments.Count == 0)
        {
            return Array.Empty<ActivityAttachmentMetadata>();
        }

        return activity.Attachments
            .OrderByDescending(a => a.UploadedAtUtc)
            .Select(CreateMetadata)
            .ToList();
    }

    private ActivityAttachmentMetadata CreateMetadata(ActivityAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);

        var fileName = ActivityAttachmentValidator.SanitizeFileName(attachment.OriginalFileName);
        var downloadUrl = _fileUrlBuilder.CreateDownloadUrl(attachment.StorageKey, attachment.OriginalFileName, attachment.ContentType);
        var inlineUrl = _fileUrlBuilder.CreateInlineUrl(attachment.StorageKey, attachment.OriginalFileName, attachment.ContentType);

        return new ActivityAttachmentMetadata(
            attachment.Id,
            fileName,
            attachment.ContentType,
            attachment.FileSize,
            downloadUrl,
            inlineUrl,
            attachment.StorageKey,
            attachment.UploadedAtUtc,
            attachment.UploadedByUserId);
    }

    private static ActivityValidationException CreateCountExceededException()
    {
        var errors = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(Activity.Attachments)] =
            [
                $"A maximum of {MaxAttachmentsPerActivity} attachments is allowed per activity."
            ]
        };

        return new ActivityValidationException(errors);
    }

    private string ResolveAbsolutePath(string storageKey)
    {
        var relative = storageKey.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        return Path.Combine(_uploadRootProvider.RootPath, relative);
    }
}
