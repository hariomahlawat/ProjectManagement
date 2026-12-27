using ProjectManagement.Services.Chat;
using Xunit;

namespace ProjectManagement.Tests.Chat;

public sealed class ChatPresenceTrackerTests
{
    [Fact]
    public void UserStaysOnlineUntilTheLastTabDisconnects()
    {
        var tracker = new ChatPresenceTracker();

        Assert.Equal((ChatPresence.Offline, ChatPresence.Online), tracker.Connect("alice", "tab-1"));
        Assert.Equal((ChatPresence.Online, ChatPresence.Online), tracker.Connect("alice", "tab-2"));

        Assert.Equal((ChatPresence.Online, ChatPresence.Online), tracker.Disconnect("alice", "tab-1"));
        Assert.True(tracker.IsOnline("alice"));

        Assert.Equal((ChatPresence.Online, ChatPresence.Offline), tracker.Disconnect("alice", "tab-2"));
        Assert.False(tracker.IsOnline("alice"));
    }

    [Fact]
    public void ClosingTheLastTabWithGrace_KeepsTheStatus_UntilTheWaitEndsOrTheyReturn()
    {
        var tracker = new ChatPresenceTracker();
        tracker.Connect("alice", "tab-1");
        tracker.Connect("alice", "tab-2");

        var (stillOpen, noTicket) = tracker.DisconnectWithGrace("alice", "tab-1");
        Assert.Equal((ChatPresence.Online, ChatPresence.Online), stillOpen);
        Assert.Null(noTicket);

        tracker.SetAway("alice", "tab-2", true);
        var (leaving, ticket) = tracker.DisconnectWithGrace("alice", "tab-2");
        Assert.Equal((ChatPresence.Away, ChatPresence.Away), leaving);
        Assert.NotNull(ticket);
        Assert.Equal(ChatPresence.Away, tracker.StatusOf("alice"));
        Assert.Equal(ChatPresence.Away, tracker.Snapshot()["alice"]);
        // A late report from the closed tab changes nothing.
        Assert.Equal((ChatPresence.Away, ChatPresence.Away), tracker.SetAway("alice", "tab-2", false));

        // Back in time: online, and the old wait no longer takes them offline.
        Assert.Equal((ChatPresence.Away, ChatPresence.Online), tracker.Connect("alice", "tab-3"));
        Assert.Equal((ChatPresence.Online, ChatPresence.Online), tracker.Expire("alice", ticket!.Value));

        // Gone for good: offline when the wait ends, and only for the latest closing.
        var (_, first) = tracker.DisconnectWithGrace("alice", "tab-3");
        tracker.Connect("alice", "tab-4");
        var (_, second) = tracker.DisconnectWithGrace("alice", "tab-4");
        Assert.Equal((ChatPresence.Online, ChatPresence.Online), tracker.Expire("alice", first!.Value));
        Assert.Equal((ChatPresence.Online, ChatPresence.Offline), tracker.Expire("alice", second!.Value));
        Assert.False(tracker.Snapshot().ContainsKey("alice"));

        // Someone who was never connected gets no wait.
        var (nobody, none) = tracker.DisconnectWithGrace("bob", "tab-9");
        Assert.Equal((ChatPresence.Offline, ChatPresence.Offline), nobody);
        Assert.Null(none);
    }

    [Fact]
    public void UserIsAwayOnlyWhenEveryTabIsIdle()
    {
        var tracker = new ChatPresenceTracker();
        tracker.Connect("alice", "tab-1");
        tracker.Connect("alice", "tab-2");

        Assert.Equal((ChatPresence.Online, ChatPresence.Online), tracker.SetAway("alice", "tab-1", true));
        Assert.Equal((ChatPresence.Online, ChatPresence.Away), tracker.SetAway("alice", "tab-2", true));
        Assert.Equal(ChatPresence.Away, tracker.StatusOf("alice"));
        Assert.True(tracker.IsOnline("alice"));

        // Opening a fresh tab, or activity in either, brings the user back.
        Assert.Equal((ChatPresence.Away, ChatPresence.Online), tracker.Connect("alice", "tab-3"));
        Assert.Equal((ChatPresence.Online, ChatPresence.Away), tracker.Disconnect("alice", "tab-3"));
        Assert.Equal((ChatPresence.Away, ChatPresence.Online), tracker.SetAway("alice", "tab-1", false));
    }

    [Fact]
    public void ClosingTheOnlyActiveTabLeavesTheUserAway()
    {
        var tracker = new ChatPresenceTracker();
        tracker.Connect("alice", "active");
        tracker.Connect("alice", "idle");
        tracker.SetAway("alice", "idle", true);

        Assert.Equal((ChatPresence.Online, ChatPresence.Away), tracker.Disconnect("alice", "active"));
    }

    [Fact]
    public void LateOrUnknownCallsAreIgnored()
    {
        var tracker = new ChatPresenceTracker();

        Assert.Equal((ChatPresence.Offline, ChatPresence.Offline), tracker.Disconnect("ghost", "tab"));
        Assert.Equal((ChatPresence.Offline, ChatPresence.Offline), tracker.SetAway("ghost", "tab", false));
        Assert.Empty(tracker.Snapshot());

        tracker.Connect("alice", "tab-1");
        tracker.Disconnect("alice", "tab-1");
        tracker.SetAway("alice", "tab-1", false); // arrives after the tab closed
        Assert.Equal(ChatPresence.Offline, tracker.StatusOf("alice"));
    }
}
