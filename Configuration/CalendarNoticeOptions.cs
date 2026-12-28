namespace ProjectManagement.Configuration;

/// <summary>Notices in the bell about events that are near (docs/ux/calendar.md, "Notices").</summary>
public sealed class CalendarNoticeOptions
{
    public const string SectionName = "Calendar:Notices";

    /// <summary>Off sends nothing to anyone, whatever each person has chosen.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The hour of the morning notice, Indian Standard Time.</summary>
    public int Hour { get; set; } = 8;
}
