using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using ProjectManagement.Application.Ipr;
using ProjectManagement.Configuration;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure.Data;

namespace ProjectManagement.Areas.ProjectOfficeReports.Pages.Ipr;

[Authorize(Policy = Policies.Ipr.View)]
public sealed class DownloadModel : PageModel
{
    private readonly ApplicationDbContext _db;
    private readonly IprAttachmentStorage _storage;
    private readonly ILogger<DownloadModel> _logger;

    public DownloadModel(
        ApplicationDbContext db,
        IprAttachmentStorage storage,
        ILogger<DownloadModel> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The PDF that could not be read; null when the record no longer has it.</summary>
    public string? FileName { get; private set; }

    public string RecordUrl { get; private set; } = "/ProjectOfficeReports/Ipr";

    // The file opens in its own tab, so a failure must explain itself there.
    private PageResult NotAvailable(int iprRecordId, string? fileName)
    {
        FileName = fileName;
        RecordUrl = $"/ProjectOfficeReports/Ipr?tab=records&selectedRecordId={iprRecordId.ToString(CultureInfo.InvariantCulture)}";
        return new PageResult { StatusCode = StatusCodes.Status404NotFound };
    }

    public async Task<IActionResult> OnGetAsync(
        int iprRecordId,
        int attachmentId,
        CancellationToken cancellationToken)
    {
        if (iprRecordId <= 0 || attachmentId <= 0)
        {
            return NotFound();
        }

        var attachment = await _db.IprAttachments
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.IprRecordId == iprRecordId &&
                     x.Id == attachmentId &&
                     !x.IsArchived,
                cancellationToken);

        if (attachment is null)
        {
            return NotAvailable(iprRecordId, null);
        }

        if (string.IsNullOrWhiteSpace(attachment.StorageKey))
        {
            return NotAvailable(iprRecordId, SanitizeFileName(attachment.OriginalFileName));
        }

        Stream stream;
        try
        {
            stream = await _storage.OpenReadAsync(attachment.StorageKey, cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogWarning(
                ex,
                "Unable to open IPR attachment {AttachmentId} for record {RecordId}.",
                attachmentId,
                iprRecordId);
            return NotAvailable(iprRecordId, SanitizeFileName(attachment.OriginalFileName));
        }

        var downloadName = SanitizeFileName(attachment.OriginalFileName);
        var contentType = string.IsNullOrWhiteSpace(attachment.ContentType)
            ? "application/octet-stream"
            : attachment.ContentType;
        var isPdf = string.Equals(contentType, "application/pdf", StringComparison.OrdinalIgnoreCase) ||
                    downloadName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

        var result = new FileStreamResult(stream, contentType)
        {
            EnableRangeProcessing = true
        };

        if (isPdf)
        {
            var contentDisposition = new ContentDispositionHeaderValue("inline");
            contentDisposition.SetHttpFileName(downloadName);
            Response.Headers[HeaderNames.ContentDisposition] = contentDisposition.ToString();
        }
        else
        {
            result.FileDownloadName = downloadName;
        }

        // As the Document Repository does: a shared computer keeps no copy.
        Response.Headers[HeaderNames.CacheControl] = "private, no-store";
        return result;
    }

    private static string SanitizeFileName(string? original)
    {
        if (string.IsNullOrWhiteSpace(original))
        {
            return "attachment.pdf";
        }

        var fileName = Path.GetFileName(original);
        return string.IsNullOrWhiteSpace(fileName) ? "attachment.pdf" : fileName;
    }
}
