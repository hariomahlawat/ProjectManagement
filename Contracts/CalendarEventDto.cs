namespace ProjectManagement.Contracts;

public record CalendarEventDto(
    string Title,
    string? Description,
    string Category,
    string? Location,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    bool IsAllDay,
    string? RecurrenceRule,
    DateTimeOffset? RecurrenceUntilUtc,
    // The event's UpdatedAt as the page read it. When it is no longer the stored one, someone else
    // changed the event since and the edit is refused (409). A page loaded before this existed
    // does not send it; its edits are accepted as before.
    DateTimeOffset? ExpectedUpdatedAt = null
);
