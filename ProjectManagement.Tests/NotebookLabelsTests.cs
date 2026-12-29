using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Services;
using ProjectManagement.Services.Notebook;

namespace ProjectManagement.Tests;

public sealed class NotebookLabelsTests
{

    [Fact]
    public async Task Create_label_persists_an_empty_label_and_reuses_case_insensitive_match()
    {
        var (db, service, _) = await CreateFixtureAsync();
        var created = await service.CreateLabelAsync("owner-1", " Procurement ");
        var reused = await service.CreateLabelAsync("owner-1", "procurement");

        Assert.Equal(created.Id, reused.Id);
        Assert.Equal("Procurement", created.Name);
        Assert.Equal(0, created.Count);
        Assert.Single(await db.NotebookTags.ToListAsync());
        Assert.Contains(await service.GetLabelsAsync("owner-1"), label => label.Id == created.Id && label.Count == 0);
    }

    [Fact]
    public async Task Labels_root_does_not_return_every_active_note()
    {
        var (_, service, _) = await CreateFixtureAsync();
        var index = await service.GetIndexAsync("owner-1", "labels", null, null, null, null);
        Assert.Empty(index.Items);
    }

    [Fact]
    public async Task Empty_labels_are_available_in_index_navigation()
    {
        var (_, service, _) = await CreateFixtureAsync();
        var created = await service.CreateLabelAsync("owner-1", "Unused");
        var index = await service.GetIndexAsync("owner-1", "labels", null, null, null, null);
        Assert.Contains(index.Tags, label => label.Id == created.Id && label.Count == 0);
    }

    [Fact]
    public async Task Set_labels_creates_reuses_and_removes_item_links()
    {
        var (db, service, item) = await CreateFixtureAsync();
        var first = await service.SetLabelsAsync("owner-1", item.Id, ["Procurement", "Docs", "docs"], item.Version);
        Assert.Equal(new[] { "Docs", "Procurement" }, first.Tags.OrderBy(x => x));
        Assert.Equal(2, await db.NotebookTags.CountAsync());

        var second = await service.SetLabelsAsync("owner-1", item.Id, ["Docs", "Operations"], first.Version);
        Assert.Equal(new[] { "Docs", "Operations" }, second.Tags.OrderBy(x => x));
        Assert.Equal(2, await db.NotebookItemTags.CountAsync(x => x.NotebookItemId == item.Id));
        Assert.Equal(3, await db.NotebookTags.CountAsync());
    }

    [Fact]
    public async Task Set_labels_with_stale_version_returns_authoritative_item()
    {
        var (_, service, item) = await CreateFixtureAsync();
        var conflict = await Assert.ThrowsAsync<NotebookConcurrencyException>(() =>
            service.SetLabelsAsync("owner-1", item.Id, ["Docs"], Guid.NewGuid()));
        Assert.NotNull(conflict.CurrentItem);
        Assert.Equal(item.Version, conflict.CurrentVersion);
    }

    [Fact]
    public async Task Rename_label_merges_case_insensitive_duplicates_without_duplicate_links()
    {
        var (db, service, item) = await CreateFixtureAsync();
        var first = await service.SetLabelsAsync("owner-1", item.Id, ["Docs", "Operations"], item.Version);
        var docs = await db.NotebookTags.SingleAsync(x => x.NormalizedName == "DOCS");
        await service.RenameLabelAsync("owner-1", docs.Id, "operations");
        Assert.Single(await db.NotebookTags.ToListAsync());
        Assert.Single(await db.NotebookItemTags.Where(x => x.NotebookItemId == item.Id).ToListAsync());
    }

    [Fact]
    public async Task Delete_label_removes_links_but_not_notes()
    {
        var (db, service, item) = await CreateFixtureAsync();
        await service.SetLabelsAsync("owner-1", item.Id, ["Docs"], item.Version);
        var tag = await db.NotebookTags.SingleAsync();
        await service.DeleteLabelAsync("owner-1", tag.Id);
        Assert.Empty(await db.NotebookTags.ToListAsync());
        Assert.Empty(await db.NotebookItemTags.ToListAsync());
        Assert.NotNull(await db.NotebookItems.FindAsync(item.Id));
    }

    [Fact]
    public async Task A_shared_note_is_not_listed_under_its_owners_private_label()
    {
        var (db, service, item) = await CreateFixtureAsync();
        await ShareAsync(db, item);
        await service.SetLabelsAsync("owner-1", item.Id, ["Private"], item.Version);

        var forOwner = await service.GetIndexAsync("owner-1", "home", null, null, "Private", null);
        var forColleague = await service.GetIndexAsync("user-2", "home", null, null, "Private", null);

        Assert.Single(forOwner.OtherItems);
        Assert.Empty(forColleague.OtherItems);
    }

    [Fact]
    public async Task A_note_restored_from_trash_still_says_with_whom_it_is_shared()
    {
        var (db, service, item) = await CreateFixtureAsync();
        await ShareAsync(db, item);
        var trashed = await service.MoveToTrashAsync("owner-1", item.Id, item.Version);
        db.ChangeTracker.Clear();

        var restored = await service.RestoreFromTrashAsync("owner-1", item.Id, trashed.Version);

        Assert.True(restored.IsShared);
        Assert.Equal("Notebook Owner", restored.OwnerDisplayName);
        Assert.Contains(restored.Collaborators, person => person.UserId == "user-2");
    }

    [Fact]
    public async Task New_words_sent_again_after_a_lost_answer_are_kept_when_the_note_was_changed_meanwhile()
    {
        var (db, service, _) = await CreateFixtureAsync();
        var requestId = Guid.NewGuid();
        NotebookCreateInput Request(string body) => new() { ClientRequestId = requestId, Title = "Box", BodyMarkdown = body, Type = NotebookItemType.Note, Priority = NotebookPriority.Normal };
        var first = await service.CreateAsync("owner-1", Request("First thought"));
        var entity = await db.NotebookItems.SingleAsync(x => x.Id == first.Id);
        entity.UpdatedAtUtc = entity.UpdatedAtUtc.AddMinutes(1);
        await db.SaveChangesAsync();

        var same = await service.CreateAsync("owner-1", Request("First thought"));
        var other = await service.CreateAsync("owner-1", Request("Another thought"));
        var again = await service.CreateAsync("owner-1", Request("Another thought"));

        Assert.Equal(first.Id, same.Id);
        Assert.NotEqual(first.Id, other.Id);
        Assert.Equal(other.Id, again.Id);
        Assert.Equal("First thought", (await db.NotebookItems.SingleAsync(x => x.Id == first.Id)).BodyMarkdown);
        Assert.Equal("Another thought", (await db.NotebookItems.SingleAsync(x => x.Id == other.Id)).BodyMarkdown);
    }

    private static async Task ShareAsync(ApplicationDbContext db, NotebookItem item)
    {
        db.Users.Add(new ApplicationUser { Id = "user-2", UserName = "user-2", FullName = "Second User" });
        db.Add(new NotebookItemCollaborator { NotebookItemId = item.Id, UserId = "user-2", AddedByUserId = "owner-1", Role = NotebookCollaborationRole.Viewer });
        await db.SaveChangesAsync();
    }

    private static async Task<(ApplicationDbContext Db, NotebookService Service, NotebookItem Item)> CreateFixtureAsync()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = new ApplicationDbContext(options);
        db.Users.Add(new ApplicationUser { Id = "owner-1", UserName = "owner-1", FullName = "Notebook Owner" });
        await db.SaveChangesAsync();
        var clock = new TestClock { UtcNowValue = DateTimeOffset.UtcNow };
        var item = new NotebookItem { OwnerId = "owner-1", Title = "Note", Type = NotebookItemType.Note, Status = NotebookItemStatus.Active, CreatedAtUtc = clock.UtcNow, UpdatedAtUtc = clock.UtcNow, Version = Guid.NewGuid() };
        db.NotebookItems.Add(item); await db.SaveChangesAsync();
        return (db, new NotebookService(db, new NoOpAuditService(), clock, NullLogger<NotebookService>.Instance), item);
    }

    private sealed class TestClock : IClock { public DateTimeOffset UtcNowValue { get; set; } public DateTimeOffset UtcNow => UtcNowValue; }
    private sealed class NoOpAuditService : IAuditService
    {
        public Task LogAsync(string action, string? message = null, string level = "Info", string? userId = null, string? userName = null, IDictionary<string, string?>? data = null, Microsoft.AspNetCore.Http.HttpContext? http = null) => Task.CompletedTask;
    }
}
