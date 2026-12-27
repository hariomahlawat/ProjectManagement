namespace ProjectManagement.Models.Chat;

/// <summary>
/// A person's own chat settings that follow them to any computer: do not disturb until a time,
/// and the status message it set (so that ending it removes only that message). One row per
/// person who has ever used do not disturb. No foreign key to AspNetUsers, like the rest of chat.
/// Muting a group is on the person's <see cref="ChatParticipant"/> row instead.
/// </summary>
public sealed class ChatUserSetting
{
    public string UserId { get; set; } = string.Empty;

    /// <summary>Quiet until this time; null or in the past means off.</summary>
    public DateTimeOffset? DoNotDisturbUntilUtc { get; set; }

    /// <summary>The status message do not disturb set, or null when the person had their own.</summary>
    public string? DoNotDisturbStatus { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}
