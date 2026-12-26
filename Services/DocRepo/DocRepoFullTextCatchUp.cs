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
    // Text of exactly this length was cut there. The old cut counted as C# does, where a character
    // such as an emoji is two; PostgreSQL counts it as one, so the length is checked here.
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

    public async Task<List<Guid>> FindCutShortAsync(CancellationToken cancellationToken)
    {
        var candidates = _db.DocumentTexts.AsNoTracking()
            .Where(text => text.OcrText != null
                && text.OcrText.Length <= OldTextLimit && text.OcrText.Length >= OldTextLimit / 2
                && !text.Document.IsDeleted
                && text.Document.OcrStatus == DocOcrStatus.Succeeded)
            .OrderBy(text => text.DocumentId)
            .Select(text => new { text.DocumentId, text.OcrText })
            .AsAsyncEnumerable();

        var cut = new List<Guid>();
        await foreach (var candidate in candidates.WithCancellation(cancellationToken))
        {
            if (candidate.OcrText!.Length == OldTextLimit)
            {
                cut.Add(candidate.DocumentId);
            }
        }

        return cut;
    }

    /// <summary>Reads one document again; true when its longer text was saved.</summary>
    public async Task<bool> ReadAgainAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var document = await _db.Documents.AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == documentId && !d.IsDeleted && d.OcrStatus == DocOcrStatus.Succeeded, cancellationToken);
        var present = await _db.DocumentTexts.AsNoTracking()
            .Where(t => t.DocumentId == documentId)
            .Select(t => new { t.OcrText, t.UpdatedAtUtc })
            .FirstOrDefaultAsync(cancellationToken);
        if (document is null || present?.OcrText?.Length != OldTextLimit)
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
                && t.OcrText != null && t.UpdatedAtUtc == present.UpdatedAtUtc
                && !t.Document.IsDeleted
                && t.Document.OcrStatus == DocOcrStatus.Succeeded
                && t.Document.Sha256 == document.Sha256)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(t => t.OcrText, text)
                .SetProperty(t => t.UpdatedAtUtc, now), cancellationToken) == 1;
    }
}
