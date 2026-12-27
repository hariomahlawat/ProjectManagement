using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using ProjectManagement.Configuration;
using ProjectManagement.Contracts.Chat;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Chat;
using ProjectManagement.Services.Chat;
using ProjectManagement.Services;
using Xunit;

namespace ProjectManagement.Tests.Chat;

/// <summary>
/// Replies, edits, reactions and mentions (migration AddChatRepliesReactionsMentions) on
/// PostgreSQL: the migrated schema, its check constraint and cascade, and the queries the SQLite
/// tests cannot vouch for (group locks, set deletes, timestamp comparisons). Creates, migrates
/// and drops its own prism_test_chat_* database on the PRISM_TEST_POSTGRES_CONNECTION server.
/// </summary>
public sealed class ChatPostgresIntegrationTests
{
    [PostgresMigrationFact]
    public async Task RepliesEditsReactionsAndMentions_WorkOnTheMigratedSchema()
    {
        var server = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PRISM_TEST_POSTGRES_CONNECTION")!);
        var databaseName = $"prism_test_chat_{Guid.NewGuid():N}"[..40];
        var maintenance = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "postgres" }.ConnectionString;
        var target = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = databaseName }.ConnectionString;

        await ExecuteAsync(maintenance, $"CREATE DATABASE \"{databaseName}\"");
        try
        {
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(target).Options);
            await db.Database.MigrateAsync();
            db.Users.AddRange(Human("alice"), Human("bob"), Human("carol"));
            await db.SaveChangesAsync();

            var clock = new MovableClock(new DateTimeOffset(2026, 11, 18, 9, 0, 0, TimeSpan.Zero));
            var options = new StaticOptions();
            var chat = new ChatService(db, clock, new ChatPresenceTracker(), options);
            var groups = new ChatGroupService(db, clock, options);

            // A group message mentioning Bob, and Bob's reply to it.
            var groupId = (await groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
            clock.Advance(TimeSpan.FromMinutes(1));
            var ask = await groups.SendAsync("alice", groupId, new ChatGroupSendRequest(Guid.NewGuid(), "@Bob draft please", MentionedUserIds: new[] { "bob", "carol" }));
            Assert.Equal(ChatSendStatus.Sent, ask.Status);
            Assert.Equal(new[] { "bob" }, ask.Message!.MentionedUserIds); // Carol is not in the group
            clock.Advance(TimeSpan.FromMinutes(1));
            var reply = await groups.SendAsync("bob", groupId, new ChatGroupSendRequest(Guid.NewGuid(), "On it", ReplyToMessageId: ask.Message.Id));
            Assert.Equal(ask.Message.Id, reply.Message!.ReplyToMessageId);

            // Carol joins later: she can neither react to nor be mentioned in the earlier message.
            clock.Advance(TimeSpan.FromMinutes(1));
            await groups.AddMembersAsync("alice", groupId, new[] { "carol" });
            Assert.Equal(ChatChangeStatus.NotFound, (await chat.ReactAsync("carol", ask.Message.Id, ChatReactionKind.Like, true)).Status);
            var edit = await chat.EditAsync("alice", ask.Message.Id, new ChatEditRequest("@Bob draft by 1600", new[] { "bob", "carol" }));
            Assert.Equal(ChatChangeStatus.Done, edit.Status);
            Assert.Equal(new[] { "bob" }, edit.Message!.MentionedUserIds);
            Assert.NotNull(edit.Message.EditedUtc);

            // Reactions: on, repeated, off; the check constraint refuses an unknown kind.
            await chat.ReactAsync("bob", ask.Message.Id, ChatReactionKind.Noted, true);
            await chat.ReactAsync("bob", ask.Message.Id, ChatReactionKind.Noted, true);
            var reacted = await chat.ReactAsync("alice", ask.Message.Id, ChatReactionKind.Like, true);
            Assert.Equal(new[] { ChatReactionKind.Noted, ChatReactionKind.Like }, reacted.Reactions!.Reactions.Select(r => r.Kind));
            await chat.ReactAsync("alice", ask.Message.Id, ChatReactionKind.Like, false);
            Assert.Equal(1, await db.ChatMessageReactions.CountAsync());
            await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(target,
                $"INSERT INTO \"ChatMessageReactions\" (\"MessageId\", \"UserId\", \"Kind\", \"CreatedUtc\") VALUES ({ask.Message.Id}, 'bob', 'heart', now())"));

            var history = await groups.GetHistoryAsync("bob", groupId, null, 40);
            var asked = history!.Messages.Single(m => m.Id == ask.Message.Id);
            Assert.Equal("@Bob draft by 1600", asked.Body);
            Assert.Equal(new[] { "bob" }, asked.Reactions!.Single().UserIds);
            Assert.Equal(ask.Message.Id, history.Messages.Single(m => m.Id == reply.Message.Id).ReplyToMessageId);

            // The state check after an outage: what Bob may read, with its edit and reactions;
            // Carol joined after both messages and gets neither.
            var current = await chat.ListCurrentAsync("bob", new[] { ask.Message.Id, reply.Message.Id });
            Assert.Equal("@Bob draft by 1600", current.Single(m => m.Id == ask.Message.Id).Body);
            Assert.Equal(ChatReactionKind.Noted, Assert.Single(current.Single(m => m.Id == ask.Message.Id).Reactions!).Kind);
            Assert.Empty(await chat.ListCurrentAsync("carol", new[] { ask.Message.Id, reply.Message.Id }));

            // Unsending clears its mentions and reactions; the reply keeps pointing at it.
            await chat.UnsendAsync("alice", ask.Message.Id);
            Assert.Equal(0, await db.ChatMessageReactions.CountAsync());
            Assert.Equal(0, await db.ChatMessageMentions.CountAsync());

            // An edit that loses a race with an unsend (another tab, committed from its own
            // connection after the edit's checks) is refused and writes nothing back.
            var direct = await chat.SendAsync("alice", new ChatSendRequest("bob", Guid.NewGuid(), "Wrong figures"));
            var racingOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(target)
                .AddInterceptors(new UnsendFromAnotherConnection(target, direct.Message!.Id))
                .Options;
            await using (var racingDb = new ApplicationDbContext(racingOptions))
            {
                var racing = new ChatService(racingDb, clock, new ChatPresenceTracker(), options);
                var lost = await racing.EditAsync("alice", direct.Message.Id, new ChatEditRequest("Right figures"));
                Assert.Equal(ChatChangeStatus.Invalid, lost.Status);
            }

            var erased = await db.ChatMessages.AsNoTracking().SingleAsync(m => m.Id == direct.Message.Id);
            Assert.NotNull(erased.UnsentUtc);
            Assert.Equal(string.Empty, erased.Body);
            Assert.Null(erased.EditedUtc);

            // Deleting a conversation removes its reactions and mentions with its messages.
            await chat.ReactAsync("alice", reply.Message.Id, ChatReactionKind.Like, true);
            await ExecuteAsync(target, $"DELETE FROM \"ChatConversations\" WHERE \"Id\" = {groupId}");
            Assert.Equal(0, await db.ChatMessageReactions.CountAsync());
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(maintenance, $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)");
        }
    }

    /// <summary>
    /// Migration AddChatSettingsAndIndexes: the two indexes, the mute column's default for a build
    /// that does not know it, and the queries that changed (search by LIKE, mute by one UPDATE,
    /// do not disturb) on PostgreSQL.
    /// </summary>
    [PostgresMigrationFact]
    public async Task SearchSettingsAndIndexes_WorkOnTheMigratedSchema()
    {
        var server = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PRISM_TEST_POSTGRES_CONNECTION")!);
        var databaseName = $"prism_test_chat_{Guid.NewGuid():N}"[..40];
        var maintenance = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "postgres" }.ConnectionString;
        var target = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = databaseName }.ConnectionString;

        await ExecuteAsync(maintenance, $"CREATE DATABASE \"{databaseName}\"");
        try
        {
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(target).Options);
            await db.Database.MigrateAsync();
            db.Users.AddRange(Human("alice"), Human("bob"), Human("carol"));
            await db.SaveChangesAsync();

            var indexes = await db.Database
                .SqlQueryRaw<string>("SELECT indexdef AS \"Value\" FROM pg_indexes WHERE tablename = 'ChatMessages'")
                .ToListAsync();
            Assert.Contains(indexes, i => i.Contains("IX_ChatMessages_BodyTrgm", StringComparison.Ordinal) && i.Contains("gin_trgm_ops", StringComparison.Ordinal));
            Assert.Contains(indexes, i => i.Contains("IX_ChatMessages_ConversationId_UnsentUtc", StringComparison.Ordinal) && i.Contains("IS NOT NULL", StringComparison.Ordinal));

            var clock = new MovableClock(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
            var options = new StaticOptions();
            var chat = new ChatService(db, clock, new ChatPresenceTracker(), options);
            var groups = new ChatGroupService(db, clock, options);

            // Search: what was typed, whatever its case; % and _ are not wildcards.
            await chat.SendAsync("alice", new ChatSendRequest("bob", Guid.NewGuid(), "Trial is 100% complete"));
            await chat.SendAsync("alice", new ChatSendRequest("bob", Guid.NewGuid(), "Trial is 1000 m away"));
            await chat.SendAsync("alice", new ChatSendRequest("bob", Guid.NewGuid(), "see file_name.pdf"));
            var gone = await chat.SendAsync("alice", new ChatSendRequest("bob", Guid.NewGuid(), "see filename.pdf"));
            Assert.Equal("Trial is 100% complete", Assert.Single(await chat.SearchAsync("bob", "100%", 50)).Body);
            Assert.Equal("see file_name.pdf", Assert.Single(await chat.SearchAsync("bob", "FILE_NAME", 50)).Body);
            Assert.Equal(2, (await chat.SearchAsync("bob", "trial IS", 50)).Count);
            Assert.Empty(await chat.SearchAsync("carol", "trial", 50));

            // Catching up on unsent messages reads the partial index's rows.
            clock.Advance(TimeSpan.FromMinutes(1));
            var since = clock.UtcNow;
            await chat.UnsendAsync("alice", gone.Message!.Id);
            Assert.Equal(new[] { gone.Message.Id }, (await chat.ListUnsentSinceAsync("bob", since)).Ids);
            Assert.Empty((await chat.ListUnsentSinceAsync("carol", since)).Ids);

            // Mute: one member's own; a member added by a build without the column is not muted.
            var groupId = (await groups.CreateAsync("alice", "Desk", new[] { "bob" })).Group!.Id;
            Assert.True(await groups.SetMutedAsync("bob", groupId, true));
            Assert.False(await groups.SetMutedAsync("carol", groupId, true));
            await ExecuteAsync(target,
                $"INSERT INTO \"ChatParticipants\" (\"ConversationId\", \"UserId\", \"JoinedUtc\") VALUES ({groupId}, 'carol', now())");
            Assert.Equal(new[] { groupId }, (await chat.GetSettingsAsync("bob")).MutedGroupIds);
            Assert.Empty((await chat.GetSettingsAsync("carol")).MutedGroupIds);
            Assert.Empty((await chat.GetSettingsAsync("alice")).MutedGroupIds);

            // Do not disturb: set, changed and ended, one row.
            await chat.SetDoNotDisturbAsync("bob", clock.UtcNow.AddHours(1), "Do not disturb until 10:01");
            await chat.SetDoNotDisturbAsync("bob", clock.UtcNow.AddHours(2), null);
            var quiet = await chat.GetSettingsAsync("bob");
            Assert.Equal(clock.UtcNow.AddHours(2), quiet.DoNotDisturbUntilUtc);
            Assert.Null(quiet.DoNotDisturbStatus);
            await chat.SetDoNotDisturbAsync("bob", null, null);
            Assert.Null((await chat.GetSettingsAsync("bob")).DoNotDisturbUntilUtc);
            Assert.Equal(1, await db.ChatUserSettings.CountAsync());
            // Catch up (GET /api/chat/catch-up): the question and mention queries, as PostgreSQL
            // runs them. A record sent with "Chat about this" sits on its own line after the words.
            clock.Advance(TimeSpan.FromMinutes(1));
            var asked = await chat.SendAsync("carol", new ChatSendRequest("bob", Guid.NewGuid(), "Can the PDR move to 12 Jan?  \nhttps://prism.example/Projects/Overview/7"));
            await chat.SendAsync("carol", new ChatSendRequest("alice", Guid.NewGuid(), "See https://prism.example/Search?q=pdr for the list"));
            var trials = (await groups.CreateAsync("carol", "Trials", new[] { "bob" })).Group!.Id;
            var called = await groups.SendAsync("carol", trials, new ChatGroupSendRequest(Guid.NewGuid(), "@Bob range is booked", MentionedUserIds: new[] { "bob" }));

            var waiting = await chat.GetCatchUpAsync("bob");
            var question = Assert.Single(waiting.Questions, q => q.PeerUserId == "carol");
            Assert.Equal(asked.Message!.Id, question.MessageId);
            Assert.Equal("Can the PDR move to 12 Jan?", question.Body);
            Assert.Contains(waiting.Mentions, m => m.MessageId == called.Message!.Id && m.GroupId == trials);
            Assert.DoesNotContain((await chat.GetCatchUpAsync("alice")).Questions, q => q.PeerUserId == "carol"); // a "?" inside a link asks nothing

            clock.Advance(TimeSpan.FromMinutes(1));
            await chat.SendAsync("bob", new ChatSendRequest("carol", Guid.NewGuid(), "Yes"));
            Assert.DoesNotContain((await chat.GetCatchUpAsync("bob")).Questions, q => q.PeerUserId == "carol");
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(maintenance, $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)");
        }
    }

    /// <summary>
    /// Two things only a real database can vouch for: the same message sent twice at once is
    /// stored once (the unique index on sender and client id), and two people added to a group
    /// with one place left do not both get in (the row lock on the group).
    /// </summary>
    [PostgresMigrationFact]
    public async Task SendsAndMemberChangesAtTheSameMoment_StayConsistent()
    {
        var server = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PRISM_TEST_POSTGRES_CONNECTION")!);
        var databaseName = $"prism_test_chat_{Guid.NewGuid():N}"[..40];
        var maintenance = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "postgres" }.ConnectionString;
        var target = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = databaseName }.ConnectionString;

        await ExecuteAsync(maintenance, $"CREATE DATABASE \"{databaseName}\"");
        try
        {
            var clock = new MovableClock(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero));
            var options = new StaticOptions();
            ApplicationDbContext NewDb() => new(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(target).Options);

            await using (var setup = NewDb())
            {
                await setup.Database.MigrateAsync();
                setup.Users.AddRange(Human("alice"), Human("bob"), Human("carol"));
                setup.Users.AddRange(Enumerable.Range(0, ChatConversation.MaxGroupMembers).Select(i => Human($"user{i}")));
                await setup.SaveChangesAsync();
            }

            // The same message from two tabs (or a retry racing its first attempt), several times
            // over: each time one row, and both callers get that same message.
            for (var round = 0; round < 5; round++)
            {
                var request = new ChatSendRequest("bob", Guid.NewGuid(), $"Once only {round}");
                await using var first = NewDb();
                await using var second = NewDb();
                var results = await Task.WhenAll(
                    Task.Run(() => new ChatService(first, clock, new ChatPresenceTracker(), options).SendAsync("alice", request)),
                    Task.Run(() => new ChatService(second, clock, new ChatPresenceTracker(), options).SendAsync("alice", request)));
                Assert.All(results, r => Assert.Equal(ChatSendStatus.Sent, r.Status));
                Assert.Equal(results[0].Message!.Id, results[1].Message!.Id);
            }

            await using (var check = NewDb())
            {
                Assert.Equal(5, await check.ChatMessages.CountAsync(m => m.EventKind == null));
            }

            // A group one short of full; two managers' pages each add a different person.
            long groupId;
            await using (var create = NewDb())
            {
                var members = Enumerable.Range(0, ChatConversation.MaxGroupMembers - 2).Select(i => $"user{i}").ToList();
                groupId = (await new ChatGroupService(create, clock, options).CreateAsync("alice", "Nearly full", members)).Group!.Id;
            }

            await using (var first = NewDb())
            await using (var second = NewDb())
            {
                var changes = await Task.WhenAll(
                    Task.Run(() => new ChatGroupService(first, clock, options).AddMembersAsync("alice", groupId, new[] { "bob" })),
                    Task.Run(() => new ChatGroupService(second, clock, options).AddMembersAsync("alice", groupId, new[] { "carol" })));
                Assert.Single(changes, c => c.Status == ChatGroupStatus.Ok);
                Assert.Single(changes, c => c.Status == ChatGroupStatus.Invalid);
            }

            await using (var check = NewDb())
            {
                Assert.Equal(ChatConversation.MaxGroupMembers, await check.ChatParticipants.CountAsync(p => p.ConversationId == groupId));
            }
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(maintenance, $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)");
        }
    }

    private static ApplicationUser Human(string id) => new()
    {
        Id = id,
        UserName = id,
        NormalizedUserName = id.ToUpperInvariant(),
        FullName = id,
        AccountKind = UserAccountKind.Human,
    };

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Before the first write to ChatMessages, unsends the message from a separate connection (committed at once).</summary>
    private sealed class UnsendFromAnotherConnection : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        private readonly string _connectionString;
        private readonly long _messageId;
        private bool _fired;

        public UnsendFromAnotherConnection(string connectionString, long messageId)
        {
            _connectionString = connectionString;
            _messageId = messageId;
        }

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            System.Threading.CancellationToken cancellationToken = default)
        {
            await UnsendAsync(command);
            return result;
        }

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result,
            System.Threading.CancellationToken cancellationToken = default)
        {
            await UnsendAsync(command);
            return result;
        }

        private async Task UnsendAsync(System.Data.Common.DbCommand command)
        {
            if (_fired || !command.CommandText.Contains("UPDATE \"ChatMessages\"", StringComparison.Ordinal))
            {
                return;
            }

            _fired = true;
            await ExecuteAsync(_connectionString,
                $"UPDATE \"ChatMessages\" SET \"Body\" = '', \"UnsentUtc\" = now() WHERE \"Id\" = {_messageId}");
        }
    }

    private sealed class MovableClock : IClock
    {
        public MovableClock(DateTimeOffset start) => UtcNow = start;

        public DateTimeOffset UtcNow { get; private set; }

        public void Advance(TimeSpan by) => UtcNow = UtcNow.Add(by);
    }

    private sealed class StaticOptions : IOptionsMonitor<ChatOptions>
    {
        public ChatOptions CurrentValue { get; } = new();

        public ChatOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<ChatOptions, string?> listener) => null;
    }
}
