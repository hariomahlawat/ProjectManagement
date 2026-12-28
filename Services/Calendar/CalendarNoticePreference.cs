using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Models.Notifications;

namespace ProjectManagement.Services.Calendar;

/// <summary>
/// A person's own choice about event notices, on My account. On unless switched off. One switch
/// covers the morning notice and the ones about a change, since the second only corrects the first.
/// </summary>
public sealed class CalendarNoticePreference(ApplicationDbContext db)
{
    internal static readonly NotificationKind[] Kinds = { NotificationKind.CalendarEventsComing, NotificationKind.CalendarEventChanged };

    public async Task<bool> IsOnAsync(string userId, CancellationToken cancellationToken = default) =>
        !await db.UserNotificationPreferences.AsNoTracking()
            .AnyAsync(choice => choice.UserId == userId && choice.Kind == NotificationKind.CalendarEventsComing && !choice.Allow, cancellationToken);

    public async Task SetAsync(string userId, bool on, CancellationToken cancellationToken = default)
    {
        try
        {
            await StoreAsync(userId, on, cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two clicks at once, both adding the first choice: now it is there to be changed.
            db.ChangeTracker.Clear();
            await StoreAsync(userId, on, cancellationToken);
        }
    }

    private async Task StoreAsync(string userId, bool on, CancellationToken cancellationToken)
    {
        var stored = await db.UserNotificationPreferences
            .Where(choice => choice.UserId == userId && Kinds.Contains(choice.Kind))
            .ToListAsync(cancellationToken);
        foreach (var kind in Kinds)
        {
            var choice = stored.FirstOrDefault(item => item.Kind == kind);
            if (choice is null) db.UserNotificationPreferences.Add(new UserNotificationPreference { UserId = userId, Kind = kind, Allow = on });
            else choice.Allow = on;
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
