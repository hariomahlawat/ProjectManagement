using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;

namespace ProjectManagement.Services.Chat;

/// <summary>The latest message of a conversation, as the lists show it under the name.</summary>
public sealed record ChatLastMessage(long Id, string SenderUserId, string Preview, DateTimeOffset SentUtc);

/// <summary>
/// Loads the opening words of given messages for the contact and group lists. Callers pick the
/// ids (the newest message the caller may read in each conversation); this only reads them.
/// </summary>
public static class ChatLastMessages
{
    public const int PreviewLength = 80;

    public static async Task<IReadOnlyDictionary<long, ChatLastMessage>> LoadAsync(
        ApplicationDbContext db, IReadOnlyCollection<long> messageIds, CancellationToken cancellationToken)
    {
        if (messageIds.Count == 0)
        {
            return new Dictionary<long, ChatLastMessage>();
        }

        var rows = await db.ChatMessages
            .AsNoTracking()
            .Where(m => messageIds.Contains(m.Id) && m.UnsentUtc == null)
            .Select(m => new
            {
                m.Id,
                m.SenderUserId,
                m.SentUtc,
                // Only the start is needed; a 4,000-character message is not read whole.
                Start = m.Body.Length > PreviewLength * 2 ? m.Body.Substring(0, PreviewLength * 2) : m.Body,
                Files = db.ChatAttachments.Count(a => a.MessageId == m.Id && a.RemovedUtc == null),
            })
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(r => r.Id, r => new ChatLastMessage(r.Id, r.SenderUserId, Preview(r.Start, r.Files), r.SentUtc));
    }

    /// <summary>One line: line breaks become spaces; a message of files only says so.</summary>
    internal static string Preview(string? body, int files)
    {
        var text = string.Join(' ', (body ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0)
        {
            return files switch { 0 => string.Empty, 1 => "Sent a file", _ => $"Sent {files} files" };
        }

        return text.Length <= PreviewLength ? text : text[..PreviewLength].TrimEnd() + "…";
    }
}
