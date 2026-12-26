using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Data.DocRepo;
using ProjectManagement.Services.Ocr;

namespace ProjectManagement.Services.DocRepo;

/// <summary>
/// Reads again the documents whose text was cut at the old limit of 200,000 characters, so the
/// rest of a long PDF can be found too. The worker runs it once per start, when nothing is
/// waiting. A document keeps its status and its present text until a longer one has been read:
/// a file that is missing or fails now loses nothing, unlike a document queued again.
/// </summary>
public sealed class DocRepoFullTextCatchUp
{
    // Text of exactly this length was cut there.
    public const int OldTextLimit = OcrTextLimiter.MaxExtractedTextLength;

    private readonly ApplicationDbContext _db;
    private readonly IDocumentOcrRunner _runner;
    private readonly IClock _clock;

    public DocRepoFullTextCatchUp(ApplicationDbContext db, IDocumentOcrRunner runner, IClock clock)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public Task<List<Guid>> FindCutShortAsync(CancellationToken cancellationToken)
        => _db.DocumentTexts.AsNoTracking()
            .Where(text => text.OcrText != null && text.OcrText.Length == OldTextLimit
                && !text.Document.IsDeleted
                && text.Document.OcrStatus == DocOcrStatus.Succeeded)
            .OrderBy(text => text.DocumentId)
            .Select(text => text.DocumentId)
            .ToListAsync(cancellationToken);

    /// <summary>Reads one document again; true when its longer text was saved.</summary>
    public async Task<bool> ReadAgainAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var document = await _db.Documents.AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == documentId && !d.IsDeleted && d.OcrStatus == DocOcrStatus.Succeeded, cancellationToken);
        if (document is null)
        {
            return false;
        }

        var result = await _runner.RunAsync(document, cancellationToken);
        var text = result.Success ? OcrTextLimiter.CapDocumentText(result.Text) : null;
        if (text is null || text.Length <= OldTextLimit)
        {
            return false;
        }

        // Only if it is still the same file with its cut text: it may have been replaced,
        // deleted or read by another process meanwhile.
        var now = _clock.UtcNow.UtcDateTime;
        return await _db.DocumentTexts
            .Where(t => t.DocumentId == documentId
                && t.OcrText != null && t.OcrText.Length == OldTextLimit
                && !t.Document.IsDeleted
                && t.Document.OcrStatus == DocOcrStatus.Succeeded
                && t.Document.Sha256 == document.Sha256)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(t => t.OcrText, text)
                .SetProperty(t => t.UpdatedAtUtc, now), cancellationToken) == 1;
    }
}
