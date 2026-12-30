using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using ProjectManagement.Configuration;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure.Data;
using ProjectManagement.Services;
using ProjectManagement.Services.DocRepo;
using ProjectManagement.Utilities;

namespace ProjectManagement.Application.Ipr;

public sealed class IprWriteService : IIprWriteService
{
    private const string ConcurrencyConflictMessage = "The record was modified by another user. Please reload and try again.";
    private const string RowVersionRequiredMessage = "Row version must be supplied for this operation.";
    private const string FilingNumberUniqueConstraintName = "UX_IprRecords_FilingNumber_Type";

    private readonly ApplicationDbContext _db;
    private readonly IClock _clock;
    private readonly IprAttachmentStorage _storage;
    private readonly IprAttachmentOptions _options;
    private readonly IDocRepoIngestionService _docRepoIngestionService;
    private readonly IAuditService _audit;
    private readonly IUserContext _userContext;
    private readonly ILogger<IprWriteService>? _logger;

    public IprWriteService(
    ApplicationDbContext db,
    IClock clock,
    IprAttachmentStorage storage,
    IOptions<IprAttachmentOptions> options,
    IDocRepoIngestionService docRepoIngestionService,
    IAuditService audit,
    IUserContext userContext,
    ILogger<IprWriteService>? logger = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _docRepoIngestionService = docRepoIngestionService ?? throw new ArgumentNullException(nameof(docRepoIngestionService));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _userContext = userContext ?? throw new ArgumentNullException(nameof(userContext));
        _logger = logger;
    }


    public async Task<IprRecord> CreateAsync(IprRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        var normalized = NormalizeRecord(record);
        await EnsureProjectAvailableAsync(normalized.ProjectId, cancellationToken);
        await EnsureUniqueFilingNumberAsync(normalized.IprFilingNumber, normalized.Type, null, cancellationToken);
        ValidateStatus(normalized.Status, normalized.FiledAtUtc, normalized.GrantedAtUtc);

        normalized.ClearAttachments();
        normalized.Entity.Id = 0;
        normalized.Entity.RowVersion = Array.Empty<byte>();

        _db.IprRecords.Add(normalized.Entity);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsFilingNumberUniqueConstraintViolation(ex))
        {
            throw new IprValidationException(
                IprValidationCode.DuplicateFilingNumber,
                "An IPR record with the same filing number and type already exists.",
                ex);
        }

        await AuditAsync("Ipr.RecordCreated", normalized.Entity);
        return normalized.Entity;
    }

    public async Task<IprRecord?> UpdateAsync(IprRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        var existing = await _db.IprRecords.FirstOrDefaultAsync(x => x.Id == record.Id, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        if (record.RowVersion is not { Length: > 0 })
        {
            throw new InvalidOperationException(RowVersionRequiredMessage);
        }

        var normalized = NormalizeRecord(record);
        await EnsureProjectAvailableAsync(normalized.ProjectId, cancellationToken);
        await EnsureUniqueFilingNumberAsync(normalized.IprFilingNumber, normalized.Type, record.Id, cancellationToken);
        ValidateStatus(normalized.Status, normalized.FiledAtUtc, normalized.GrantedAtUtc);

        _db.Entry(existing).Property(x => x.RowVersion).OriginalValue = record.RowVersion;

        var changes = DescribeChanges(existing, normalized.Entity);

        existing.IprFilingNumber = normalized.IprFilingNumber;
        existing.Title = normalized.Title;
        existing.Notes = normalized.Notes;
        existing.Type = normalized.Type;
        existing.Status = normalized.Status;
        existing.FiledBy = normalized.FiledBy;
        existing.FiledAtUtc = normalized.FiledAtUtc;
        existing.GrantedAtUtc = normalized.GrantedAtUtc;
        existing.ProjectId = normalized.ProjectId;

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _logger?.LogWarning(ex, "Concurrency conflict when updating IPR record {RecordId}.", record.Id);
            throw new InvalidOperationException(ConcurrencyConflictMessage, ex);
        }
        catch (DbUpdateException ex) when (IsFilingNumberUniqueConstraintViolation(ex))
        {
            throw new IprValidationException(
                IprValidationCode.DuplicateFilingNumber,
                "An IPR record with the same filing number and type already exists.",
                ex);
        }

        if (changes.Count > 0)
        {
            await AuditAsync("Ipr.RecordUpdated", existing, "Changes", string.Join("; ", changes));
        }

        return existing;
    }

    public async Task<IprRecord?> RecordGrantAsync(int id, DateOnly grantedOn, CancellationToken cancellationToken = default)
    {
        var record = await _db.IprRecords.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (record is null)
        {
            return null;
        }

        // Only the outcome is written, so nobody's other changes are overwritten; an outcome that
        // someone else recorded in the meantime is kept.
        if (IprStatusPolicy.Normalize(record.Status) != IprStatus.Filed)
        {
            throw new InvalidOperationException("This record already has an outcome. Use Edit to correct it.");
        }

        var grantedAtUtc = new DateTimeOffset(grantedOn.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        ValidateStatus(IprStatus.Granted, record.FiledAtUtc, grantedAtUtc);

        record.Status = IprStatus.Granted;
        record.GrantedAtUtc = grantedAtUtc;

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _logger?.LogWarning(ex, "Concurrency conflict when recording the grant of IPR record {RecordId}.", id);
            throw new InvalidOperationException(ConcurrencyConflictMessage, ex);
        }

        await AuditAsync(
            "Ipr.RecordUpdated",
            record,
            "Changes",
            $"Status: Filed → Granted; Granted on: none → {grantedOn.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}");
        return record;
    }

    public async Task<bool> DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        if (rowVersion is not { Length: > 0 })
        {
            throw new InvalidOperationException(RowVersionRequiredMessage);
        }

        var record = await _db.IprRecords
            .Include(x => x.Attachments)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (record is null)
        {
            return false;
        }

        var attachmentKeys = record.Attachments.Select(a => a.StorageKey).ToList();
        _db.Entry(record).Property(x => x.RowVersion).OriginalValue = rowVersion;
        _db.IprRecords.Remove(record);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _logger?.LogWarning(ex, "Concurrency conflict when deleting IPR record {RecordId}.", id);
            throw new InvalidOperationException(ConcurrencyConflictMessage, ex);
        }

        foreach (var key in attachmentKeys)
        {
            _storage.Delete(key);
        }

        await AuditAsync("Ipr.RecordDeleted", record, "PdfCount", attachmentKeys.Count.ToString(CultureInfo.InvariantCulture));
        return true;
    }

    public async Task<IprAttachment> AddAttachmentAsync(
        int iprRecordId,
        Stream content,
        string originalFileName,
        string? contentType,
        string uploadedByUserId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(uploadedByUserId))
        {
            throw new ArgumentException("Uploaded by user id is required.", nameof(uploadedByUserId));
        }

        uploadedByUserId = uploadedByUserId.Trim();

        var record = await _db.IprRecords.FirstOrDefaultAsync(x => x.Id == iprRecordId, cancellationToken)
            ?? throw new InvalidOperationException($"IPR record {iprRecordId} was not found.");

        var normalizedContentType = NormalizeContentType(contentType);
        EnsureContentTypeAllowed(normalizedContentType);

        var storageResult = await _storage.SaveAsync(
            iprRecordId,
            content,
            originalFileName,
            normalizedContentType,
            _options.MaxFileSizeBytes,
            cancellationToken);

        var attachment = new IprAttachment
        {
            IprRecordId = record.Id,
            StorageKey = storageResult.StorageKey,
            OriginalFileName = storageResult.FileName,
            ContentType = storageResult.ContentType,
            FileSize = storageResult.FileSize,
            UploadedByUserId = uploadedByUserId,
            UploadedAtUtc = _clock.UtcNow,
        };

        _db.IprAttachments.Add(attachment);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            _storage.Delete(storageResult.StorageKey);
            throw;
        }

        await AuditAsync("Ipr.AttachmentAdded", record, "FileName", attachment.OriginalFileName);

        if (string.Equals(storageResult.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await using var pdfStream = await _storage.OpenReadAsync(storageResult.StorageKey, cancellationToken);
                await _docRepoIngestionService.IngestExternalPdfAsync(
                    pdfStream,
                    attachment.OriginalFileName,
                    "IPR",
                    attachment.Id.ToString(CultureInfo.InvariantCulture),
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to ingest IPR attachment {AttachmentId} into the document repository.", attachment.Id);
            }
        }

        return attachment;
    }

    public async Task<bool> DeleteAttachmentAsync(int attachmentId, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        if (rowVersion is not { Length: > 0 })
        {
            throw new InvalidOperationException(RowVersionRequiredMessage);
        }

        var attachment = await _db.IprAttachments
            .Include(x => x.Record)
            .FirstOrDefaultAsync(x => x.Id == attachmentId, cancellationToken);
        if (attachment is null)
        {
            return false;
        }

        var record = attachment.Record;
        var storageKey = attachment.StorageKey;
        _db.Entry(attachment).Property(x => x.RowVersion).OriginalValue = rowVersion;
        _db.IprAttachments.Remove(attachment);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _logger?.LogWarning(ex, "Concurrency conflict when deleting attachment {AttachmentId}.", attachmentId);
            throw new InvalidOperationException(ConcurrencyConflictMessage, ex);
        }

        _storage.Delete(storageKey);
        await AuditAsync("Ipr.AttachmentRemoved", record, "FileName", attachment.OriginalFileName);
        return true;
    }

    // Best effort, as for other edits: the change is already saved, so a failed audit entry is
    // logged and never shown to the user as a failed save.
    private async Task AuditAsync(string action, IprRecord record, string? key = null, string? value = null)
    {
        var data = new Dictionary<string, string?>
        {
            ["IprRecordId"] = record.Id.ToString(CultureInfo.InvariantCulture),
            ["FilingNumber"] = record.IprFilingNumber,
            ["Title"] = record.Title,
            ["Type"] = record.Type.ToString()
        };
        if (key is not null)
        {
            data[key] = value;
        }

        try
        {
            await _audit.LogAsync(action, userId: _userContext.UserId, userName: _userContext.User.Identity?.Name, data: data);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "The audit entry {Action} for IPR record {RecordId} could not be written.", action, record.Id);
        }
    }

    // What an edit changed, in the words the audit log shows. Long texts are named, not repeated.
    private static List<string> DescribeChanges(IprRecord before, IprRecord after)
    {
        var changes = new List<string>();

        void Add(string label, string? from, string? to)
        {
            if (!string.Equals(from ?? string.Empty, to ?? string.Empty, StringComparison.Ordinal))
            {
                changes.Add($"{label}: {(string.IsNullOrEmpty(from) ? "none" : from)} → {(string.IsNullOrEmpty(to) ? "none" : to)}");
            }
        }

        static string? Day(DateTimeOffset? value) => value?.UtcDateTime.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

        Add("Filing number", before.IprFilingNumber, after.IprFilingNumber);
        Add("Title", before.Title, after.Title);
        Add("Category", before.Type.ToString(), after.Type.ToString());
        Add("Status", IprStatusPolicy.Normalize(before.Status).ToString(), after.Status.ToString());
        Add("Filed on", Day(before.FiledAtUtc), Day(after.FiledAtUtc));
        Add("Granted on", Day(before.GrantedAtUtc), Day(after.GrantedAtUtc));
        Add("Filed by", before.FiledBy, after.FiledBy);
        if (before.ProjectId != after.ProjectId) changes.Add("Project link changed");
        if (!string.Equals(before.Notes ?? string.Empty, after.Notes ?? string.Empty, StringComparison.Ordinal)) changes.Add("Remarks changed");
        return changes;
    }

    private async Task EnsureUniqueFilingNumberAsync(string filingNumber, IprType type, int? excludeId, CancellationToken cancellationToken)
    {
        var canonical = filingNumber.ToUpperInvariant();
        var existingStatuses = await _db.IprRecords
            .AsNoTracking()
            .Where(x => x.IprFilingNumber.ToUpper() == canonical &&
                        x.Type == type &&
                        (!excludeId.HasValue || x.Id != excludeId.Value))
            .Select(x => x.Status)
            .Take(1)
            .ToListAsync(cancellationToken);

        if (existingStatuses.Count > 0)
        {
            // A closed record is hidden from the default register view, so name its status
            // to tell the editor where to find it.
            var existingStatus = existingStatuses[0];
            throw new IprValidationException(
                IprValidationCode.DuplicateFilingNumber,
                IprStatusPolicy.IsClosed(existingStatus)
                    ? $"A {existingStatus.ToString().ToLowerInvariant()} IPR record with the same filing number and type already exists. Filter the register by {existingStatus} to find it."
                    : "An IPR record with the same filing number and type already exists.");
        }
    }

    private static bool IsFilingNumberUniqueConstraintViolation(DbUpdateException exception)
    {
        if (exception.InnerException is PostgresException postgres)
        {
            return postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                string.Equals(postgres.ConstraintName, FilingNumberUniqueConstraintName, StringComparison.Ordinal);
        }

        if (exception.InnerException is DbException dbException)
        {
            if (string.Equals(dbException.GetType().Name, "SqlException", StringComparison.Ordinal))
            {
                var numberProperty = dbException.GetType().GetProperty("Number");
                if (numberProperty?.GetValue(dbException) is int sqlNumber && (sqlNumber == 2601 || sqlNumber == 2627))
                {
                    if (!string.IsNullOrEmpty(dbException.Message) &&
                        dbException.Message.IndexOf(FilingNumberUniqueConstraintName, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }

            var sqlStateProperty = dbException.GetType().GetProperty("SqlState");
            if (sqlStateProperty?.GetValue(dbException) is string sqlState &&
                string.Equals(sqlState, PostgresErrorCodes.UniqueViolation, StringComparison.Ordinal))
            {
                var constraintProperty = dbException.GetType().GetProperty("ConstraintName");
                if (constraintProperty?.GetValue(dbException) is string constraintName &&
                    string.Equals(constraintName, FilingNumberUniqueConstraintName, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            if (!string.IsNullOrEmpty(dbException.Message) &&
                dbException.Message.IndexOf(FilingNumberUniqueConstraintName, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (!string.IsNullOrEmpty(dbException.Source) &&
                dbException.Source.IndexOf(FilingNumberUniqueConstraintName, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        var message = exception.InnerException?.Message ?? exception.Message;
        return message.IndexOf(FilingNumberUniqueConstraintName, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private async Task EnsureProjectAvailableAsync(int? projectId, CancellationToken cancellationToken)
    {
        if (!projectId.HasValue)
        {
            return;
        }

        var exists = await _db.Projects
            .AsNoTracking()
            .Where(IprProjectEligibilityPolicy.EligibleProjectPredicate)
            .AnyAsync(project => project.Id == projectId.Value, cancellationToken);

        if (exists)
        {
            return;
        }

        var isRepeatBuild = await _db.Projects
            .AsNoTracking()
            .Where(project => project.Id == projectId.Value && !project.IsDeleted)
            .Select(project => project.IsBuild)
            .SingleOrDefaultAsync(cancellationToken);

        throw new IprValidationException(
            IprValidationCode.ProjectNotAvailable,
            isRepeatBuild
                ? "IPR cannot be linked to a Repeat Build project. Select the original project or leave the IPR record unassigned."
                : "The selected project is no longer available. Select another project.");
    }

    private void ValidateStatus(IprStatus status, DateTimeOffset? filedAtUtc, DateTimeOffset? grantedAtUtc)
    {
        var todayIst = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_clock.UtcNow, TimeZoneHelper.GetIst()).DateTime);
        var filedDate = filedAtUtc.HasValue
            ? DateOnly.FromDateTime(filedAtUtc.Value.UtcDateTime)
            : (DateOnly?)null;
        var grantedDate = grantedAtUtc.HasValue
            ? DateOnly.FromDateTime(grantedAtUtc.Value.UtcDateTime)
            : (DateOnly?)null;

        if (!filedDate.HasValue)
        {
            throw new IprValidationException(
                IprValidationCode.FiledDateRequired,
                "Filed date is required.");
        }

        if (filedDate.Value > todayIst)
        {
            throw new IprValidationException(
                IprValidationCode.FiledDateInFuture,
                "Filed date cannot be in the future.");
        }

        if (status == IprStatus.Granted && !grantedDate.HasValue)
        {
            throw new IprValidationException(
                IprValidationCode.GrantDateRequired,
                "Grant / registration date is required once the record is granted.");
        }

        if (grantedDate.HasValue && grantedDate.Value > todayIst)
        {
            throw new IprValidationException(
                IprValidationCode.GrantDateInFuture,
                "Grant / registration date cannot be in the future.");
        }

        if (grantedDate.HasValue && grantedDate.Value < filedDate.Value)
        {
            throw new IprValidationException(
                IprValidationCode.GrantDateBeforeFilingDate,
                "Grant / registration date cannot be earlier than the filing date.");
        }
    }

    private void EnsureContentTypeAllowed(string contentType)
    {
        if (string.Equals(contentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (_options.AllowedContentTypes is { Count: > 0 } allowed &&
            !allowed.Any(item => string.Equals(item, contentType, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Only PDF attachments are allowed.");
        }
    }

    private static string NormalizeContentType(string? contentType)
    {
        var normalized = string.IsNullOrWhiteSpace(contentType)
            ? "application/octet-stream"
            : contentType.Trim();
        return normalized;
    }

    private static NormalizedRecord NormalizeRecord(IprRecord source)
    {
        var entity = new IprRecord
        {
            Id = source.Id,
            IprFilingNumber = NormalizeFilingNumber(source.IprFilingNumber),
            Title = NormalizeTitle(source.Title),
            Notes = string.IsNullOrWhiteSpace(source.Notes) ? null : source.Notes.Trim(),
            Type = source.Type,
            Status = IprStatusPolicy.Normalize(source.Status),
            FiledBy = string.IsNullOrWhiteSpace(source.FiledBy) ? null : source.FiledBy.Trim(),
            FiledAtUtc = source.FiledAtUtc?.ToUniversalTime(),
            GrantedAtUtc = source.Status == IprStatus.Granted
                ? source.GrantedAtUtc?.ToUniversalTime()
                : null,
            ProjectId = source.ProjectId > 0 ? source.ProjectId : null,
            RowVersion = source.RowVersion ?? Array.Empty<byte>(),
        };

        return new NormalizedRecord(entity);
    }

    private static string NormalizeFilingNumber(string? filingNumber)
    {
        if (string.IsNullOrWhiteSpace(filingNumber))
        {
            throw new IprValidationException(
                IprValidationCode.FilingNumberRequired,
                "Filing number is required.");
        }

        var segments = filingNumber
            .Trim()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        return string.Join(' ', segments).ToUpperInvariant();
    }

    private static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new IprValidationException(
                IprValidationCode.TitleRequired,
                "Title is required.");
        }

        return title.Trim();
    }

    private sealed class NormalizedRecord
    {
        public NormalizedRecord(IprRecord entity)
        {
            Entity = entity;
        }

        public IprRecord Entity { get; }

        public string IprFilingNumber => Entity.IprFilingNumber;
        public string? Title => Entity.Title;
        public string? Notes => Entity.Notes;
        public IprType Type => Entity.Type;
        public IprStatus Status => Entity.Status;
        public string? FiledBy => Entity.FiledBy;
        public DateTimeOffset? FiledAtUtc => Entity.FiledAtUtc;
        public DateTimeOffset? GrantedAtUtc => Entity.GrantedAtUtc;
        public int? ProjectId => Entity.ProjectId;

        public void ClearAttachments()
        {
            Entity.Attachments.Clear();
        }
    }
}
