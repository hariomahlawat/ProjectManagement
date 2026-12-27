using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ProjectManagement.Utilities;

namespace ProjectManagement.Services.Activities;

public interface IActivityAttachmentValidator
{
    void Validate(ActivityAttachmentUpload upload);
}

internal sealed class ActivityAttachmentValidator : IActivityAttachmentValidator
{
    public const long MaxStandardAttachmentSizeBytes = 25 * 1024 * 1024; // 25 MB
    public const long MaxVideoAttachmentSizeBytes = 200 * 1024 * 1024; // 200 MB

    public const long MaxUploadBatchSizeBytes = 200 * 1024 * 1024; // 200 MB transport-safe activity batch

    // Backward-compatible alias for callers that only need the standard limit.
    public const long MaxAttachmentSizeBytes = MaxStandardAttachmentSizeBytes;

    private static readonly string[] AllowedContentTypeList =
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

    private static readonly HashSet<string> AllowedContentTypes = new(AllowedContentTypeList, StringComparer.OrdinalIgnoreCase);

    // SECTION: Browser fallback MIME handling
    private static readonly HashSet<string> UnknownContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        string.Empty,
        "application/octet-stream"
    };

    private static readonly string[] OfficeDocumentExtensions =
    {
        ".doc",
        ".docx",
        ".xls",
        ".xlsx",
        ".ppt",
        ".pptx"
    };

    private static readonly IReadOnlyDictionary<string, string[]> AllowedExtensionsByContentType =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["application/pdf"] = new[] { ".pdf" },
            ["application/msword"] = new[] { ".doc" },
            ["application/vnd.ms-excel"] = new[] { ".xls" },
            ["application/vnd.ms-powerpoint"] = new[] { ".ppt" },
            ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = new[] { ".docx" },
            ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = new[] { ".xlsx" },
            ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = new[] { ".pptx" },
            ["image/png"] = new[] { ".png" },
            ["image/jpeg"] = new[] { ".jpg", ".jpeg" },
            ["video/mp4"] = new[] { ".mp4" },
            ["video/quicktime"] = new[] { ".mov" },
            ["video/webm"] = new[] { ".webm" }
        };

    public void Validate(ActivityAttachmentUpload upload)
    {
        var errors = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        void AddError(string key, string message)
        {
            if (!errors.TryGetValue(key, out var list))
            {
                list = new List<string>();
                errors[key] = list;
            }

            list.Add(message);
        }

        if (upload is null)
        {
            AddError(string.Empty, "An attachment payload is required.");
            throw new ActivityValidationException(errors);
        }

        if (upload.Content is null)
        {
            AddError(nameof(upload.Content), "Attachment content stream is required.");
        }
        else if (!upload.Content.CanRead)
        {
            AddError(nameof(upload.Content), "Attachment content stream must be readable.");
        }

        if (string.IsNullOrWhiteSpace(upload.FileName))
        {
            AddError(nameof(upload.FileName), "File name is required.");
        }
        else if (upload.FileName.Length > 260)
        {
            AddError(nameof(upload.FileName), "File name must be 260 characters or fewer.");
        }

        // SECTION: File type validation
        var extension = string.IsNullOrWhiteSpace(upload.FileName)
            ? string.Empty
            : Path.GetExtension(upload.FileName);
        var contentType = ResolveContentType(upload.FileName, upload.ContentType);
        var hasAllowedContentType = AllowedContentTypes.Contains(contentType);

        if (!hasAllowedContentType)
        {
            AddError(nameof(upload.ContentType),
                "This file type is not allowed. Use PDF, Word, Excel, PowerPoint, PNG, JPG, MP4, MOV or WEBM.");
        }
        else if (IsUnknownContentType(NormalizeContentType(upload.ContentType)) &&
            !IsOfficeDocumentExtension(extension) &&
            upload.Length > 0 &&
            !StartsLike(contentType, upload.Content))
        {
            // Only the name says what this file is, so its first bytes must agree.
            AddError(nameof(upload.ContentType),
                $"The contents are not a {extension.TrimStart('.').ToUpperInvariant()} file. Open it to check, then save it again.");
        }

        if (!string.IsNullOrWhiteSpace(upload.FileName) &&
            hasAllowedContentType &&
            AllowedExtensionsByContentType.TryGetValue(contentType, out var allowedExtensions))
        {
            if (string.IsNullOrWhiteSpace(extension))
            {
                AddError(nameof(upload.FileName), "File must include an extension.");
            }
            else if (!allowedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                AddError(nameof(upload.FileName),
                    $"File extension does not match the declared file type. Allowed extensions: {string.Join(", ", allowedExtensions)}.");
            }
        }

        if (upload.Length <= 0)
        {
            AddError(nameof(upload.Length), "File must be larger than zero bytes.");
        }
        else
        {
            var maxBytes = GetMaxAttachmentSizeBytes(upload.FileName, contentType);
            if (upload.Length > maxBytes)
            {
                AddError(
                    nameof(upload.Length),
                    $"File exceeds the maximum size of {maxBytes / (1024 * 1024)} MB for this file type.");
            }
        }

        if (errors.Count > 0)
        {
            throw new ActivityValidationException(errors);
        }

        if (upload.Content is not null && upload.Content.CanSeek)
        {
            upload.Content.Seek(0, SeekOrigin.Begin);
        }
    }


    public static long GetMaxAttachmentSizeBytes(string? fileName, string? contentType)
    {
        var normalizedType = NormalizeContentType(contentType);
        var extension = string.IsNullOrWhiteSpace(fileName) ? string.Empty : Path.GetExtension(fileName);
        var isVideo = normalizedType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
                      || extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase)
                      || extension.Equals(".mov", StringComparison.OrdinalIgnoreCase)
                      || extension.Equals(".webm", StringComparison.OrdinalIgnoreCase);

        return isVideo ? MaxVideoAttachmentSizeBytes : MaxStandardAttachmentSizeBytes;
    }

    // SECTION: Content type helpers

    /// <summary>
    /// The browser's own answer, or the type the file name stands for when the browser does
    /// not know it (some computers have no program registered for PDF or video files).
    /// </summary>
    public static string ResolveContentType(string? fileName, string? contentType)
    {
        var normalized = NormalizeContentType(contentType);
        if (!IsUnknownContentType(normalized))
        {
            return normalized;
        }

        var extension = string.IsNullOrWhiteSpace(fileName) ? string.Empty : Path.GetExtension(fileName);
        return AllowedExtensionsByContentType
            .Where(pair => pair.Value.Contains(extension, StringComparer.OrdinalIgnoreCase))
            .Select(pair => pair.Key)
            .FirstOrDefault(normalized);
    }

    private static bool StartsLike(string contentType, Stream? content)
    {
        if (content is not { CanRead: true, CanSeek: true })
        {
            return false;
        }

        Span<byte> buffer = stackalloc byte[1024];
        content.Seek(0, SeekOrigin.Begin);
        var start = buffer[..content.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)];
        content.Seek(0, SeekOrigin.Begin);

        return contentType switch
        {
            // Readers accept a PDF whose header comes a little later than the first byte.
            "application/pdf" => start.IndexOf("%PDF-"u8) >= 0,
            "image/png" => start.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
            "image/jpeg" => start.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }),
            "video/webm" => start.StartsWith(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }),
            "video/mp4" => start.Length >= 8 && start[4..8].SequenceEqual("ftyp"u8),
            // Older QuickTime files have no ftyp box and begin with one of the others.
            "video/quicktime" => start.Length >= 8 && Encoding.ASCII.GetString(start[4..8]) is "ftyp" or "moov" or "mdat" or "wide" or "free" or "skip",
            _ => false
        };
    }

    private static string NormalizeContentType(string? contentType)
    {
        return string.IsNullOrWhiteSpace(contentType) ? string.Empty : contentType.Trim();
    }

    private static bool IsUnknownContentType(string contentType)
    {
        return UnknownContentTypes.Contains(contentType);
    }

    private static bool IsOfficeDocumentExtension(string? extension)
    {
        return !string.IsNullOrWhiteSpace(extension) &&
            OfficeDocumentExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    public static string SanitizeFileName(string fileName)
    {
        return FileNameSanitizer.Sanitize(fileName);
    }
}
