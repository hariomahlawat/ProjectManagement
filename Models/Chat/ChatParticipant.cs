using System;

namespace ProjectManagement.Models.Chat;

public sealed class ChatParticipant
{
    public long ConversationId { get; set; }

    public string UserId { get; set; } = string.Empty;

    public DateTimeOffset JoinedUtc { get; set; }

    /// <summary>
    /// Highest message id this participant has read. Unread count is the number of messages
    /// from other participants with a greater id. Only ever moves forward.
    /// </summary>
    public long? LastReadMessageId { get; set; }

    /// <summary>
    /// A group the person has muted: its messages still count as unread, but do not chime, flash
    /// the tab title or open the group's window. Kept here so it follows them to any computer and
    /// ends when they leave the group. Unused for a direct conversation.
    /// </summary>
    public bool IsMuted { get; set; }

    public ChatConversation? Conversation { get; set; }
}
