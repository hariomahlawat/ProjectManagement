using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ProjectManagement.Configuration;
using ProjectManagement.Contracts.Chat;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Chat;
using ProjectManagement.Services;
using ProjectManagement.Services.Chat;
using Xunit;

namespace ProjectManagement.Tests.Chat;

public sealed class ChatGroupServiceTests
{
    [Fact]
    public async Task Create_MakesTheCreatorManager_AndPostsACreatedNotice()
    {
        await using var scope = await GroupScope.CreateAsync();

        var change = await scope.Groups.CreateAsync("alice", "  TEC   team ", new[] { "bob", "carol", "bob", "alice" });

        Assert.Equal(ChatGroupStatus.Ok, change.Status);
        var group = change.Group!;
        Assert.Equal("TEC team", group.Title);
        Assert.Equal("alice", group.ManagerUserId);
        Assert.Equal(new[] { "alice", "bob", "carol" }, group.Members.Select(m => m.UserId).OrderBy(id => id));
        Assert.Equal(ChatGroupEvent.Created, Assert.Single(change.Events).EventKind);
        Assert.Equal(3, change.NotifyUserIds.Count);

        // A notice is not an unread message.
        Assert.Equal(0, (await scope.Groups.ListGroupsAsync("bob")).Single().UnreadCount);
    }

    [Theory]
    [InlineData("", new[] { "bob" }, "name")]
    [InlineData("Solo", new string[0], "at least one")]
    [InlineData("Inactive", new[] { "bob", "dave" }, "inactive")]
    [InlineData("Unknown", new[] { "bob", "nobody" }, "inactive")]
    public async Task Create_RejectsInvalidRequests(string title, string[] members, string expected)
    {
        await using var scope = await GroupScope.CreateAsync();

        var change = await scope.Groups.CreateAsync("alice", title, members);

        Assert.Equal(ChatGroupStatus.Invalid, change.Status);
        Assert.Contains(expected, change.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await scope.Db.ChatConversations.CountAsync());
    }

    [Fact]
    public async Task Create_RefusesMoreThanFiftyPeople()
    {
        await using var scope = await GroupScope.CreateAsync(extraUsers: 60);
        var many = Enumerable.Range(0, ChatConversation.MaxGroupMembers).Select(i => $"user{i}").ToList();

        var change = await scope.Groups.CreateAsync("alice", "Too big", many);

        Assert.Equal(ChatGroupStatus.Invalid, change.Status);
        Assert.Contains("50", change.Error!);
    }

    [Fact]
    public async Task FormerAccounts_TakeNoPlace_InAFullGroup()
    {
        await using var scope = await GroupScope.CreateAsync(extraUsers: 60);
        var first = Enumerable.Range(0, ChatConversation.MaxGroupMembers - 1).Select(i => $"user{i}").ToList();
        var id = (await scope.Groups.CreateAsync("alice", "Full house", first)).Group!.Id;

        // Full: nobody more.
        Assert.Equal(ChatGroupStatus.Invalid, (await scope.Groups.AddMembersAsync("alice", id, new[] { "bob" })).Status);

        // Two members' accounts go: one switched off, one removed altogether.
        scope.Db.ChangeTracker.Clear();
        (await scope.Db.Users.SingleAsync(u => u.Id == "user0")).IsDisabled = true;
        scope.Db.Users.Remove(await scope.Db.Users.SingleAsync(u => u.Id == "user1"));
        await scope.Db.SaveChangesAsync();
        scope.Db.ChangeTracker.Clear();

        // Their two places are free, and no more than those two.
        Assert.Equal(ChatGroupStatus.Invalid, (await scope.Groups.AddMembersAsync("alice", id, new[] { "bob", "carol", "user55" })).Status);
        scope.Db.ChangeTracker.Clear();
        Assert.Equal(ChatGroupStatus.Ok, (await scope.Groups.AddMembersAsync("alice", id, new[] { "bob", "carol" })).Status);
        scope.Db.ChangeTracker.Clear();
        Assert.Equal(ChatGroupStatus.Invalid, (await scope.Groups.AddMembersAsync("alice", id, new[] { "user55" })).Status);

        // They are still listed, as no longer active, for a manager to remove.
        var group = (await scope.Groups.GetGroupAsync("alice", id))!;
        Assert.Equal(ChatConversation.MaxGroupMembers + 2, group.Members.Count);
        Assert.False(group.Members.Single(m => m.UserId == "user0").IsActive);
        Assert.False(group.Members.Single(m => m.UserId == "user1").IsActive);
    }

    [Fact]
    public async Task NonMembers_CannotSeeOrUseAGroup()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Private", new[] { "bob" })).Group!.Id;
        await scope.Groups.SendAsync("alice", id, Send("secret"));

        Assert.Null(await scope.Groups.GetGroupAsync("carol", id));
        Assert.Null(await scope.Groups.GetHistoryAsync("carol", id, null, 40));
        Assert.Equal(ChatSendStatus.RecipientUnavailable, (await scope.Groups.SendAsync("carol", id, Send("let me in"))).Status);
        Assert.Null((await scope.Groups.MarkReadAsync("carol", id, 999)).Marker);
        Assert.Null(await scope.Groups.OtherMembersAsync("carol", id));
        Assert.Equal(ChatGroupStatus.NotFound, (await scope.Groups.AddMembersAsync("carol", id, new[] { "carol" })).Status);
        Assert.Empty(await scope.Groups.ListGroupsAsync("carol"));
        Assert.Empty(await scope.Chat.SearchAsync("carol", "secret", 50, includeGroups: true));
    }

    [Fact]
    public async Task Messages_CountUnreadForOthers_AndReadMarkersShowInHistory()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob", "carol" })).Group!.Id;

        var first = await scope.Groups.SendAsync("alice", id, Send("one"));
        var second = await scope.Groups.SendAsync("bob", id, Send("two"));

        Assert.Equal(ChatSendStatus.Sent, first.Status);
        Assert.Equal(id, first.Message!.GroupId);
        Assert.Equal(3, first.MemberUserIds.Count);
        Assert.Equal(2, (await scope.Groups.ListGroupsAsync("carol")).Single().UnreadCount);
        Assert.Equal(1, (await scope.Groups.ListGroupsAsync("alice")).Single().UnreadCount);

        var (marker, _) = await scope.Groups.MarkReadAsync("carol", id, second.Message!.Id);
        Assert.Equal(second.Message.Id, marker);
        Assert.Equal(0, (await scope.Groups.ListGroupsAsync("carol")).Single().UnreadCount);

        var history = await scope.Groups.GetHistoryAsync("alice", id, null, 40);
        Assert.Equal(new[] { "one", "two" }, history!.Messages.Where(m => m.EventKind is null).Select(m => m.Body));
        Assert.Equal(second.Message.Id, history.Members.Single(m => m.UserId == "carol").LastReadMessageId);
    }

    [Fact]
    public async Task Send_RetryWithSameClientId_ReturnsTheStoredMessage()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
        var request = Send("once");

        var first = await scope.Groups.SendAsync("alice", id, request);
        var retry = await scope.Groups.SendAsync("alice", id, request);

        Assert.Equal(first.Message!.Id, retry.Message!.Id);
        Assert.Equal(1, await scope.Db.ChatMessages.CountAsync(m => m.EventKind == null));
        // The same id cannot be replayed into a direct conversation.
        Assert.Equal(ChatSendStatus.Invalid, (await scope.Chat.SendAsync("alice", new ChatSendRequest("bob", request.ClientMessageId, "once"))).Status);
    }

    [Fact]
    public async Task AnyMemberCanAdd_OnlyTheManagerCanRemoveOrRename()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;

        var added = await scope.Groups.AddMembersAsync("bob", id, new[] { "carol", "bob" });
        Assert.Equal(ChatGroupStatus.Ok, added.Status);
        Assert.Equal(ChatGroupEvent.Added, Assert.Single(added.Events).EventKind);
        Assert.Equal("carol", added.Events[0].EventData);

        Assert.Equal(ChatGroupStatus.Forbidden, (await scope.Groups.RemoveMemberAsync("bob", id, "carol")).Status);
        Assert.Equal(ChatGroupStatus.Forbidden, (await scope.Groups.RenameAsync("bob", id, "Mine now")).Status);

        var renamed = await scope.Groups.RenameAsync("alice", id, "Front desk");
        Assert.Equal("Front desk", renamed.Group!.Title);
        Assert.Equal(ChatGroupEvent.Renamed, renamed.Events.Single().EventKind);

        var removed = await scope.Groups.RemoveMemberAsync("alice", id, "carol");
        Assert.Equal(ChatGroupStatus.Ok, removed.Status);
        Assert.Equal(new[] { "carol" }, removed.RemovedUserIds);
        Assert.Null(await scope.Groups.GetHistoryAsync("carol", id, null, 40));
        Assert.Equal(ChatGroupStatus.Invalid, (await scope.Groups.RemoveMemberAsync("alice", id, "alice")).Status);
    }

    [Fact]
    public async Task ManagerLeaving_PassesManagementToTheLongestStandingMember()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
        await scope.Groups.AddMembersAsync("bob", id, new[] { "carol" });

        var left = await scope.Groups.LeaveAsync("alice", id);

        Assert.Equal(ChatGroupStatus.Ok, left.Status);
        Assert.Equal("bob", left.Group!.ManagerUserId);
        Assert.Equal(new[] { "alice" }, left.RemovedUserIds);
        Assert.Equal(ChatGroupEvent.Left, left.Events.Single().EventKind);
        Assert.Null(await scope.Groups.GetGroupAsync("alice", id));
        Assert.Equal(ChatGroupStatus.Ok, (await scope.Groups.RenameAsync("bob", id, "Bob's desk")).Status);
    }

    [Fact]
    public async Task ManagerLeaving_SkipsMembersWhoseAccountsAreGone()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
        await scope.Groups.AddMembersAsync("bob", id, new[] { "carol" });
        // Bob (the longest-standing after Alice) is purged; his membership row stays behind.
        scope.Db.Users.Remove(await scope.Db.Users.SingleAsync(u => u.Id == "bob"));
        await scope.Db.SaveChangesAsync();

        var left = await scope.Groups.LeaveAsync("alice", id);

        Assert.Equal("carol", left.Group!.ManagerUserId);
        Assert.Equal(ChatGroupStatus.Ok, (await scope.Groups.RenameAsync("carol", id, "Carol's desk")).Status);
    }

    [Fact]
    public async Task ManagerLeaving_WithNoActiveMemberLeft_LeavesTheGroupUnmanaged()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
        scope.Db.Users.Remove(await scope.Db.Users.SingleAsync(u => u.Id == "bob"));
        await scope.Db.SaveChangesAsync();

        var left = await scope.Groups.LeaveAsync("alice", id);

        Assert.Equal(ChatGroupStatus.Ok, left.Status);
        Assert.Equal(string.Empty, left.Group!.ManagerUserId);
    }

    [Fact]
    public async Task AManagerWhoseAccountIsGone_IsReplacedWithoutLeaving()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
        await scope.Groups.AddMembersAsync("bob", id, new[] { "carol" });
        // Alice (the manager) is purged by account housekeeping; she never left the group.
        scope.Db.Users.Remove(await scope.Db.Users.SingleAsync(u => u.Id == "alice"));
        await scope.Db.SaveChangesAsync();

        Assert.Equal("bob", (await scope.Groups.ListGroupsAsync("carol")).Single().ManagerUserId);
        Assert.Equal("bob", (await scope.Groups.GetGroupAsync("carol", id))!.ManagerUserId);
        Assert.Equal(ChatGroupStatus.Forbidden, (await scope.Groups.RenameAsync("carol", id, "Mine")).Status);

        var renamed = await scope.Groups.RenameAsync("bob", id, "Bob's desk");
        Assert.Equal(ChatGroupStatus.Ok, renamed.Status);
        Assert.Equal("bob", (await scope.Db.ChatConversations.AsNoTracking().SingleAsync(c => c.Id == id)).ManagerUserId);
    }

    [Fact]
    public async Task AFailedChange_LeavesNothingBehind()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
        var before = await scope.Db.ChatMessages.CountAsync();

        Assert.Equal(ChatGroupStatus.Invalid, (await scope.Groups.AddMembersAsync("alice", id, new[] { "dave" })).Status);

        Assert.Equal(before, await scope.Db.ChatMessages.CountAsync());
        Assert.Equal(2, await scope.Db.ChatParticipants.CountAsync(p => p.ConversationId == id));
    }

    [Fact]
    public async Task Lists_CarryTheLatestMessageThatIsStillThere_OnOneLine()
    {
        await using var scope = await GroupScope.CreateAsync();
        await scope.Chat.SendAsync("alice", new ChatSendRequest("bob", Guid.NewGuid(), "First"));
        var second = await scope.Chat.SendAsync("bob", new ChatSendRequest("alice", Guid.NewGuid(), "Draft is ready,\n  sending it by 1030 h."));
        var third = await scope.Chat.SendAsync("alice", new ChatSendRequest("bob", Guid.NewGuid(), new string('x', 200)));

        var bob = (await scope.Chat.ListContactsAsync("alice")).Single(c => c.UserId == "bob");
        Assert.Equal(third.Message!.Id, bob.LastMessageId);
        Assert.Equal("alice", bob.LastMessageSenderUserId);
        Assert.Equal(new string('x', ChatLastMessages.PreviewLength) + "…", bob.LastMessagePreview);

        // Unsent: the one before it is the latest, line breaks folded.
        await scope.Chat.UnsendAsync("alice", third.Message.Id);
        bob = (await scope.Chat.ListContactsAsync("alice")).Single(c => c.UserId == "bob");
        Assert.Equal(second.Message!.Id, bob.LastMessageId);
        Assert.Equal("bob", bob.LastMessageSenderUserId);
        Assert.Equal("Draft is ready, sending it by 1030 h.", bob.LastMessagePreview);

        var carol = (await scope.Chat.ListContactsAsync("alice")).Single(c => c.UserId == "carol");
        Assert.Null(carol.LastMessagePreview);
        Assert.Null(carol.LastMessageId);
    }

    [Fact]
    public async Task GroupList_ShowsOnlyALatestMessageTheMemberMayRead()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "TEC team", new[] { "bob" })).Group!.Id;
        await scope.Groups.SendAsync("alice", id, Send("before carol"));

        await scope.Groups.AddMembersAsync("alice", id, new[] { "carol" });

        // A notice is not a message; the earlier message is from before Carol joined.
        Assert.Equal("before carol", (await scope.Groups.ListGroupsAsync("bob")).Single().LastMessagePreview);
        var forCarol = (await scope.Groups.ListGroupsAsync("carol")).Single();
        Assert.Null(forCarol.LastMessagePreview);
        Assert.Null(forCarol.LastMessageId);


        var sent = await scope.Groups.SendAsync("bob", id, Send("welcome"));
        forCarol = (await scope.Groups.ListGroupsAsync("carol")).Single();
        Assert.Equal("welcome", forCarol.LastMessagePreview);
        Assert.Equal(sent.Message!.Id, forCarol.LastMessageId);
        Assert.Equal("bob", forCarol.LastMessageSenderUserId);
        Assert.Equal(sent.Message.SentUtc, forCarol.LastMessageSentUtc);

        // A rename is activity (the conversation's time moves on) but not a newer message.
        await scope.Groups.RenameAsync("alice", id, "TEC board");
        forCarol = (await scope.Groups.ListGroupsAsync("carol")).Single();
        Assert.Equal(sent.Message.SentUtc, forCarol.LastMessageSentUtc);
        Assert.True(forCarol.LastMessageUtc > forCarol.LastMessageSentUtc);
    }

    [Theory]
    [InlineData("", 0, "")]
    [InlineData("  ", 1, "Sent a file")]
    [InlineData(null, 3, "Sent 3 files")]
    [InlineData("Report attached", 2, "Report attached")]
    public void Preview_OfAMessageWithoutTextNamesItsFiles(string? body, int files, string expected)
        => Assert.Equal(expected, ChatLastMessages.Preview(body, files));

    [Fact]
    public async Task Search_TakesPercentAndUnderscoreAsTyped_AndIgnoresCase()
    {
        await using var scope = await GroupScope.CreateAsync();
        await scope.Chat.SendAsync("alice", new ChatSendRequest("bob", Guid.NewGuid(), "Trial is 100% complete"));
        await scope.Chat.SendAsync("alice", new ChatSendRequest("bob", Guid.NewGuid(), "Trial is 1000 m away"));
        await scope.Chat.SendAsync("alice", new ChatSendRequest("bob", Guid.NewGuid(), "see file_name.pdf"));
        await scope.Chat.SendAsync("alice", new ChatSendRequest("bob", Guid.NewGuid(), "see filename.pdf and C:\\Temp"));

        Assert.Equal("Trial is 100% complete", Assert.Single(await scope.Chat.SearchAsync("bob", "100%", 50)).Body);
        Assert.Equal("see file_name.pdf", Assert.Single(await scope.Chat.SearchAsync("bob", "FILE_NAME", 50)).Body);
        Assert.Equal(2, (await scope.Chat.SearchAsync("bob", "trial IS", 50)).Count);
        Assert.Single(await scope.Chat.SearchAsync("bob", "c:\\temp", 50));
        Assert.Empty(await scope.Chat.SearchAsync("bob", "%%", 50));
    }

    [Fact]
    public async Task Mute_IsEachMembersOwn_AndEndsOnLeaving()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "TEC team", new[] { "bob" })).Group!.Id;

        Assert.True(await scope.Groups.SetMutedAsync("bob", id, true));
        Assert.Equal(new[] { id }, (await scope.Chat.GetSettingsAsync("bob")).MutedGroupIds);
        Assert.Empty((await scope.Chat.GetSettingsAsync("alice")).MutedGroupIds);

        // Not a member, no such group, or a direct conversation: nothing to mute.
        Assert.False(await scope.Groups.SetMutedAsync("carol", id, true));
        Assert.False(await scope.Groups.SetMutedAsync("bob", id + 100, true));
        await scope.Chat.SendAsync("alice", new ChatSendRequest("bob", Guid.NewGuid(), "hello"));
        var direct = await scope.Db.ChatConversations.Where(c => c.Kind == ChatConversation.DirectKind).Select(c => c.Id).SingleAsync();
        Assert.False(await scope.Groups.SetMutedAsync("bob", direct, true));

        Assert.True(await scope.Groups.SetMutedAsync("bob", id, false));
        Assert.Empty((await scope.Chat.GetSettingsAsync("bob")).MutedGroupIds);

        // Muted, left, added again: a fresh start.
        Assert.True(await scope.Groups.SetMutedAsync("bob", id, true));
        await scope.Groups.LeaveAsync("bob", id);
        Assert.Empty((await scope.Chat.GetSettingsAsync("bob")).MutedGroupIds);
        scope.Db.ChangeTracker.Clear(); // one context for the whole test; a request has its own
        await scope.Groups.AddMembersAsync("alice", id, new[] { "bob" });
        Assert.Empty((await scope.Chat.GetSettingsAsync("bob")).MutedGroupIds);
    }

    [Fact]
    public async Task DoNotDisturb_IsKeptUntilItsTime_CappedAndCleared()
    {
        await using var scope = await GroupScope.CreateAsync();
        var start = new DateTimeOffset(2026, 10, 22, 9, 0, 0, TimeSpan.Zero); // the test clock's start

        await scope.Chat.SetDoNotDisturbAsync("alice", start.AddHours(1), "  Do not disturb   until 10:00 ");
        var set = await scope.Chat.GetSettingsAsync("alice");
        Assert.Equal(start.AddHours(1), set.DoNotDisturbUntilUtc);
        Assert.Equal("Do not disturb until 10:00", set.DoNotDisturbStatus);
        Assert.Null((await scope.Chat.GetSettingsAsync("bob")).DoNotDisturbUntilUtc);

        // Changed, without a status of its own this time; never further ahead than the limit.
        await scope.Chat.SetDoNotDisturbAsync("alice", start.AddDays(90), null);
        var capped = await scope.Chat.GetSettingsAsync("alice");
        Assert.InRange(capped.DoNotDisturbUntilUtc!.Value, start + ChatService.MaxDoNotDisturb, start + ChatService.MaxDoNotDisturb + TimeSpan.FromMinutes(1));
        Assert.Null(capped.DoNotDisturbStatus);
        Assert.Equal(1, await scope.Db.ChatUserSettings.CountAsync());

        // A past time or none ends it, and takes the kept status with it.
        await scope.Chat.SetDoNotDisturbAsync("alice", start.AddHours(1), "Do not disturb until 10:00");
        await scope.Chat.SetDoNotDisturbAsync("alice", start.AddDays(-1), "ignored");
        var off = await scope.Chat.GetSettingsAsync("alice");
        Assert.Null(off.DoNotDisturbUntilUtc);
        Assert.Null(off.DoNotDisturbStatus);

        // Ending what was never set stores nothing.
        await scope.Chat.SetDoNotDisturbAsync("carol", null, null);
        Assert.Equal(1, await scope.Db.ChatUserSettings.CountAsync());
    }

    [Fact]
    public async Task DoNotDisturb_ThatRanOut_IsStillReported_SoAPageCanTidyUp()
    {
        await using var scope = await GroupScope.CreateAsync();
        scope.Db.ChatUserSettings.Add(new ChatUserSetting
        {
            UserId = "alice",
            DoNotDisturbUntilUtc = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero),
            DoNotDisturbStatus = "Do not disturb until 09:00",
        });
        await scope.Db.SaveChangesAsync();

        var ended = await scope.Chat.GetSettingsAsync("alice");
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero), ended.DoNotDisturbUntilUtc);
        Assert.Equal("Do not disturb until 09:00", ended.DoNotDisturbStatus);
    }

    [Fact]
    public async Task Groups_StayOutOfTheContactList_ButAreSearchable()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "TEC team", new[] { "bob" })).Group!.Id;
        await scope.Groups.SendAsync("alice", id, Send("TEC minutes attached"));

        var bobAsContact = (await scope.Chat.ListContactsAsync("alice")).Single(c => c.UserId == "bob");
        Assert.Equal(0, bobAsContact.UnreadCount);
        Assert.Null(bobAsContact.LastMessageUtc);

        var hit = Assert.Single(await scope.Chat.SearchAsync("bob", "minutes", 50, includeGroups: true));
        Assert.Equal(id, hit.GroupId);
        Assert.Equal("TEC team", hit.PeerDisplayName);
        Assert.Empty(await scope.Chat.SearchAsync("bob", "TEC team", 50, includeGroups: true)); // the Created notice is not searched
        // Pages from before group chats do not ask for groups and get none.
        Assert.Empty(await scope.Chat.SearchAsync("bob", "minutes", 50));
    }

    [Fact]
    public async Task Unsend_InAGroup_NotifiesEveryMember_AndNoticesCannotBeUnsent()
    {
        await using var scope = await GroupScope.CreateAsync();
        var created = await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob", "carol" });
        var id = created.Group!.Id;
        var sent = await scope.Groups.SendAsync("alice", id, Send("oops"));

        var result = await scope.Chat.UnsendAsync("alice", sent.Message!.Id);

        Assert.Equal(ChatUnsendStatus.Unsent, result.Status);
        Assert.Equal(id, result.Message!.GroupId);
        Assert.Equal(3, result.NotifyUserIds!.Count);
        Assert.Equal(ChatUnsendStatus.NotFound, (await scope.Chat.UnsendAsync("alice", created.Events[0].Id)).Status);
    }

    [Fact]
    public async Task AnAddedMember_SeesTheGroupOnlyFromWhenTheyJoined()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
        await scope.Groups.SendAsync("alice", id, Send("before carol: budget figures"));
        await scope.Groups.SendAsync("bob", id, Send("before carol: noted"));

        var added = await scope.Groups.AddMembersAsync("bob", id, new[] { "carol" });
        await scope.Groups.SendAsync("alice", id, Send("welcome carol"));

        var history = await scope.Groups.GetHistoryAsync("carol", id, null, 40);
        Assert.Equal(new[] { "welcome carol" }, history!.Messages.Where(m => m.EventKind is null).Select(m => m.Body));
        Assert.Contains(history.Messages, m => m.EventKind == ChatGroupEvent.Added); // the notice of joining
        Assert.False(history.HasMore);
        Assert.Equal(1, (await scope.Groups.ListGroupsAsync("carol")).Single().UnreadCount);
        Assert.Empty(await scope.Chat.SearchAsync("carol", "before carol", 50, includeGroups: true));
        Assert.Single(await scope.Chat.SearchAsync("carol", "welcome", 50, includeGroups: true));

        // Paging back from the first visible message finds nothing earlier.
        var first = history.Messages.Min(m => m.Id);
        Assert.Empty((await scope.Groups.GetHistoryAsync("carol", id, first, 40))!.Messages);

        // The people already there keep the whole history.
        Assert.Equal(3, (await scope.Groups.GetHistoryAsync("alice", id, null, 40))!.Messages.Count(m => m.EventKind is null));

        // Members carry when they joined, for "Seen by".
        var carol = added.Group!.Members.Single(m => m.UserId == "carol");
        var alice = added.Group.Members.Single(m => m.UserId == "alice");
        Assert.NotNull(carol.JoinedUtc);
        Assert.True(carol.JoinedUtc > alice.JoinedUtc);
    }

    [Fact]
    public async Task SomeoneAddedBack_DoesNotSeeWhatWasSaidWhileTheyWereOut()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob", "carol" })).Group!.Id;
        await scope.Groups.SendAsync("alice", id, Send("while carol was in"));
        await scope.Groups.RemoveMemberAsync("alice", id, "carol");
        await scope.Groups.SendAsync("alice", id, Send("while carol was out"));
        // Each change is its own web request (its own context): removal deletes in the database
        // directly, so the membership loaded at creation must not linger in this shared context.
        scope.Db.ChangeTracker.Clear();
        await scope.Groups.AddMembersAsync("alice", id, new[] { "carol" });
        await scope.Groups.SendAsync("bob", id, Send("carol is back"));

        var history = await scope.Groups.GetHistoryAsync("carol", id, null, 40);

        Assert.Equal(new[] { "carol is back" }, history!.Messages.Where(m => m.EventKind is null).Select(m => m.Body));
        Assert.Equal(1, (await scope.Groups.ListGroupsAsync("carol")).Single().UnreadCount);
    }

    [Fact]
    public async Task ARetryOrUnsendAfterSomeoneJoined_IsNotDeliveredToTheNewcomer()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
        var request = Send("before carol");
        var first = await scope.Groups.SendAsync("alice", id, request);
        await scope.Groups.AddMembersAsync("bob", id, new[] { "carol" });

        // The response to the first send was lost; the browser retries after carol joined.
        var retry = await scope.Groups.SendAsync("alice", id, request);

        Assert.Equal(first.Message!.Id, retry.Message!.Id);
        Assert.Equal(new[] { "alice", "bob" }, retry.MemberUserIds.OrderBy(m => m));

        var unsent = await scope.Chat.UnsendAsync("alice", first.Message.Id);
        Assert.Equal(new[] { "alice", "bob" }, unsent.NotifyUserIds!.OrderBy(m => m));
    }

    private static ChatGroupSendRequest Send(string body) => new(Guid.NewGuid(), body);

    private static ChatSendRequest Direct(string to, string body) => new(to, Guid.NewGuid(), body);

    private static ChatGroupSendRequest Mention(string body, params string[] users) => new(Guid.NewGuid(), body, MentionedUserIds: users);

    [Fact]
    public async Task CatchUp_ListsUnreadMentionsOfTheCaller_Only()
    {
        await using var scope = await GroupScope.CreateAsync();
        var desk = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob", "carol" })).Group!.Id;
        var other = (await scope.Groups.CreateAsync("alice", "Without Bob", new[] { "carol" })).Group!.Id;

        var read = await scope.Groups.SendAsync("alice", desk, Mention("@Bob Bhatia first", "bob"));
        await scope.Groups.MarkReadAsync("bob", desk, read.Message!.Id);
        await scope.Groups.SendAsync("alice", desk, Send("nobody mentioned"));
        await scope.Groups.SendAsync("alice", desk, Mention("@Carol Chauhan for you", "carol"));
        var waiting = await scope.Groups.SendAsync("carol", desk, Mention("@Bob Bhatia   please confirm\nthe board", "bob"));
        var unsent = await scope.Groups.SendAsync("alice", desk, Mention("@Bob Bhatia wrong group", "bob"));
        await scope.Chat.UnsendAsync("alice", unsent.Message!.Id);
        await scope.Groups.SendAsync("bob", desk, Mention("@Bob Bhatia note to self", "bob"));
        await scope.Groups.SendAsync("alice", other, Mention("@Carol Chauhan elsewhere", "carol"));

        var bob = await scope.Chat.GetCatchUpAsync("bob");
        var mention = Assert.Single(bob.Mentions);
        Assert.Equal(waiting.Message!.Id, mention.MessageId);
        Assert.Equal(desk, mention.GroupId);
        Assert.Equal("carol", mention.SenderUserId);
        Assert.Equal("@Bob Bhatia please confirm the board", mention.Body);
        Assert.Empty(bob.Questions);

        // Once read, it is no longer waiting.
        await scope.Groups.MarkReadAsync("bob", desk, waiting.Message.Id);
        Assert.Empty((await scope.Chat.GetCatchUpAsync("bob")).Mentions);
        // Someone outside both groups sees nothing of them.
        var dave = await scope.Chat.GetCatchUpAsync("dave");
        Assert.Empty(dave.Mentions);
        Assert.Empty(dave.Questions);
    }

    [Fact]
    public async Task CatchUp_AMentionFromBeforeTheCallerJoinedAgain_IsNotListed()
    {
        await using var scope = await GroupScope.CreateAsync();
        var desk = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob", "carol" })).Group!.Id;
        await scope.Groups.SendAsync("alice", desk, Mention("@Bob Bhatia before", "bob"));
        await scope.Groups.RemoveMemberAsync("alice", desk, "bob");
        scope.Db.ChangeTracker.Clear(); // as a new request would start
        await scope.Groups.AddMembersAsync("alice", desk, new[] { "bob" });

        Assert.Empty((await scope.Chat.GetCatchUpAsync("bob")).Mentions);
    }

    [Fact]
    public async Task CatchUp_ListsTheLatestUnansweredQuestionOfEachDirectConversation()
    {
        await using var scope = await GroupScope.CreateAsync();
        await scope.Chat.SendAsync("alice", Direct("bob", "Can the PDR move to 12 Jan?"));
        var latest = await scope.Chat.SendAsync("alice", Direct("bob", "Or shall we keep it?  "));
        await scope.Chat.SendAsync("carol", Direct("bob", "For information only."));
        await scope.Chat.SendAsync("bob", Direct("carol", "Is the range booked?"));

        var bob = await scope.Chat.GetCatchUpAsync("bob");
        var question = Assert.Single(bob.Questions);
        Assert.Equal(latest.Message!.Id, question.MessageId);
        Assert.Equal("alice", question.PeerUserId);
        Assert.Null(question.GroupId);
        Assert.Equal("Or shall we keep it?", question.Body);
        // Bob's own question waits for Carol, not for Bob; and it is nobody else's business.
        Assert.Equal("bob", Assert.Single((await scope.Chat.GetCatchUpAsync("carol")).Questions).PeerUserId);
        Assert.Empty((await scope.Chat.GetCatchUpAsync("alice")).Questions);
    }

    [Fact]
    public async Task CatchUp_AQuestionIsAnswered_ByAReply_AReaction_OrByBeingOld()
    {
        await using var scope = await GroupScope.CreateAsync();

        await scope.Chat.SendAsync("alice", Direct("bob", "Can the PDR move?"));
        await scope.Chat.SendAsync("bob", Direct("alice", "Yes."));
        Assert.Empty((await scope.Chat.GetCatchUpAsync("bob")).Questions);

        // A reply that was unsent again is no answer.
        var asked = await scope.Chat.SendAsync("alice", Direct("bob", "And the venue?"));
        var slip = await scope.Chat.SendAsync("bob", Direct("alice", "wrong chat"));
        await scope.Chat.UnsendAsync("bob", slip.Message!.Id);
        Assert.Equal(asked.Message!.Id, Assert.Single((await scope.Chat.GetCatchUpAsync("bob")).Questions).MessageId);

        // Noted (any reaction of the person's own) answers it.
        await scope.Chat.ReactAsync("bob", asked.Message.Id, ChatReactionKind.Noted, true);
        Assert.Empty((await scope.Chat.GetCatchUpAsync("bob")).Questions);

        // A question the asker unsent is gone; one older than the window no longer waits.
        var withdrawn = await scope.Chat.SendAsync("carol", Direct("bob", "Are you free?"));
        await scope.Chat.UnsendAsync("carol", withdrawn.Message!.Id);
        var old = await scope.Chat.SendAsync("carol", Direct("bob", "Did the file reach you?"));
        Assert.Equal(old.Message!.Id, Assert.Single((await scope.Chat.GetCatchUpAsync("bob")).Questions).MessageId);
        var row = await scope.Db.ChatMessages.SingleAsync(m => m.Id == old.Message.Id);
        row.SentUtc -= ChatService.CatchUpQuestionWindow + TimeSpan.FromHours(1);
        await scope.Db.SaveChangesAsync();
        Assert.Empty((await scope.Chat.GetCatchUpAsync("bob")).Questions);
    }

    [Fact]
    public async Task CatchUp_AQuestionSentWithARecordAttached_StillCounts_AndALinkAloneDoesNot()
    {
        await using var scope = await GroupScope.CreateAsync();
        // "Chat about this" puts the record's address on a line of its own after the words.
        await scope.Chat.SendAsync("alice", Direct("bob", "Can you clear this?\n/Projects/Overview/7"));
        await scope.Chat.SendAsync("carol", Direct("bob", "https://prism.example/Search?q=pdr"));
        await scope.Chat.SendAsync("carol", Direct("bob", "Is it at https://prism.example/Search?q=pdr or not"));

        var question = Assert.Single((await scope.Chat.GetCatchUpAsync("bob")).Questions);
        Assert.Equal("alice", question.PeerUserId);
        Assert.Equal("Can you clear this?", question.Body);
    }

    [Fact]
    public async Task CatchUp_AQuestionBehindManySharedLinks_IsStillFound()
    {
        await using var scope = await GroupScope.CreateAsync();
        await scope.Chat.SendAsync("alice", Direct("bob", "Can the PDR move to 12 Jan?"));
        // More than one batch of messages that only look like questions to the database.
        for (var i = 0; i < ChatService.CatchUpQuestionBatchSize + 5; i++)
        {
            await scope.Chat.SendAsync("carol", Direct("bob", $"https://prism.example/Search?q=item{i}"));
        }

        var question = Assert.Single((await scope.Chat.GetCatchUpAsync("bob")).Questions);
        Assert.Equal("alice", question.PeerUserId);
    }

    [Theory]
    [InlineData("Ready?", true)]
    [InlineData("Ready?  \n", true)]
    [InlineData("Ready?\nhttps://a.example/x\n\nHTTP://b.example/y?z=1", true)]
    [InlineData("Ready.\nhttps://a.example/x?", false)]
    [InlineData("https://a.example/x?", false)]
    [InlineData("see https://a.example/x?", false)]
    [InlineData("Is this ok? https://a.example/x", true)]
    [InlineData("Ready?\r\nhttps://a.example/x\r\n", true)]
    [InlineData("ok? \U0001F642", true)]
    [InlineData("(shall we go ahead?)", true)]
    [InlineData("Really?!", true)]
    [InlineData("Ready\uFF1F", true)]
    [InlineData("Done. \U0001F642", false)]
    [InlineData("?", true)]
    [InlineData("Can you clear this?\n/Projects/Overview/7", true)]
    [InlineData("Done.\n/Projects/Overview/7", false)]
    [InlineData("/Projects/Overview/7", false)]
    [InlineData("is it this and/or that?", true)]
    [InlineData("Shall I put it in /shared/reports?", true)]
    [InlineData("Is it in\n/shared/reports?", true)]
    [InlineData("Is /Projects/Overview/7 the one?", true)]
    [InlineData("See /Projects/Overview/7", false)]
    [InlineData("Clear it?\n  /prism/ActionTasks/Details/4  \n", true)]
    [InlineData("Clear it?\n/Projects/Overview/7#stage", true)]
    [InlineData("Is it /etc/hosts", false)]
    [InlineData("", false)]
    public void AsksSomething_LooksAtTheLastLineOfWords(string body, bool expected)
        => Assert.Equal(expected, ChatService.AsksSomething(body));

    [Fact]
    public async Task CatchUp_ALongQuestionKeepsItsEnd()
    {
        await using var scope = await GroupScope.CreateAsync();
        await scope.Chat.SendAsync("alice", Direct("bob", string.Join(' ', Enumerable.Repeat("background", 40)) + " so shall I send it today?"));

        var body = Assert.Single((await scope.Chat.GetCatchUpAsync("bob")).Questions).Body;
        Assert.StartsWith("…", body);
        Assert.EndsWith("so shall I send it today?", body);
        Assert.True(body.Length <= 201);
    }

    [Fact]
    public async Task CatchUp_APathSomeoneTyped_StaysInTheWords()
    {
        await using var scope = await GroupScope.CreateAsync();
        await scope.Chat.SendAsync("alice", Direct("bob", "Shall I put it in /shared/reports?"));

        Assert.Equal("Shall I put it in /shared/reports?", Assert.Single((await scope.Chat.GetCatchUpAsync("bob")).Questions).Body);
    }

    [Fact]
    public async Task CatchUp_ALongMentionKeepsItsStart()
    {
        await using var scope = await GroupScope.CreateAsync();
        var desk = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
        await scope.Groups.SendAsync("alice", desk, Mention("@Bob Bhatia please confirm the board " + string.Join(' ', Enumerable.Repeat("background", 40)), "bob"));

        var body = Assert.Single((await scope.Chat.GetCatchUpAsync("bob")).Mentions).Body;
        Assert.StartsWith("@Bob Bhatia please confirm the board", body);
        Assert.EndsWith("…", body);
        Assert.True(body.Length <= 201);
    }

    [Fact]
    public async Task TheUnsentCatchUp_LeavesOutMessagesFromBeforeTheCallerJoined()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
        var since = DateTimeOffset.MinValue;
        var before = await scope.Groups.SendAsync("alice", id, Send("before carol"));
        await scope.Groups.AddMembersAsync("alice", id, new[] { "carol" });
        var after = await scope.Groups.SendAsync("alice", id, Send("after carol"));
        await scope.Chat.UnsendAsync("alice", before.Message!.Id);
        await scope.Chat.UnsendAsync("alice", after.Message!.Id);

        Assert.Equal(new[] { after.Message.Id }, (await scope.Chat.ListUnsentSinceAsync("carol", since)).Ids);
        Assert.Equal(
            new[] { before.Message.Id, after.Message.Id }.OrderBy(i => i),
            (await scope.Chat.ListUnsentSinceAsync("bob", since)).Ids.OrderBy(i => i));
    }

    [Fact]
    public async Task Mentions_AreStoredForMembersOnly_AndCarriedWithTheMessage()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob", "carol" })).Group!.Id;

        var sent = await scope.Groups.SendAsync("alice", id, new ChatGroupSendRequest(
            Guid.NewGuid(), "@Bob Bhatia please check", MentionedUserIds: new[] { "bob", "alice", "dave", "nobody", "bob" }));

        Assert.Equal(ChatSendStatus.Sent, sent.Status);
        Assert.Equal(new[] { "bob" }, sent.Message!.MentionedUserIds);
        var carolView = (await scope.Groups.GetHistoryAsync("carol", id, null, 40))!.Messages.Last();
        Assert.Equal(new[] { "bob" }, carolView.MentionedUserIds);
    }

    [Fact]
    public async Task Reply_InAGroup_OnlyToAMessageTheSenderCanSee()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
        var before = await scope.Groups.SendAsync("alice", id, Send("said before Carol joined"));
        await scope.Groups.AddMembersAsync("alice", id, new[] { "carol" });
        var after = await scope.Groups.SendAsync("bob", id, Send("said after"));

        var hidden = await scope.Groups.SendAsync("carol", id, new ChatGroupSendRequest(Guid.NewGuid(), "quoting what I never saw", ReplyToMessageId: before.Message!.Id));
        Assert.Equal(ChatSendStatus.Invalid, hidden.Status);

        var visible = await scope.Groups.SendAsync("carol", id, new ChatGroupSendRequest(Guid.NewGuid(), "agreed", ReplyToMessageId: after.Message!.Id));
        Assert.Equal(ChatSendStatus.Sent, visible.Status);
        Assert.Equal(after.Message.Id, visible.Message!.ReplyToMessageId);
    }

    [Fact]
    public async Task GroupReactions_AndEdits_ReachOnlyMembersWhoCanSeeTheMessage()
    {
        await using var scope = await GroupScope.CreateAsync();
        var id = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
        var early = await scope.Groups.SendAsync("alice", id, Send("Before Carol"));
        await scope.Groups.AddMembersAsync("alice", id, new[] { "carol" });

        // Carol joined later: she cannot react to it, and its changes are not pushed to her.
        Assert.Equal(ChatChangeStatus.NotFound, (await scope.Chat.ReactAsync("carol", early.Message!.Id, ChatReactionKind.Like, true)).Status);
        var reacted = await scope.Chat.ReactAsync("bob", early.Message.Id, ChatReactionKind.Noted, true);
        Assert.Equal(new[] { "alice", "bob" }, reacted.NotifyUserIds.OrderBy(x => x));
        Assert.Equal(id, reacted.Reactions!.GroupId);

        var edit = await scope.Chat.EditAsync("alice", early.Message.Id, new ChatEditRequest("Before Carol (corrected) @Bob", new[] { "bob", "carol" }));
        Assert.Equal(ChatChangeStatus.Done, edit.Status);
        Assert.Equal(id, edit.Message!.GroupId);
        Assert.Equal(new[] { "alice", "bob" }, edit.NotifyUserIds.OrderBy(x => x));
        Assert.Equal(new[] { "bob" }, edit.Message.MentionedUserIds); // not Carol, who cannot see it
        Assert.Equal(new[] { ChatReactionKind.Noted }, edit.Message.Reactions!.Select(r => r.Kind));
    }

    [Fact]
    public async Task CurrentState_OfLoadedMessages_FollowsWhoMayReadThem()
    {
        await using var scope = await GroupScope.CreateAsync();
        var groupId = (await scope.Groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
        var early = await scope.Groups.SendAsync("alice", groupId, Send("Before Carol"));
        await scope.Groups.AddMembersAsync("alice", groupId, new[] { "carol" });
        var late = await scope.Groups.SendAsync("bob", groupId, Send("After Carol"));
        var direct = await scope.Chat.SendAsync("alice", new ChatSendRequest("bob", Guid.NewGuid(), "Just us"));
        await scope.Chat.ReactAsync("bob", early.Message!.Id, ChatReactionKind.Noted, true);
        await scope.Chat.EditAsync("alice", direct.Message!.Id, new ChatEditRequest("Just us two"));
        var ids = new[] { early.Message.Id, late.Message!.Id, direct.Message.Id, 9999L };

        var bob = await scope.Chat.ListCurrentAsync("bob", ids);
        Assert.Equal(new[] { early.Message.Id, late.Message.Id, direct.Message.Id }, bob.Select(m => m.Id).OrderBy(id => id));
        Assert.Equal(ChatReactionKind.Noted, Assert.Single(bob.Single(m => m.Id == early.Message.Id).Reactions!).Kind);
        var edited = bob.Single(m => m.Id == direct.Message.Id);
        Assert.Equal("Just us two", edited.Body);
        Assert.NotNull(edited.EditedUtc);
        Assert.Equal("bob", edited.RecipientUserId);
        Assert.Equal(groupId, bob.Single(m => m.Id == late.Message.Id).GroupId);

        // Carol joined after the first group message and is not in the direct chat.
        var carol = await scope.Chat.ListCurrentAsync("carol", ids);
        Assert.Equal(new[] { late.Message.Id }, carol.Select(m => m.Id));

        // Unsent: reported as unsent, with no text.
        await scope.Chat.UnsendAsync("alice", direct.Message.Id);
        var gone = Assert.Single(await scope.Chat.ListCurrentAsync("bob", new[] { direct.Message.Id }));
        Assert.True(gone.IsUnsent);
        Assert.Equal(string.Empty, gone.Body);
    }

    private sealed class GroupScope : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private GroupScope(SqliteConnection connection, ApplicationDbContext db)
        {
            _connection = connection;
            Db = db;
            var clock = new StepClock();
            Chat = new ChatService(db, clock, new ChatPresenceTracker(), new TestOptions());
            Groups = new ChatGroupService(db, clock);
        }

        public ApplicationDbContext Db { get; }

        public ChatService Chat { get; }

        public ChatGroupService Groups { get; }

        public static async Task<GroupScope> CreateAsync(int extraUsers = 0)
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();
            var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync();

            db.Users.AddRange(
                Human("alice", "Alice Anand"),
                Human("bob", "Bob Bhatia"),
                Human("carol", "Carol Chauhan"),
                new ApplicationUser { Id = "dave", UserName = "dave", FullName = "Dave Dutta", AccountKind = UserAccountKind.Human, IsDisabled = true });
            for (var i = 0; i < extraUsers; i++)
            {
                db.Users.Add(Human($"user{i}", $"User {i}"));
            }

            await db.SaveChangesAsync();
            return new GroupScope(connection, db);
        }

        private static ApplicationUser Human(string id, string name)
            => new() { Id = id, UserName = id, FullName = name, AccountKind = UserAccountKind.Human };

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class StepClock : IClock
    {
        private DateTimeOffset _now = new(2026, 10, 22, 9, 0, 0, TimeSpan.Zero);

        public DateTimeOffset UtcNow => _now = _now.AddSeconds(1);
    }

    private sealed class TestOptions : IOptionsMonitor<ChatOptions>
    {
        public ChatOptions CurrentValue { get; } = new();

        public ChatOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<ChatOptions, string?> listener) => null;
    }
}
