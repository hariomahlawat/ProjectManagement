using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using ProjectManagement.Configuration;
using ProjectManagement.Contracts.Chat;
using ProjectManagement.Services.Chat;

namespace ProjectManagement.Hubs;

/// <summary>
/// Live channel for chat. Anything that writes data (sending, marking read) goes through the
/// antiforgery-protected /api/chat endpoints, which then push here. Browsers may only invoke
/// the two ephemeral signals below, which write nothing: typing and away. (The auth cookie is
/// SameSite=Strict, so another site cannot open this connection as the user.)
/// </summary>
[Authorize]
public sealed class ChatHub : Hub<IChatClient>
{
    private const string PresenceItemKey = "chat.presence";
    private const string TypingItemKey = "chat.typing";
    private static readonly TimeSpan TypingInterval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Conversations one connection may signal typing to within <see cref="TypingInterval"/>. A real
    /// tab types into one or two; the cap keeps a misbehaving client from growing the connection's
    /// state (and, for groups, its membership lookups) without bound.
    /// </summary>
    internal const int MaxTypingTargets = 16;

    private readonly ChatPresenceTracker _presence;
    private readonly IOptionsMonitor<ChatOptions> _options;
    private readonly ChatGroupService _groups;
    private readonly ChatConnectionRegistry? _connections;
    private readonly IHubContext<ChatHub, IChatClient>? _hubContext;

    public ChatHub(
        ChatPresenceTracker presence,
        IOptionsMonitor<ChatOptions> options,
        ChatGroupService groups,
        ChatConnectionRegistry? connections = null,
        IHubContext<ChatHub, IChatClient>? hubContext = null)
    {
        _connections = connections;
        _hubContext = hubContext;
        _presence = presence ?? throw new ArgumentNullException(nameof(presence));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _groups = groups ?? throw new ArgumentNullException(nameof(groups));
    }

    public override async Task OnConnectedAsync()
    {
        var userId = Context.UserIdentifier;
        if (!_options.CurrentValue.Enabled || string.IsNullOrWhiteSpace(userId))
        {
            Context.Abort();
            return;
        }

        Context.Items[PresenceItemKey] = true;
        // Re-checked every minute or so: a disabled account's open tab is closed (ChatConnectionRevalidator).
        _connections?.Add(userId, Context);
        await BroadcastIfChanged(userId, _presence.Connect(userId, Context.ConnectionId));
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = Context.UserIdentifier;
        _connections?.Remove(Context.ConnectionId);
        // Only connections that were counted in are counted out, so an aborted connection
        // cannot mark a user offline while their other tabs are still open.
        if (!string.IsNullOrWhiteSpace(userId) && Context.Items.ContainsKey(PresenceItemKey))
        {
            var grace = TimeSpan.FromSeconds(Math.Clamp(_options.CurrentValue.OfflineGraceSeconds, 0, 60));
            if (grace > TimeSpan.Zero && _hubContext is not null)
            {
                // The last tab closing is usually the person opening another PRISM page: they
                // keep their status, and others hear "offline" only if they are not back in time.
                var (change, ticket) = _presence.DisconnectWithGrace(userId, Context.ConnectionId);
                await BroadcastIfChanged(userId, change);
                if (ticket is long leaving)
                {
                    _ = ExpireLaterAsync(_presence, _hubContext, userId, leaving, grace);
                }
            }
            else
            {
                await BroadcastIfChanged(userId, _presence.Disconnect(userId, Context.ConnectionId));
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>Outlives the hub instance, so it uses only what it is handed.</summary>
    private static async Task ExpireLaterAsync(
        ChatPresenceTracker presence, IHubContext<ChatHub, IChatClient> hubContext, string userId, long ticket, TimeSpan grace)
    {
        try
        {
            await Task.Delay(grace);
            await ExpireAsync(presence, hubContext, userId, ticket);
        }
        catch (Exception)
        {
            // Nobody to tell (the application is stopping): presence rebuilds as browsers reconnect.
        }
    }

    internal static Task ExpireAsync(ChatPresenceTracker presence, IHubContext<ChatHub, IChatClient> hubContext, string userId, long ticket)
    {
        var change = presence.Expire(userId, ticket);
        return change.Before == change.After
            ? Task.CompletedTask
            : hubContext.Clients.All.PresenceChanged(new ChatPresenceDto(
                userId,
                IsOnline: change.After != ChatPresence.Offline,
                IsAway: change.After == ChatPresence.Away));
    }

    /// <summary>This tab's idle state. The user shows as away only when every open tab is idle.</summary>
    public async Task SetAway(bool away)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrWhiteSpace(userId) || !Context.Items.ContainsKey(PresenceItemKey) || !_options.CurrentValue.Enabled)
        {
            return;
        }

        await BroadcastIfChanged(userId, _presence.SetAway(userId, Context.ConnectionId, away));
    }

    /// <summary>
    /// "I am typing to <paramref name="peerUserId"/>". Forwarded to that person's tabs only, at
    /// most once per two seconds per connection and person; nothing is stored.
    /// </summary>
    public async Task Typing(string peerUserId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrWhiteSpace(userId)
            || string.IsNullOrWhiteSpace(peerUserId)
            || peerUserId.Length > 450
            || string.Equals(peerUserId, userId, StringComparison.Ordinal)
            || !Context.Items.ContainsKey(PresenceItemKey)
            || !_options.CurrentValue.Enabled)
        {
            return;
        }

        if (!TryClaimTypingSignal(peerUserId))
        {
            return;
        }

        await Clients.User(peerUserId).Typing(new ChatTypingDto(userId));
    }

    /// <summary>
    /// "I am typing in group <paramref name="groupId"/>". Only a member may signal it, and it goes
    /// to the other members only; throttled like <see cref="Typing"/>; nothing is stored.
    /// </summary>
    public async Task TypingInGroup(long groupId)
    {
        var userId = Context.UserIdentifier;
        if (string.IsNullOrWhiteSpace(userId) || groupId <= 0 || !Context.Items.ContainsKey(PresenceItemKey) || !_options.CurrentValue.Enabled)
        {
            return;
        }

        if (!TryClaimTypingSignal("g:" + groupId))
        {
            return;
        }

        var others = await _groups.OtherMembersAsync(userId, groupId, Context.ConnectionAborted);
        if (others is { Count: > 0 })
        {
            await Clients.Users(others).GroupTyping(new ChatGroupTypingDto(groupId, userId));
        }
    }

    /// <summary>
    /// True when this connection may signal typing to <paramref name="target"/> now: at most once per
    /// <see cref="TypingInterval"/> per target, and to at most <see cref="MaxTypingTargets"/> targets
    /// within that interval.
    /// </summary>
    private bool TryClaimTypingSignal(string target)
    {
        if (!Context.Items.TryGetValue(TypingItemKey, out var stored) || stored is not Dictionary<string, DateTimeOffset> signals)
        {
            signals = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            Context.Items[TypingItemKey] = signals;
        }

        var now = DateTimeOffset.UtcNow;
        if (signals.TryGetValue(target, out var previous) && now - previous < TypingInterval)
        {
            return false;
        }

        if (!signals.ContainsKey(target) && signals.Count >= MaxTypingTargets)
        {
            foreach (var stale in signals.Where(pair => now - pair.Value >= TypingInterval).Select(pair => pair.Key).ToList())
            {
                signals.Remove(stale);
            }

            if (signals.Count >= MaxTypingTargets)
            {
                return false;
            }
        }

        signals[target] = now;
        return true;
    }

    private Task BroadcastIfChanged(string userId, (ChatPresence Before, ChatPresence After) change)
    {
        if (change.Before == change.After)
        {
            return Task.CompletedTask;
        }

        return Clients.Others.PresenceChanged(new ChatPresenceDto(
            userId,
            IsOnline: change.After != ChatPresence.Offline,
            IsAway: change.After == ChatPresence.Away));
    }
}

public interface IChatClient
{
    Task ReceiveMessage(ChatMessageDto message);

    Task ConversationRead(ChatReadDto read);

    Task PeerRead(ChatReadDto read);

    Task PresenceChanged(ChatPresenceDto presence);

    Task Typing(ChatTypingDto typing);

    Task MessageUnsent(ChatMessageDto message);

    Task StatusChanged(ChatStatusDto status);

    /// <summary>The person's own settings changed on one of their pages (mute, do not disturb).</summary>
    Task SettingsChanged(ChatSettingsDto settings);

    /// <summary>
    /// A group message or notice. Separate from <see cref="ReceiveMessage"/> on purpose: a page
    /// loaded before group chats existed treats every ReceiveMessage as a direct message from its
    /// sender, so during an overlapping deployment it must never receive group traffic there.
    /// </summary>
    Task ReceiveGroupMessage(ChatMessageDto message);

    /// <summary>A group message was unsent (separate from MessageUnsent for the same reason).</summary>
    Task GroupMessageUnsent(ChatMessageDto message);

    /// <summary>A group the user is in was created or changed (members, name, manager).</summary>
    Task GroupChanged(ChatGroupDto group);

    /// <summary>The user is no longer in this group (left, or was removed).</summary>
    Task GroupRemoved(long groupId);

    Task GroupRead(ChatGroupReadDto read);

    Task GroupTyping(ChatGroupTypingDto typing);

    /// <summary>A sender removed a file from a message (docs/chat-attachments.md, D3).</summary>
    Task AttachmentRemoved(ChatAttachmentRemovedDto removed);

    /// <summary>A removed file was restored within the undo window.</summary>
    Task AttachmentRestored(ChatAttachmentRestoredDto restored);

    /// <summary>
    /// A direct message was edited. New events, so a page from before edits simply never hears of
    /// them (it shows the new text on its next load).
    /// </summary>
    Task MessageEdited(ChatMessageDto message);

    /// <summary>A group message was edited (separate from MessageEdited, like the other group events).</summary>
    Task GroupMessageEdited(ChatMessageDto message);

    /// <summary>A message's reactions changed.</summary>
    Task ReactionsChanged(ChatReactionsDto reactions);
}
