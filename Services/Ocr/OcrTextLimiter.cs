using System;

namespace ProjectManagement.Services.Ocr;

// SECTION: Common OCR text limiting helpers
public static class OcrTextLimiter
{
    /// <summary>What is kept of a project document's text.</summary>
    public const int MaxExtractedTextLength = 200_000;

    /// <summary>
    /// What is kept of a Document Repository PDF: the whole text of any real document (some
    /// 1,500 full pages), with a stop for a runaway file. How much of it is indexed is decided
    /// in the database (search_body_tsvector).
    /// </summary>
    public const int MaxDocumentTextLength = 5_000_000;

    public static string? CapExtractedText(string? text) => Cap(text, MaxExtractedTextLength);

    public static string? CapDocumentText(string? text) => Cap(text, MaxDocumentTextLength);

    private static string? Cap(string? text, int length)
        => text is not null && text.Length > length ? text[..length] : text;

    public static string? TrimForFailure(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        return value.Length > 1000 ? value[..1000] : value;
    }
}
