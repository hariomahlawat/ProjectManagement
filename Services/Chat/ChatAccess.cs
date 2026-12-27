using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ProjectManagement.Data;

namespace ProjectManagement.Services.Chat;

/// <summary>
/// Whether the chat button is shown to an account. Chat reaches only active human accounts
/// (<see cref="ChatService.IsReachable"/>): a test or service account is in nobody's contact
/// list and cannot be written to, so offering it chat leads nowhere. The answer is remembered
/// for a few minutes per account, so the layout does not ask the database on every page.
/// This only hides the button; the chat API keeps its own checks.
/// </summary>
public sealed class ChatAccess
{
    private static readonly TimeSpan Remembered = TimeSpan.FromMinutes(5);

    private readonly ApplicationDbContext _db;
    private readonly IMemoryCache _cache;

    public ChatAccess(ApplicationDbContext db, IMemoryCache cache)
    {
        _db = db;
        _cache = cache;
    }

    public async Task<bool> ShowsChatAsync(string? userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return false;
        }

        var key = "chat-shown:" + userId;
        if (_cache.TryGetValue(key, out bool shown))
        {
            return shown;
        }

        var account = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.AccountKind, u.IsDisabled, u.PendingDeletion })
            .SingleOrDefaultAsync(cancellationToken);
        shown = account is not null && ChatService.IsReachable(account.AccountKind, account.IsDisabled, account.PendingDeletion);
        _cache.Set(key, shown, Remembered);
        return shown;
    }
}
