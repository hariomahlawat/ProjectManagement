using System;
using System.Collections.Generic;

namespace ProjectManagement.Contracts.Chat;

/// <summary>
/// IsOnline is true for online and away; IsAway narrows it (every open tab idle). The
/// LastMessage fields describe the newest message of the conversation that is not unsent: its
/// opening words on one line, its id, who sent it and when; all null without one. LastMessageUtc
/// is the conversation's latest activity, which a group notice or an unsend can leave later than
/// that message.
/// </summary>
public sealed record ChatContactDto(
    string UserId,
    string DisplayName,
    string? Rank,
    string Initials,
    bool IsActive,
    bool IsOnline,
    int UnreadCount,
    DateTimeOffset? LastMessageUtc,
    bool IsAway = false,
    string? StatusMessage = null,
    string? LastMessagePreview = null,
    long? LastMessageId = null,
    string? LastMessageSenderUserId = null,
    DateTimeOffset? LastMessageSentUtc = null);

/// <summary>
/// A direct message. Each side works out the other person from the two user ids. An unsent
/// message keeps its place with IsUnsent and an empty body.
/// </summary>
public sealed record ChatMessageDto(
    long Id,
    string SenderUserId,
    string RecipientUserId,
    Guid ClientMessageId,
    string Body,
    DateTimeOffset SentUtc,
    bool IsUnsent = false,
    long? GroupId = null,
    string? EventKind = null,
    string? EventData = null,
    IReadOnlyList<ChatAttachmentDto>? Attachments = null,
    long? ReplyToMessageId = null,
    DateTimeOffset? EditedUtc = null,
    IReadOnlyList<string>? MentionedUserIds = null,
    IReadOnlyList<ChatReactionDto>? Reactions = null);

/// <summary>Who gave one kind of reaction to a message, in the order they gave it.</summary>
public sealed record ChatReactionDto(string Kind, IReadOnlyList<string> UserIds);

/// <summary>A message's reactions changed (pushed as ReactionsChanged).</summary>
public sealed record ChatReactionsDto(long MessageId, long? GroupId, IReadOnlyList<ChatReactionDto> Reactions);

/// <summary>Turns one kind of reaction on or off for the caller.</summary>
public sealed record ChatReactRequest(string? Kind, bool On);

/// <summary>New text for one of the caller's messages; MentionedUserIds replaces the mentions (groups).</summary>
public sealed record ChatEditRequest(string? Body, IReadOnlyList<string>? MentionedUserIds = null);

/// <summary>
/// A file sent with a message. IsRemoved: removed by its sender or unsent with its message; the
/// name is then withheld and the file can no longer be downloaded.
/// </summary>
public sealed record ChatAttachmentDto(
    long Id,
    string FileName,
    string ContentType,
    long SizeBytes,
    bool IsImage,
    int? Width,
    int? Height,
    bool IsRemoved = false,
    string? RemovalReason = null);

/// <summary>A person's own use of their attachment allowance, and the limits that apply.</summary>
public sealed record ChatAttachmentUsageDto(long UsedBytes, long AllowanceBytes, long MaxFileBytes, int MaxFilesPerMessage);

/// <summary>Storage totals for administrators: sizes only, never names or conversations.</summary>
public sealed record ChatAttachmentTotalsDto(int Files, long TotalBytes, long? FreeDiskBytes, IReadOnlyList<ChatAttachmentPersonUsageDto> LargestUse);

public sealed record ChatAttachmentPersonUsageDto(string DisplayName, long UsedBytes);

/// <summary>
/// A file was removed from a message (the message itself stays). RemovalReason: Sender, Admin or
/// Retention, so the conversation can say how it went.
/// </summary>
public sealed record ChatAttachmentRemovedDto(long AttachmentId, long MessageId, long? GroupId, string? RemovalReason = null);

/// <summary>A removed file was restored within the undo window.</summary>
public sealed record ChatAttachmentRestoredDto(long MessageId, long? GroupId, ChatAttachmentDto Attachment);

// ---------------- Storage management (docs/chat-attachments.md)

/// <summary>
/// One of my sent files. RestorableUntil is set while a removed file can still be restored;
/// ConversationKey opens the chat ("g:{id}" for a group, else the other person's id).
/// </summary>
public sealed record ChatMyFileDto(
    long Id,
    string FileName,
    string ContentType,
    long SizeBytes,
    bool IsImage,
    DateTimeOffset SentUtc,
    string ConversationKey,
    string ConversationName,
    long MessageId,
    DateTimeOffset? RemovedUtc,
    string? RemovalReason,
    DateTimeOffset? RestorableUntil);

public sealed record ChatMyFilesDto(IReadOnlyList<ChatMyFileDto> Files, long UsedBytes, long AllowanceBytes, int UndoHours);

public sealed record ChatFileIdsRequest(IReadOnlyList<long>? Ids);

public sealed record ChatRemoveOlderRequest(int Days);

/// <summary>The outcome of removing or restoring files. Error is set when nothing was done.</summary>
public sealed record ChatStorageChangeDto(int Files, long Bytes, Guid? BatchId, DateTimeOffset? RestorableUntil, string? Error = null);

/// <summary>
/// An administrator clean-up: everyone's files (UserId null) or one person's, optionally only
/// those older than OlderThanDays.
/// </summary>
public sealed record ChatStorageScope(string? UserId, int? OlderThanDays);

public sealed record ChatStoragePreviewDto(int Files, long Bytes, int People);

/// <summary>A clean-up (by an administrator, or automatic retention), undoable until RestorableUntil.</summary>
public sealed record ChatStorageBatchDto(
    Guid BatchId,
    string Reason,
    DateTimeOffset RemovedUtc,
    int Files,
    long Bytes,
    int People,
    bool CanUndo,
    DateTimeOffset RestorableUntil);

public sealed record ChatStoragePersonDto(string UserId, string DisplayName, int Files, long Bytes);

/// <summary>Files removed from messages since a time, for a page that missed the live events.</summary>
public sealed record ChatRemovedFilesPageDto(IReadOnlyList<ChatAttachmentRemovedDto> Files, bool HasMore);

/// <summary>
/// A page of one conversation, oldest first. HasMore: older messages exist before this page.
/// HasNewer: newer messages exist after it (only for pages asked for with "after" or "before"
/// that end short of the latest message). PeerLastReadMessageId drives the read ticks.
/// </summary>
public sealed record ChatHistoryDto(
    string PeerUserId,
    IReadOnlyList<ChatMessageDto> Messages,
    bool HasMore,
    bool HasNewer = false,
    long? PeerLastReadMessageId = null);

/// <summary>AttachmentIds: files uploaded first (POST /api/chat/attachments), sent with this message.</summary>
public sealed record ChatSendRequest(string? RecipientUserId, Guid ClientMessageId, string? Body, IReadOnlyList<long>? AttachmentIds = null, long? ReplyToMessageId = null);

public sealed record ChatMarkReadRequest(long UpToMessageId);

/// <summary>
/// ConversationRead: to the reader's own other tabs (PeerUserId = the other person).
/// PeerRead: to the other person (PeerUserId = the reader), for read ticks.
/// </summary>
public sealed record ChatReadDto(string PeerUserId, long UpToMessageId);

public sealed record ChatPresenceDto(string UserId, bool IsOnline, bool IsAway = false);

public sealed record ChatTypingDto(string UserId);

/// <summary>A person's status message; null Message means cleared.</summary>
public sealed record ChatStatusDto(string UserId, string? Message);

public sealed record ChatStatusRequest(string? Message);

/// <summary>
/// A person's own chat settings, the same on every computer: the groups they have muted, and do
/// not disturb (until a time; DoNotDisturbStatus is the status message it set, null when they had
/// their own). DoNotDisturbUntilUtc is null when off; a past time means it ended with no page open
/// to tidy up (the next page removes that status message and clears it). Sent only to the person.
/// </summary>
public sealed record ChatSettingsDto(
    IReadOnlyList<long> MutedGroupIds,
    DateTimeOffset? DoNotDisturbUntilUtc,
    string? DoNotDisturbStatus);

/// <summary>Starts do not disturb until a time; a null or past time ends it.</summary>
public sealed record ChatDoNotDisturbRequest(DateTimeOffset? UntilUtc, string? Status);

public sealed record ChatMuteRequest(bool Muted);

/// <summary>
/// Unsent message ids, newest first. HasMore: ask again with before = the smallest id here.
/// </summary>
public sealed record ChatUnsentPageDto(IReadOnlyList<long> Ids, bool HasMore);

/// <summary>
/// One search hit: the message and its conversation (PeerUserId for a direct one, GroupId for a
/// group; PeerDisplayName carries the person's or the group's name).
/// </summary>
public sealed record ChatSearchHitDto(
    long MessageId,
    string PeerUserId,
    string PeerDisplayName,
    string SenderUserId,
    string Body,
    DateTimeOffset SentUtc,
    long? GroupId = null);

/// <summary>
/// Catch up: what waited for the person, beyond the unread counts the lists already carry.
/// Mentions are unread group messages that mention them. Questions are a guess: in each direct
/// conversation, the latest recent message from the other person that ends in a question mark
/// and that the person has neither written after nor reacted to.
/// </summary>
public sealed record ChatCatchUpDto(IReadOnlyList<ChatCatchUpItemDto> Mentions, IReadOnlyList<ChatCatchUpItemDto> Questions);

/// <summary>One line of Catch up. GroupId is set for a group message; otherwise PeerUserId.</summary>
public sealed record ChatCatchUpItemDto(long MessageId, string PeerUserId, long? GroupId, string SenderUserId, string Body, DateTimeOffset SentUtc);

/// <summary>
/// A preview card for a link to a PRISM record in a message, built for the person asking.
/// Link is the link as asked for (path and query); Kind is project, document, task, idea or
/// repository-document; ImageUrl, when set, is a small picture (a project's cover photo).
/// </summary>
public sealed record ChatLinkPreviewDto(string Link, string Kind, string Title, string? Subtitle, string? ImageUrl);

// ---------------- Groups

public sealed record ChatGroupSummaryDto(
    long Id,
    string Title,
    string ManagerUserId,
    int MemberCount,
    int UnreadCount,
    DateTimeOffset? LastMessageUtc,
    string? LastMessagePreview = null,
    long? LastMessageId = null,
    string? LastMessageSenderUserId = null,
    DateTimeOffset? LastMessageSentUtc = null);

/// <summary>
/// JoinedUtc: when this membership started. A member sees only messages sent from then on, so
/// "Seen by" for an older message leaves them out.
/// </summary>
public sealed record ChatGroupMemberDto(
    string UserId,
    string DisplayName,
    string Initials,
    bool IsActive,
    long? LastReadMessageId,
    DateTimeOffset? JoinedUtc = null);

public sealed record ChatGroupDto(long Id, string Title, string ManagerUserId, IReadOnlyList<ChatGroupMemberDto> Members);

public sealed record ChatGroupHistoryDto(
    long GroupId,
    IReadOnlyList<ChatMessageDto> Messages,
    bool HasMore,
    bool HasNewer,
    IReadOnlyList<ChatGroupMemberDto> Members);

public sealed record ChatGroupCreateRequest(string? Title, IReadOnlyList<string>? MemberUserIds);

public sealed record ChatGroupMembersRequest(IReadOnlyList<string>? UserIds);

public sealed record ChatGroupRenameRequest(string? Title);

/// <summary>MentionedUserIds: members @mentioned in the text (others are refused).</summary>
public sealed record ChatGroupSendRequest(
    Guid ClientMessageId,
    string? Body,
    IReadOnlyList<long>? AttachmentIds = null,
    long? ReplyToMessageId = null,
    IReadOnlyList<string>? MentionedUserIds = null);

/// <summary>Someone in a group read up to a message (for "Seen by").</summary>
public sealed record ChatGroupReadDto(long GroupId, string UserId, long UpToMessageId);

public sealed record ChatGroupTypingDto(long GroupId, string UserId);
