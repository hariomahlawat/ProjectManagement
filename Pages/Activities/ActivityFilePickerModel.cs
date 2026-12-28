using System;
using System.Collections.Generic;
using System.Linq;
using ProjectManagement.Services.Activities;

namespace ProjectManagement.Pages.Activities;

/// <summary>
/// What the shared file chooser (<c>_ActivityFilePicker</c>) needs: the form and the activity
/// page both add files through it, so the two look and behave the same.
/// </summary>
public sealed record ActivityFilePickerModel(
    string InputId,
    string InputName,
    int RemainingSlots,
    string Prompt,
    string? Error = null)
{
    private static readonly IReadOnlyList<string> Extensions = new[]
    {
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "png", "jpg", "jpeg", "mp4", "mov", "webm"
    };

    private static readonly IReadOnlyList<string> ContentTypes = new[]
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

    public string AllowedContentTypes => string.Join(',', ContentTypes);

    public string AllowedExtensions => string.Join(',', Extensions);

    public string Accept => string.Join(',', ContentTypes.Concat(Extensions.Select(extension => "." + extension)));

    public long MaxStandardBytes => ActivityAttachmentValidator.MaxStandardAttachmentSizeBytes;

    public long MaxVideoBytes => ActivityAttachmentValidator.MaxVideoAttachmentSizeBytes;

    public long MaxBatchBytes => ActivityAttachmentValidator.MaxUploadBatchSizeBytes;

    public int MaxStandardMegabytes => (int)Math.Ceiling(MaxStandardBytes / (1024m * 1024m));

    public int MaxVideoMegabytes => (int)Math.Ceiling(MaxVideoBytes / (1024m * 1024m));

    public int MaxBatchMegabytes => (int)(MaxBatchBytes / (1024 * 1024));
}
