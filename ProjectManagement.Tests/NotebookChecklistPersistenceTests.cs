using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Services;
using ProjectManagement.Services.Notebook;

namespace ProjectManagement.Tests;

public sealed class NotebookChecklistPersistenceTests
{
    [Fact]
    public async Task Repeated_checklist_save_preserves_row_identity_and_created_timestamp()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);

        var first = await service.UpdateChecklistAsync(
            fixture.OwnerId,
            fixture.ItemId,
            "Checklist",
            null,
            [new NotebookChecklistEditRow { ClientKey = "local-1", Text = "First row", SortOrder = 0 }],
            fixture.Version);

        var created = Assert.Single(first.ChecklistItems);
        Assert.True(created.Id > 0);
        Assert.Equal("local-1", created.ClientKey);

        var createdEntity = await db.NotebookChecklistItems.AsNoTracking().SingleAsync();
        var originalCreatedAt = createdEntity.CreatedAtUtc;

        fixture.Clock.UtcNowValue = fixture.Clock.UtcNowValue.AddMinutes(5);
        var second = await service.UpdateChecklistAsync(
            fixture.OwnerId,
            fixture.ItemId,
            "Checklist updated",
            "Body",
            [new NotebookChecklistEditRow { Id = created.Id, Text = "Edited row", SortOrder = 0 }],
            first.Version);

        var updated = Assert.Single(second.ChecklistItems);
        Assert.Equal(created.Id, updated.Id);
        Assert.Equal("Edited row", updated.Text);

        var persisted = await db.NotebookChecklistItems.AsNoTracking().SingleAsync();
        Assert.Equal(created.Id, persisted.Id);
        Assert.Equal(originalCreatedAt, persisted.CreatedAtUtc);
        Assert.Equal("Edited row", persisted.Text);
    }

    [Fact]
    public async Task Checklist_save_deletes_omitted_rows_without_creating_duplicates()
    {
        var fixture = await CreateFixtureAsync(withRows: true);
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);
        var existing = await db.NotebookChecklistItems.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync();

        var result = await service.UpdateChecklistAsync(
            fixture.OwnerId,
            fixture.ItemId,
            "Checklist",
            null,
            [new NotebookChecklistEditRow { Id = existing[1].Id, Text = existing[1].Text, SortOrder = 0 }],
            fixture.Version);

        var only = Assert.Single(result.ChecklistItems);
        Assert.Equal(existing[1].Id, only.Id);
        Assert.Equal(1, await db.NotebookChecklistItems.CountAsync());
    }

    [Fact]
    public async Task Checklist_completion_timestamp_is_set_once_and_cleared_when_reopened()
    {
        var fixture = await CreateFixtureAsync(withRows: true);
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);
        var row = await db.NotebookChecklistItems.AsNoTracking().OrderBy(x => x.Id).FirstAsync();

        var completed = await service.UpdateChecklistAsync(
            fixture.OwnerId,
            fixture.ItemId,
            "Checklist",
            null,
            [new NotebookChecklistEditRow { Id = row.Id, Text = row.Text, IsDone = true, SortOrder = 0 }],
            fixture.Version);

        var completedAt = (await db.NotebookChecklistItems.AsNoTracking().SingleAsync(x => x.Id == row.Id)).CompletedAtUtc;
        Assert.Equal(fixture.Clock.UtcNowValue, completedAt);

        fixture.Clock.UtcNowValue = fixture.Clock.UtcNowValue.AddMinutes(10);
        var stillCompleted = await service.UpdateChecklistAsync(
            fixture.OwnerId,
            fixture.ItemId,
            "Checklist",
            null,
            [new NotebookChecklistEditRow { Id = row.Id, Text = row.Text, IsDone = true, SortOrder = 0 }],
            completed.Version);

        Assert.Equal(completedAt, (await db.NotebookChecklistItems.AsNoTracking().SingleAsync(x => x.Id == row.Id)).CompletedAtUtc);

        await service.UpdateChecklistAsync(
            fixture.OwnerId,
            fixture.ItemId,
            "Checklist",
            null,
            [new NotebookChecklistEditRow { Id = row.Id, Text = row.Text, IsDone = false, SortOrder = 0 }],
            stillCompleted.Version);

        Assert.Null((await db.NotebookChecklistItems.AsNoTracking().SingleAsync(x => x.Id == row.Id)).CompletedAtUtc);
    }

    [Fact]
    public async Task Checklist_update_rejects_foreign_row_id()
    {
        var fixture = await CreateFixtureAsync(withRows: true);
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);

        var foreignItem = new NotebookItem
        {
            OwnerId = fixture.OwnerId,
            Title = "Other",
            Type = NotebookItemType.Checklist,
            CreatedAtUtc = fixture.Clock.UtcNowValue,
            UpdatedAtUtc = fixture.Clock.UtcNowValue
        };
        foreignItem.ChecklistItems.Add(new NotebookChecklistItem
        {
            Text = "Foreign",
            SortOrder = 0,
            CreatedAtUtc = fixture.Clock.UtcNowValue
        });
        db.NotebookItems.Add(foreignItem);
        await db.SaveChangesAsync();
        var foreignRowId = foreignItem.ChecklistItems.Single().Id;

        await Assert.ThrowsAsync<NotebookValidationException>(() =>
            service.UpdateChecklistAsync(
                fixture.OwnerId,
                fixture.ItemId,
                "Changed title",
                "Changed body",
                [new NotebookChecklistEditRow { Id = foreignRowId, Text = "Foreign", SortOrder = 0 }],
                fixture.Version));
    }

    [Fact]
    public async Task Checklist_update_rejects_duplicate_client_keys()
    {
        var fixture = await CreateFixtureAsync(withRows: true);
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);

        await Assert.ThrowsAsync<NotebookValidationException>(() =>
            service.UpdateChecklistAsync(
                fixture.OwnerId,
                fixture.ItemId,
                "Changed title",
                "Changed body",
                [
                    new NotebookChecklistEditRow { ClientKey = "duplicate", Text = "One", SortOrder = 0 },
                    new NotebookChecklistEditRow { ClientKey = "duplicate", Text = "Two", SortOrder = 1 }
                ],
                fixture.Version));
    }

    [Fact]
    public async Task Invalid_checklist_request_does_not_mutate_tracked_item()
    {
        var fixture = await CreateFixtureAsync(withRows: true);
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);

        var before = await db.NotebookItems
            .Include(x => x.ChecklistItems)
            .SingleAsync(x => x.Id == fixture.ItemId);
        var originalTitle = before.Title;
        var originalBody = before.BodyMarkdown;
        var originalVersion = before.Version;
        var originalUpdatedAt = before.UpdatedAtUtc;
        var originalRows = before.ChecklistItems
            .OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Text, x.IsDone, x.SortOrder, x.CompletedAtUtc })
            .ToArray();

        await Assert.ThrowsAsync<NotebookValidationException>(() =>
            service.UpdateChecklistAsync(
                fixture.OwnerId,
                fixture.ItemId,
                "Changed title",
                "Changed body",
                [
                    new NotebookChecklistEditRow { ClientKey = "duplicate", Text = "One", SortOrder = 0 },
                    new NotebookChecklistEditRow { ClientKey = "duplicate", Text = "Two", SortOrder = 1 }
                ],
                fixture.Version));

        var tracked = await db.NotebookItems
            .Include(x => x.ChecklistItems)
            .SingleAsync(x => x.Id == fixture.ItemId);

        Assert.Equal(originalTitle, tracked.Title);
        Assert.Equal(originalBody, tracked.BodyMarkdown);
        Assert.Equal(originalVersion, tracked.Version);
        Assert.Equal(originalUpdatedAt, tracked.UpdatedAtUtc);
        Assert.Equal(EntityState.Unchanged, db.Entry(tracked).State);

        var currentRows = tracked.ChecklistItems
            .OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Text, x.IsDone, x.SortOrder, x.CompletedAtUtc })
            .ToArray();
        Assert.Equal(originalRows, currentRows);
        Assert.All(tracked.ChecklistItems, row =>
            Assert.Equal(EntityState.Unchanged, db.Entry(row).State));
    }

    [Fact]
    public async Task Stale_version_returns_authoritative_item_and_content_update_preserves_metadata()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);

        var item = await db.NotebookItems.SingleAsync(x => x.Id == fixture.ItemId);
        item.IsPinned = true;
        item.IsFavorite = true;
        item.Priority = NotebookPriority.High;
        item.ColorKey = "amber";
        await db.SaveChangesAsync();

        var conflict = await Assert.ThrowsAsync<NotebookConcurrencyException>(() =>
            service.UpdateContentAsync(
                fixture.OwnerId,
                fixture.ItemId,
                "Stale title",
                "Stale body",
                Guid.NewGuid()));

        Assert.NotNull(conflict.CurrentItem);
        Assert.Equal(item.Version, conflict.CurrentVersion);
        Assert.Equal(item.Version, conflict.CurrentItem!.Version);
        Assert.Equal(item.Title, conflict.CurrentItem.Title);

        var updated = await service.UpdateContentAsync(
            fixture.OwnerId,
            fixture.ItemId,
            "New title",
            "New body",
            item.Version);

        Assert.True(updated.IsPinned);
        Assert.True(updated.IsFavorite);
        Assert.Equal(NotebookPriority.High, updated.Priority);
        Assert.Equal("amber", updated.ColorKey);
    }

    [Fact]
    public async Task Hiding_checkboxes_keeps_the_text_above_the_list_and_undo_puts_everything_back()
    {
        var fixture = await CreateFixtureAsync(withRows: true);
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);
        var item = await db.NotebookItems.Include(x => x.ChecklistItems).SingleAsync(x => x.Id == fixture.ItemId);
        item.BodyMarkdown = "Why we need these";
        item.ChecklistItems.Single(row => row.Text == "Two").IsDone = true;
        await db.SaveChangesAsync();

        var note = await service.ConvertTypeAsync(fixture.OwnerId, fixture.ItemId, NotebookItemType.Note, fixture.Version);

        Assert.Equal(NotebookItemType.Note, note.Type);
        Assert.Equal("Why we need these\n\nOne\nTwo", note.BodyMarkdown!.ReplaceLineEndings("\n"));
        Assert.Empty(note.ChecklistItems);

        var undone = await service.ConvertTypeAsync(
            fixture.OwnerId,
            fixture.ItemId,
            NotebookItemType.Checklist,
            note.Version,
            new NotebookConversionContent("Why we need these",
            [
                new NotebookChecklistEditRow { Id = 1, Text = "One" },
                new NotebookChecklistEditRow { Id = 2, Text = "Two", IsDone = true }
            ]));

        Assert.Equal(NotebookItemType.Checklist, undone.Type);
        Assert.Equal("Why we need these", undone.BodyMarkdown);
        Assert.Equal([("One", false), ("Two", true)], undone.ChecklistItems.Select(row => (row.Text, row.IsDone)));
    }

    [Fact]
    public async Task Undoing_show_checkboxes_puts_the_text_back_with_its_blank_lines()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);
        var item = await db.NotebookItems.SingleAsync(x => x.Id == fixture.ItemId);
        item.Type = NotebookItemType.Note;
        item.BodyMarkdown = "First\n\n  Second";
        await db.SaveChangesAsync();

        var checklist = await service.ConvertTypeAsync(fixture.OwnerId, fixture.ItemId, NotebookItemType.Checklist, fixture.Version);
        Assert.Equal(["First", "Second"], checklist.ChecklistItems.Select(row => row.Text));

        var undone = await service.ConvertTypeAsync(
            fixture.OwnerId, fixture.ItemId, NotebookItemType.Note, checklist.Version, new NotebookConversionContent("First\n\n  Second", []));

        Assert.Equal("First\n\n  Second", undone.BodyMarkdown);
        Assert.Empty(undone.ChecklistItems);
    }

    [Theory]
    [InlineData(201, 5, "This note has 201 lines")]
    [InlineData(2, 501, "longer than 500 characters")]
    public async Task Show_checkboxes_is_refused_when_the_list_could_not_be_saved_afterwards(int lines, int length, string expected)
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);
        var item = await db.NotebookItems.SingleAsync(x => x.Id == fixture.ItemId);
        item.Type = NotebookItemType.Note;
        item.BodyMarkdown = string.Join("\n", Enumerable.Repeat(new string('x', length), lines));
        await db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<NotebookValidationException>(() =>
            service.ConvertTypeAsync(fixture.OwnerId, fixture.ItemId, NotebookItemType.Checklist, fixture.Version));

        Assert.Contains(expected, error.Message);
        Assert.Empty(await db.NotebookChecklistItems.ToListAsync());
    }

    [Fact]
    public async Task Repeating_a_create_whose_answer_was_lost_keeps_the_text_written_since()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);
        db.NotebookTags.Add(new NotebookTag { OwnerId = fixture.OwnerId, Name = "Trip", NormalizedName = "TRIP" });
        await db.SaveChangesAsync();
        NotebookCreateInput Input(string body, params string[] tags) => new()
        {
            ClientRequestId = Guid.Parse("7d8f3a52-52a1-4c80-9a59-0d5d6a3b7c11"),
            Title = "Visit",
            BodyMarkdown = body,
            Type = NotebookItemType.Checklist,
            ChecklistRows = [new NotebookChecklistEditRow { Text = "Ticket", IsDone = true }],
            Tags = tags
        };

        var first = await service.CreateAsync(fixture.OwnerId, Input("One"));
        var same = await service.CreateAsync(fixture.OwnerId, Input("One"));
        Assert.Equal((first.Id, first.Version), (same.Id, same.Version));

        fixture.Clock.UtcNowValue = fixture.Clock.UtcNowValue.AddMinutes(1);
        await service.CreateAsync(fixture.OwnerId, Input("One and two"));
        fixture.Clock.UtcNowValue = fixture.Clock.UtcNowValue.AddMinutes(1);
        var third = await service.CreateAsync(fixture.OwnerId, Input("One and two, and three", "Trip"));

        Assert.Equal(first.Id, third.Id);
        Assert.Equal("One and two, and three", third.BodyMarkdown);
        Assert.Equal("Ticket", Assert.Single(third.ChecklistItems).Text);
        Assert.Equal(["Trip"], third.Tags);

        // The first version arriving late, after the longer one: the same note, not a second one.
        var superseded = await service.CreateAsync(fixture.OwnerId, Input("One"));
        Assert.Equal((third.Id, third.Version, "One and two, and three"), (superseded.Id, superseded.Version, superseded.BodyMarkdown));

        // Changed in the ordinary way since: a late repeat must not overwrite it.
        fixture.Clock.UtcNowValue = fixture.Clock.UtcNowValue.AddMinutes(1);
        await service.SetColourAsync(fixture.OwnerId, first.Id, "green", third.Version);
        var late = await service.CreateAsync(fixture.OwnerId, Input("One"));
        Assert.Equal("One and two, and three", late.BodyMarkdown);
        Assert.Equal(2, await db.NotebookItems.CountAsync());
    }

    [Fact]
    public async Task Repeats_arriving_out_of_order_never_take_anything_away()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);
        var requestId = Guid.NewGuid();
        var reminder = fixture.Clock.UtcNowValue.AddDays(1);
        NotebookCreateInput Input(bool later) => new()
        {
            ClientRequestId = requestId,
            Title = "Visit",
            Type = NotebookItemType.Checklist,
            ChecklistRows = [new NotebookChecklistEditRow { Text = "Ticket", IsDone = later }],
            ColorKey = later ? "green" : null,
            IsPinned = later,
            ReminderAtUtc = later ? reminder : null
        };

        await service.CreateAsync(fixture.OwnerId, Input(later: false));
        var later = await service.CreateAsync(fixture.OwnerId, Input(later: true));
        var stale = await service.CreateAsync(fixture.OwnerId, Input(later: false));

        Assert.Equal((later.Id, later.Version), (stale.Id, stale.Version));
        Assert.True(Assert.Single(stale.ChecklistItems).IsDone);
        Assert.Equal(("green", true, (DateTimeOffset?)reminder), (stale.ColorKey, stale.IsPinned, stale.ReminderAtUtc));
        Assert.Equal(2, await db.NotebookItems.CountAsync());
    }

    [Fact]
    public async Task Repeating_a_create_tells_rows_with_the_same_text_apart()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);
        var requestId = Guid.NewGuid();
        NotebookCreateInput Input(params bool[] done) => new()
        {
            ClientRequestId = requestId,
            Title = "Calls",
            Type = NotebookItemType.Checklist,
            ChecklistRows = done.Select((isDone, index) => new NotebookChecklistEditRow { Text = "Call", IsDone = isDone, SortOrder = index }).ToArray()
        };
        async Task<List<bool>> RepeatAsync(params bool[] done) =>
            (await service.CreateAsync(fixture.OwnerId, Input(done))).ChecklistItems.Select(row => row.IsDone).ToList();

        await service.CreateAsync(fixture.OwnerId, Input(false, true));

        Assert.Equal(new List<bool> { false, true }, await RepeatAsync(false, true));
        Assert.Equal(new List<bool> { false, true, false }, await RepeatAsync(false, true, false));
        Assert.Equal(new List<bool> { true, true, false }, await RepeatAsync(true, true, false));
        Assert.Equal(2, await db.NotebookItems.CountAsync());
    }

    [Fact]
    public async Task Another_note_written_in_the_same_box_never_replaces_the_one_already_saved()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);
        var requestId = Guid.NewGuid();
        NotebookCreateInput Input(string title, string body) => new() { ClientRequestId = requestId, Title = title, BodyMarkdown = body };

        var first = await service.CreateAsync(fixture.OwnerId, Input("Visit", "Call the vendor"));
        var second = await service.CreateAsync(fixture.OwnerId, Input("Return", "Send the figures"));
        var repeated = await service.CreateAsync(fixture.OwnerId, Input("Return", "Send the figures"));

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(second.Id, repeated.Id);
        Assert.Equal("Call the vendor", (await service.GetDetailAsync(fixture.OwnerId, first.Id))!.BodyMarkdown);
        Assert.Equal("Send the figures", second.BodyMarkdown);
    }

    [Theory]
    [InlineData("Journey")]
    [InlineData(null)]
    public async Task Repeating_a_create_does_not_bring_back_a_label_renamed_or_deleted_meanwhile(string? renamedTo)
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);
        var requestId = Guid.NewGuid();
        NotebookCreateInput Input(string body) => new() { ClientRequestId = requestId, Title = "Visit", BodyMarkdown = body, Tags = ["Trip"] };
        await service.CreateAsync(fixture.OwnerId, Input("One"));
        var labelId = await db.NotebookTags.Select(tag => tag.Id).SingleAsync();
        if (renamedTo is null) await service.DeleteLabelAsync(fixture.OwnerId, labelId);
        else await service.RenameLabelAsync(fixture.OwnerId, labelId, renamedTo);

        string[] expected = renamedTo is null ? [] : [renamedTo];
        Assert.Equal(expected, (await service.CreateAsync(fixture.OwnerId, Input("One"))).Tags);
        var longer = await service.CreateAsync(fixture.OwnerId, Input("One and two"));

        Assert.Equal("One and two", longer.BodyMarkdown);
        Assert.Equal(expected, longer.Tags);
        Assert.Equal(expected, await db.NotebookTags.Select(tag => tag.Name).ToArrayAsync());
    }

    [Fact]
    public async Task Hiding_checkboxes_is_refused_when_the_text_would_not_fit_in_a_note()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        var service = CreateService(db, fixture.Clock);
        var item = await db.NotebookItems.Include(x => x.ChecklistItems).SingleAsync(x => x.Id == fixture.ItemId);
        for (var index = 0; index < 50; index++)
        {
            item.ChecklistItems.Add(new NotebookChecklistItem { Text = new string('x', 450), SortOrder = index, CreatedAtUtc = fixture.Clock.UtcNow });
        }

        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<NotebookValidationException>(() =>
            service.ConvertTypeAsync(fixture.OwnerId, fixture.ItemId, NotebookItemType.Note, fixture.Version));

        Assert.Equal(50, await db.NotebookChecklistItems.CountAsync());
        Assert.Equal(NotebookItemType.Checklist, (await db.NotebookItems.AsNoTracking().SingleAsync()).Type);
    }

    private static NotebookService CreateService(ApplicationDbContext db, TestClock clock) =>
        new(db, new NoOpAuditService(), clock, NullLogger<NotebookService>.Instance);

    private static async Task<Fixture> CreateFixtureAsync(bool withRows = false)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(warnings => warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var db = new ApplicationDbContext(options);
        db.Users.Add(new ApplicationUser { Id = "owner-1", UserName = "owner-1", FullName = "Notebook Owner" });
        var clock = new TestClock { UtcNowValue = new DateTimeOffset(2026, 6, 22, 10, 0, 0, TimeSpan.Zero) };
        var ownerId = "owner-1";
        var item = new NotebookItem
        {
            OwnerId = ownerId,
            Title = "Checklist",
            Type = NotebookItemType.Checklist,
            Status = NotebookItemStatus.Active,
            Priority = NotebookPriority.Normal,
            CreatedAtUtc = clock.UtcNowValue,
            UpdatedAtUtc = clock.UtcNowValue,
            Version = Guid.NewGuid()
        };

        if (withRows)
        {
            item.ChecklistItems.Add(new NotebookChecklistItem { Text = "One", SortOrder = 0, CreatedAtUtc = clock.UtcNowValue });
            item.ChecklistItems.Add(new NotebookChecklistItem { Text = "Two", SortOrder = 1, CreatedAtUtc = clock.UtcNowValue });
        }

        db.NotebookItems.Add(item);
        await db.SaveChangesAsync();
        return new Fixture(db, clock, ownerId, item.Id, item.Version);
    }

    private sealed record Fixture(
        ApplicationDbContext Db,
        TestClock Clock,
        string OwnerId,
        Guid ItemId,
        Guid Version);

    private sealed class TestClock : IClock
    {
        public DateTimeOffset UtcNowValue { get; set; }
        public DateTimeOffset UtcNow => UtcNowValue;
    }

    private sealed class NoOpAuditService : IAuditService
    {
        public Task LogAsync(
            string action,
            string? message = null,
            string level = "Info",
            string? userId = null,
            string? userName = null,
            IDictionary<string, string?>? data = null,
            Microsoft.AspNetCore.Http.HttpContext? http = null) => Task.CompletedTask;
    }
}
