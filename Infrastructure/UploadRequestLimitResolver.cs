using Microsoft.Extensions.Configuration;
using ProjectManagement.Configuration;
using ProjectManagement.Services;
using ProjectManagement.Services.ActionTasks;
using ProjectManagement.Services.Activities;

namespace ProjectManagement.Infrastructure;

/// <summary>
/// Resolves the transport-level request-body ceiling from the largest configured upload
/// workflow. Feature services remain responsible for enforcing their own lower file and
/// batch limits.
/// </summary>
internal static class UploadRequestLimitResolver
{
    internal const long OneMebibyte = 1024L * 1024L;
    internal const long MultipartOverheadBytes = 8L * OneMebibyte;
    internal const long MinimumRequestBodyBytes = 32L * OneMebibyte;

    public static long Resolve(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var documentLimitMegabytes = Math.Max(
            0,
            configuration.GetValue<int?>("ProjectDocuments:MaxSizeMb") ?? 0);
        var documentBatchMegabytes = Math.Max(
            0,
            configuration.GetValue<int?>("ProjectDocuments:MaxBatchSizeMb") ?? new ProjectDocumentOptions().MaxBatchSizeMb);

        var configuredLimits = new[]
        {
            checked(documentLimitMegabytes * OneMebibyte),
            checked(documentBatchMegabytes * OneMebibyte),
            ReadPositiveInt64(configuration, "ProjectVideos:MaxFileSizeBytes"),
            ReadPositiveInt64(configuration, "ProjectPhotos:MaxFileSizeBytes"),
            ReadPositiveInt64(configuration, "ProjectOfficeReports:VisitPhotos:MaxBatchSizeBytes"),
            ReadPositiveInt64(configuration, "ProjectOfficeReports:VisitPhotos:MaxFileSizeBytes"),
            ReadPositiveInt64(configuration, "ProjectOfficeReports:SocialMediaPhotos:MaxBatchSizeBytes"),
            ReadPositiveInt64(configuration, "ProjectOfficeReports:SocialMediaPhotos:MaxFileSizeBytes"),
            ReadPositiveInt64(configuration, "IprAttachments:MaxFileSizeBytes"),
            ReadPositiveInt64(configuration, "FfcAttachments:MaxFileSizeBytes"),
            ReadPositiveInt64(configuration, "DocRepo:MaxFileSizeBytes"),
            ReadPositiveInt64(configuration, "MediaLibrary:Processing:MaxImageFileSizeBytes"),
            ChatAttachmentLimit(configuration),
            // Fixed totals that no setting lowers.
            ActionTaskCollaborationService.MaxTotalFileSizeBytes,
            ProjectCommentService.MaxTotalAttachmentSizeBytes,
            ActivityAttachmentValidator.MaxUploadBatchSizeBytes
        };

        var largestConfiguredUpload = configuredLimits.Max();
        if (largestConfiguredUpload <= 0)
        {
            return MinimumRequestBodyBytes;
        }

        return checked(
            Math.Max(
                MinimumRequestBodyBytes,
                largestConfiguredUpload + MultipartOverheadBytes));
    }

    /// <summary>Chat attachments count only while switched on (Chat:Attachments:Enabled).</summary>
    private static long ChatAttachmentLimit(IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("Chat:Attachments:Enabled"))
        {
            return 0;
        }

        var megabytes = configuration.GetValue<int?>("Chat:Attachments:MaxFileMb") ?? 100;
        return Math.Max(0, megabytes) * OneMebibyte;
    }

    private static long ReadPositiveInt64(IConfiguration configuration, string key)
        => Math.Max(0L, configuration.GetValue<long?>(key) ?? 0L);
}
