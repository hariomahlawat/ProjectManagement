using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Services;
using ProjectManagement.ViewModels.Notebook;

namespace ProjectManagement.Services.Notebook;

public sealed class NotebookService : INotebookService
{
    private readonly IAuditService _audit;
    private readonly IClock _clock;
    private readonly ApplicationDbContext _db;
    private readonly ILogger<NotebookService> _logger;
    private readonly INotebookNotificationService? _notifications;

    public NotebookService(
        ApplicationDbContext db,
        IAuditService audit,
        IClock clock,
        ILogger<NotebookService> logger,
        INotebookNotificationService? notifications = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _notifications = notifications;
    }

    // SECTION: Read model composition
    public async Task<NotebookIndexVm> GetIndexAsync(
        string ownerId,
        string view,
        string? query,
        string? filter,
        string? tag,
        Guid? selectedId,
        CancellationToken ct = default)
    {
        view = NormalizeView(view);
        filter = NormalizeFilter(filter);
        tag = NormalizeTagFilter(tag);
        var bounds = TodayBounds(_clock.UtcNow);

        var accessibleQuery = _db.NotebookItems
            .AsNoTracking()
            .AsSplitQuery()
            .Include(item => item.Owner)
            .Include(item => item.Collaborators).ThenInclude(collaborator => collaborator.User)
            .Include(item => item.Tags)
            .ThenInclude(itemTag => itemTag.NotebookTag)
            .Include(item => item.ChecklistItems)
            .Where(item => item.OwnerId == ownerId || item.Collaborators.Any(collaborator => collaborator.UserId == ownerId));

        var ownedQuery = accessibleQuery.Where(item => item.OwnerId == ownerId);
        var sharedQuery = accessibleQuery.Where(item =>
            item.OwnerId != ownerId &&
            item.Collaborators.Any(collaborator => collaborator.UserId == ownerId));

        // Active shared notes participate in the main notebook experience, just as they do in
        // Google Keep. Owner-only lifecycle views remain isolated so a collaborator cannot
        // accidentally browse or operate on the owner's archive, completed items or trash.
        var scopedQuery = view switch
        {
            "shared" => sharedQuery,
            "home" or "today" or "overdue" or "reminders" => accessibleQuery,
            _ => ownedQuery
        };

        var baseQuery = view == "trash"
            ? scopedQuery.Where(item => item.DeletedAtUtc != null)
            : scopedQuery.Where(item => item.DeletedAtUtc == null);

        var filteredBaseQuery = ApplySearch(baseQuery, query, ownerId);

        if (!string.IsNullOrWhiteSpace(tag))
        {
            filteredBaseQuery = filteredBaseQuery.Where(item => item.Tags.Any(itemTag =>
                itemTag.NotebookTag != null && itemTag.NotebookTag.OwnerId == ownerId && itemTag.NotebookTag.NormalizedName == tag));
        }

        filteredBaseQuery = ApplyTypeFilter(filteredBaseQuery, filter);

        var activeQuery = ActiveItems(filteredBaseQuery);
        var remindersQuery = ReminderItems(activeQuery);

        var filteredQuery = view switch
        {
            "today" => activeQuery.Where(item =>
                item.ReminderAtUtc != null &&
                item.ReminderAtUtc >= bounds.StartUtc &&
                item.ReminderAtUtc < bounds.EndUtc),
            "overdue" => activeQuery.Where(item =>
                item.ReminderAtUtc != null &&
                item.ReminderAtUtc < bounds.StartUtc),
            "labels" when !string.IsNullOrWhiteSpace(tag) => activeQuery,
            "labels" => activeQuery.Where(_ => false),
            "reminders" => remindersQuery,
            "shared" => activeQuery,
            "archive" or "archived" => filteredBaseQuery.Where(item => item.Status == NotebookItemStatus.Archived),
            "completed" => filteredBaseQuery.Where(item => item.Status == NotebookItemStatus.Completed),
            "trash" => filteredBaseQuery,
            _ => activeQuery
        };

        NotebookItemListVm[] items = Array.Empty<NotebookItemListVm>();
        NotebookItemListVm[] pinned = Array.Empty<NotebookItemListVm>();
        NotebookItemListVm[] recent = Array.Empty<NotebookItemListVm>();

        // SECTION: Read only the collection the current page actually renders.
        // Home uses the manually ordered Pinned/Others board; every other view uses
        // the filtered Items collection. This avoids loading the full notebook two or
        // three times now that the historical 80-card cap has been removed.
        if (view == "home")
        {
            pinned = (await activeQuery
                    .Where(item => item.Status == NotebookItemStatus.Active &&
                                   item.OwnerId == ownerId &&
                                   item.IsPinned)
                    .OrderBy(item => item.SortOrder)
                    .ThenByDescending(item => item.UpdatedAtUtc)
                    .ToListAsync(ct))
                .Select(item => ToListVm(item, bounds, ownerId))
                .ToArray();

            recent = (await activeQuery
                    .Where(item => item.Status == NotebookItemStatus.Active &&
                                   (item.OwnerId != ownerId || !item.IsPinned))
                    // Owned cards remain the reorderable section. Shared cards follow them
                    // so another user's SortOrder cannot destabilise this user's board.
                    .OrderBy(item => item.OwnerId != ownerId)
                    .ThenBy(item => item.SortOrder)
                    .ThenByDescending(item => item.UpdatedAtUtc)
                    .ToListAsync(ct))
                .Select(item => ToListVm(item, bounds, ownerId))
                .ToArray();
        }
        else
        {
            items = (await filteredQuery
                    .OrderByDescending(item => item.IsPinned)
                    .ThenBy(item => item.ReminderAtUtc == null)
                    .ThenBy(item => item.ReminderAtUtc)
                    .ThenByDescending(item => item.UpdatedAtUtc)
                    .ToListAsync(ct))
                .Select(item => ToListVm(item, bounds, ownerId))
                .ToArray();
        }

        var sticky = Array.Empty<NotebookItemListVm>();
        var due = Array.Empty<NotebookItemListVm>();

        // SECTION: Board-first selection
        NotebookItemDetailVm? selected = null;
        if (selectedId.HasValue)
        {
            selected = await LoadSelectedAsync(ownerId, selectedId.Value, bounds, ct);
        }

        return new NotebookIndexVm
        {
            View = view,
            Query = query,
            Filter = filter,
            Tag = tag,
            Items = items,
            PinnedItems = pinned,
            StickyItems = sticky,
            DueItems = due,
            OtherItems = recent,
            SelectedItem = selected,
            Summary = await BuildSummary(ownerId, bounds, ct),
            RailItems = await BuildRail(ownerId, view, bounds, ct),
            Tags = await BuildTags(ownerId, ct)
        };
    }


    public async Task<NotebookWidgetVm> GetWidgetAsync(
        string ownerId,
        int take = 5,
        CancellationToken ct = default)
    {
        var nowUtc = _clock.UtcNow;
        var bounds = TodayBounds(nowUtc);

        var baseQuery = _db.NotebookItems
            .AsNoTracking()
            .Where(item =>
                item.OwnerId == ownerId &&
                item.DeletedAtUtc == null &&
                item.Status == NotebookItemStatus.Active);

        var reminderQuery = baseQuery.Where(item => item.ReminderAtUtc != null);

        var dueItems = await reminderQuery
            .Where(item => item.ReminderAtUtc >= bounds.StartUtc && item.ReminderAtUtc < bounds.EndUtc)
            .OrderBy(item => item.ReminderAtUtc)
            .Take(take)
            .Select(item => new NotebookWidgetItemVm
            {
                Id = item.Id,
                Title = item.Title,
                Type = item.Type,
                ReminderAtUtc = item.ReminderAtUtc,
                IsOverdue = item.ReminderAtUtc < bounds.StartUtc,
                OpenUrl = $"/Notebook?view=today&note={item.Id}"
            })
            .ToListAsync(ct);

        var pinnedItems = await baseQuery
            .Where(item => item.IsPinned)
            .OrderByDescending(item => item.UpdatedAtUtc)
            .Take(take)
            .Select(item => new NotebookWidgetItemVm
            {
                Id = item.Id,
                Title = item.Title,
                Type = item.Type,
                ReminderAtUtc = item.ReminderAtUtc,
                OpenUrl = $"/Notebook?view=home&note={item.Id}"
            })
            .ToListAsync(ct);

        IReadOnlyList<NotebookWidgetItemVm> stickyItems = Array.Empty<NotebookWidgetItemVm>();

        return new NotebookWidgetVm
        {
            DueTodayCount = await reminderQuery.CountAsync(item =>
                item.ReminderAtUtc >= bounds.StartUtc &&
                item.ReminderAtUtc < bounds.EndUtc,
                ct),
            OverdueCount = await reminderQuery.CountAsync(item => item.ReminderAtUtc < bounds.StartUtc, ct),
            DueItems = dueItems,
            PinnedItems = pinnedItems,
            StickyItems = stickyItems
        };
    }



    public async Task<IReadOnlyDictionary<string, int>> GetCountsAsync(string ownerId, CancellationToken ct = default)
    {
        var bounds = TodayBounds(_clock.UtcNow);
        var accessible = _db.NotebookItems
            .AsNoTracking()
            .Where(item =>
                item.DeletedAtUtc == null &&
                (item.OwnerId == ownerId || item.Collaborators.Any(collaborator => collaborator.UserId == ownerId)));
        var owned = accessible.Where(item => item.OwnerId == ownerId);
        var active = accessible.Where(item => item.Status == NotebookItemStatus.Active);
        return new Dictionary<string, int>
        {
            ["home"] = await active.CountAsync(ct),
            ["today"] = await active.CountAsync(item => item.ReminderAtUtc != null && item.ReminderAtUtc >= bounds.StartUtc && item.ReminderAtUtc < bounds.EndUtc, ct),
            ["overdue"] = await active.CountAsync(item => item.ReminderAtUtc != null && item.ReminderAtUtc < bounds.StartUtc, ct),
            ["reminders"] = await ReminderItems(active).CountAsync(ct),
            ["shared"] = await _db.NotebookItemCollaborators.AsNoTracking().CountAsync(collaborator => collaborator.UserId == ownerId && collaborator.NotebookItem.DeletedAtUtc == null && collaborator.NotebookItem.Status == NotebookItemStatus.Active, ct),
            ["labels"] = await _db.NotebookTags.AsNoTracking().CountAsync(tag => tag.OwnerId == ownerId, ct),
            ["archive"] = await owned.CountAsync(item => item.Status == NotebookItemStatus.Archived, ct),
            ["completed"] = await owned.CountAsync(item => item.Status == NotebookItemStatus.Completed, ct),
            ["trash"] = await _db.NotebookItems.AsNoTracking().CountAsync(item => item.OwnerId == ownerId && item.DeletedAtUtc != null, ct),
            ["pinned"] = await active.CountAsync(item => item.OwnerId == ownerId && item.IsPinned, ct),
            ["others"] = await active.CountAsync(item => item.OwnerId != ownerId || !item.IsPinned, ct)
        };
    }

    public async Task<NotebookItemDetailVm?> GetDetailAsync(string ownerId, Guid id, CancellationToken ct = default)
    {
        return await LoadSelectedAsync(ownerId, id, TodayBounds(_clock.UtcNow), ct);
    }

    // SECTION: Mutations
    public Task<Guid> QuickCaptureAsync(
        string ownerId,
        string input,
        NotebookItemType? forcedType = null,
        CancellationToken ct = default)
    {
        var parsed = NotebookQuickCaptureParser.Parse(input, _clock.UtcNow, forcedType);
        var tags = parsed.Tags.ToList();
        if (parsed.Type == NotebookItemType.Idea && !tags.Any(tag => string.Equals(tag, "Idea", StringComparison.OrdinalIgnoreCase)))
        {
            tags.Add("Idea");
        }
        else if (parsed.Type == NotebookItemType.Draft && !tags.Any(tag => string.Equals(tag, "Draft", StringComparison.OrdinalIgnoreCase)))
        {
            tags.Add("Draft");
        }

        return CreateIdAsync(ownerId, new NotebookCreateInput
        {
            Title = parsed.Title,
            Type = parsed.Type,
            Priority = parsed.Priority,
            ReminderAtUtc = parsed.ReminderAtUtc,
            Tags = tags,
            ColorKey = parsed.Type == NotebookItemType.Sticky ? "blue" : null
        }, ct);
    }

    public async Task<NotebookItemDetailVm> CreateAsync(string ownerId, NotebookCreateInput input, CancellationToken ct = default)
    {
        if (input.ClientRequestId is Guid clientRequestId)
        {
            var existing = await FindByClientRequestIdAsync(ownerId, clientRequestId, ct);

            if (existing is not null)
            {
                return await ApplyRetriedCreateAsync(ownerId, existing, input, ct);
            }
        }

        var now = _clock.UtcNow;
        if (!NotebookRules.IsSupportedCreateType(input.Type))
        {
            throw new NotebookValidationException("Invalid notebook type.");
        }

        NotebookRules.ValidatePriority(input.Priority);
        NotebookRules.ValidateReminder(input.ReminderAtUtc, now, required: input.Type == NotebookItemType.Reminder);
        ValidateBody(input.BodyMarkdown);

        var initialSortOrder = await GetTopSortOrderAsync(ownerId, input.IsPinned, ct);
        var item = new NotebookItem
        {
            OwnerId = ownerId,
            Title = CleanTitle(input.Title),
            BodyMarkdown = input.BodyMarkdown,
            Type = NotebookRules.NormalizeContentType(input.Type),
            Priority = input.Priority,
            ReminderAtUtc = input.ReminderAtUtc,
            IsPinned = input.IsPinned,
            IsFavorite = false,
            ColorKey = NotebookRules.CleanColour(input.ColorKey),
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            Version = Guid.NewGuid(),
            ClientRequestId = input.ClientRequestId,
            SortOrder = initialSortOrder
        };

        ApplyChecklist(item, CreateRows(input), now);
        _db.NotebookItems.Add(item);
        if (item.OwnerId == ownerId)
        {
            await SyncTags(item, ownerId, input.Tags, ct);
        }
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsClientRequestIdConflict(ex) && input.ClientRequestId is Guid duplicateRequestId)
        {
            var duplicate = await FindByClientRequestIdAsync(ownerId, duplicateRequestId, ct);
            if (duplicate is not null)
            {
                return MapDetail(duplicate);
            }

            throw;
        }

        await TryWriteAuditAsync("Notebook.Create", ownerId, item.Id, ct);
        return MapDetail(item, ownerId);
    }


    // The note was saved but the answer never reached the browser, so the same request came again.
    // The person may have written more in between. Repeats can also arrive late and out of order, so
    // a repeat only ever adds (words, ticks, labels, a reminder, a colour) and takes nothing away.
    private async Task<NotebookItemDetailVm> ApplyRetriedCreateAsync(string ownerId, NotebookItem existing, NotebookCreateInput input, CancellationToken ct)
    {
        // A label renamed or deleted meanwhile must not come back under its old name: the note keeps
        // the labels it has now, and only labels that still exist are added.
        var requestedKeys = ValidateLabelNames(input.Tags).Select(NormalizeTag).ToArray();
        var currentLabels = existing.Tags.Where(tag => tag.NotebookTag is not null).Select(tag => tag.NotebookTag!.Name).ToArray();
        var addedLabels = await _db.NotebookTags.AsNoTracking()
            .Where(tag => tag.OwnerId == ownerId && requestedKeys.Contains(tag.NormalizedName))
            .Select(tag => tag.Name)
            .ToListAsync(ct);
        var labels = currentLabels.Union(addedLabels, StringComparer.OrdinalIgnoreCase).ToArray();

        // Something else was written in the same box since. The saved text is nowhere else, so it
        // stays, and the new text becomes a note of its own. Its id comes from the content: repeating
        // this request finds that note instead of making another.
        var saved = new RetryText(existing.Title, existing.BodyMarkdown, NumberRows(existing.ChecklistItems.OrderBy(row => row.SortOrder), row => row.Text).Keys);
        var sent = new RetryText(CleanTitle(input.Title), input.BodyMarkdown, NumberRows(CreateRowsInOrder(input), row => row.Text.Trim()).Keys);
        var hasNewWords = !saved.Contains(sent);

        // Once the note has been changed in the ordinary way, a late retry must not overwrite it.
        // Words it does not hold are kept too, in a note of their own.
        var changedSince = existing.UpdatedAtUtc != existing.CreatedAtUtc;
        if (changedSince && !hasNewWords)
        {
            return MapDetail(existing, ownerId);
        }

        if (hasNewWords && (changedSince || !sent.Contains(saved)))
        {
            return await CreateAsync(ownerId, new NotebookCreateInput
            {
                ClientRequestId = DeriveRequestId(input),
                Title = input.Title,
                BodyMarkdown = input.BodyMarkdown,
                Type = input.Type,
                Priority = input.Priority,
                ReminderAtUtc = input.ReminderAtUtc,
                IsPinned = input.IsPinned,
                IsFavorite = input.IsFavorite,
                ColorKey = input.ColorKey,
                Tags = input.Tags,
                ChecklistItems = input.ChecklistItems,
                ChecklistRows = input.ChecklistRows
            }, ct);
        }

        var item = await LoadOwnedForUpdate(ownerId, existing.Id, existing.Version, ct);
        var now = _clock.UtcNow;
        var requestedRows = CreateRowsInOrder(input);
        var doneRows = NumberRows(item.ChecklistItems.OrderBy(row => row.SortOrder), row => row.Text).Where(row => row.Value.IsDone).Select(row => row.Key)
            .Concat(NumberRows(requestedRows, row => row.Text.Trim()).Where(row => row.Value.IsDone).Select(row => row.Key))
            .ToHashSet();
        var changed = hasNewWords;

        if (hasNewWords)
        {
            ValidateBody(input.BodyMarkdown);
            item.Title = CleanTitle(input.Title);
            item.BodyMarkdown = input.BodyMarkdown;
            item.ChecklistItems.Clear();
            ApplyChecklist(item, requestedRows, now);
        }

        foreach (var (key, row) in NumberRows(item.ChecklistItems.OrderBy(row => row.SortOrder), row => row.Text))
        {
            if (row.IsDone || !doneRows.Contains(key)) continue;
            row.IsDone = true;
            row.CompletedAtUtc = now;
            changed = true;
        }

        if (item.Type != NotebookItemType.Checklist && input.Type == NotebookItemType.Checklist)
        {
            item.Type = NotebookItemType.Checklist;
            changed = true;
        }

        if (item.Priority == NotebookPriority.Normal && input.Priority != NotebookPriority.Normal)
        {
            NotebookRules.ValidatePriority(input.Priority);
            item.Priority = input.Priority;
            changed = true;
        }

        if (item.ReminderAtUtc is null && input.ReminderAtUtc is not null)
        {
            NotebookRules.ValidateReminder(input.ReminderAtUtc, now, required: true);
            item.ReminderAtUtc = input.ReminderAtUtc;
            changed = true;
        }

        var noColour = NotebookRules.CleanColour(null);
        if ((item.ColorKey ?? noColour) == noColour && NotebookRules.CleanColour(input.ColorKey) != noColour)
        {
            item.ColorKey = NotebookRules.CleanColour(input.ColorKey);
            changed = true;
        }

        if (!item.IsPinned && input.IsPinned)
        {
            item.SortOrder = await GetTopSortOrderAsync(ownerId, true, ct, item.Id);
            item.IsPinned = true;
            changed = true;
        }

        if (labels.Length != currentLabels.Length)
        {
            await SyncTags(item, ownerId, labels, ct);
            changed = true;
        }

        if (!changed)
        {
            return MapDetail(existing, ownerId);
        }

        // Still the same creation, so a further retry can bring still later text.
        item.CreatedAtUtc = now;
        Touch(item, now);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, item.Id, existing.Version, ex, ct);
        }

        await TryWriteAuditAsync("Notebook.Create", ownerId, item.Id, ct);
        return MapDetail(item, ownerId);
    }

    private static IReadOnlyList<NotebookChecklistEditRow> CreateRows(NotebookCreateInput input) =>
        input.ChecklistRows.Any()
            ? input.ChecklistRows
            : input.ChecklistItems.Select((text, index) => new NotebookChecklistEditRow { Text = text, SortOrder = index }).ToArray();

    private static IReadOnlyList<NotebookChecklistEditRow> CreateRowsInOrder(NotebookCreateInput input) =>
        CreateRows(input).Where(row => !string.IsNullOrWhiteSpace(row.Text)).OrderBy(row => row.SortOrder).ToArray();

    // Two rows may hold the same text; the first "Call" and the second "Call" are different rows.
    private static Dictionary<(string Text, int Number), T> NumberRows<T>(IEnumerable<T> rows, Func<T, string> text) =>
        rows.GroupBy(text)
            .SelectMany(group => group.Select((row, index) => (Key: (group.Key, index), Row: row)))
            .ToDictionary(row => row.Key, row => row.Row);

    // The words of a note, to tell a longer or earlier version of it from another note.
    private sealed record RetryText(string Title, string? Body, IReadOnlyCollection<(string Text, int Number)> Rows)
    {
        public bool Contains(RetryText other) =>
            (other.Title == CleanTitle(string.Empty) || Title.Contains(other.Title, StringComparison.Ordinal))
            && (Body ?? string.Empty).Contains((other.Body ?? string.Empty).Trim(), StringComparison.Ordinal)
            && other.Rows.All(Rows.Contains);
    }

    private static Guid DeriveRequestId(NotebookCreateInput input)
    {
        var content = JsonSerializer.Serialize(new { input.ClientRequestId, input.Title, input.BodyMarkdown, input.Type, Rows = CreateRows(input).Select(row => row.Text) });
        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(content)).AsSpan(0, 16));
    }

    public Task<NotebookItemDetailVm> CreateAsync(string ownerId, NotebookEditInput input, CancellationToken ct = default)
    {
        // SECTION: Legacy form adapter keeps old Razor handlers on the create-only contract.
        return CreateAsync(ownerId, new NotebookCreateInput
        {
            ClientRequestId = input.ClientRequestId,
            Title = input.Title,
            BodyMarkdown = input.BodyMarkdown,
            Type = input.Type,
            Priority = input.Priority,
            ReminderAtUtc = input.ReminderAtUtc,
            ColorKey = input.ColorKey,
            IsPinned = input.IsPinned,
            IsFavorite = input.IsFavorite,
            Tags = input.Tags,
            ChecklistItems = input.ChecklistItems,
            ChecklistRows = input.ChecklistRows
        }, ct);
    }

    private async Task<Guid> CreateIdAsync(string ownerId, NotebookCreateInput input, CancellationToken ct = default)
    {
        var created = await CreateAsync(ownerId, input, ct);
        return created.Id;
    }

    public async Task<NotebookItemDetailVm> UpdateAsync(string ownerId, Guid id, NotebookUpdateInput input, Guid expectedVersion, CancellationToken ct = default)
    {
        var item = await LoadOwnedForUpdate(ownerId, id, expectedVersion, ct);
        item.Title = CleanTitle(input.Title);
        ValidateBody(input.BodyMarkdown);
        item.BodyMarkdown = input.BodyMarkdown;
        if (input.Priority.HasValue) NotebookRules.ValidatePriority(input.Priority.Value);
        item.Priority = input.Priority ?? item.Priority;
        if (input.ReminderAtUtc.HasValue) NotebookRules.ValidateReminder(input.ReminderAtUtc, _clock.UtcNow);
        item.ReminderAtUtc = input.ReminderAtUtc;
        item.ColorKey = NotebookRules.CleanColour(input.ColorKey);
        Touch(item, _clock.UtcNow);

        SyncChecklistItems(item, input.ChecklistRows.Any() ? input.ChecklistRows : input.ChecklistItems.Select((text, index) => new NotebookChecklistEditRow { Text = text, SortOrder = index }).ToArray(), item.UpdatedAtUtc);
        await SyncTags(item, ownerId, input.Tags, ct);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct);
        }

        await TryWriteAuditAsync("Notebook.Update", ownerId, item.Id, ct);
        return MapDetail(item, ownerId);
    }


    public async Task<NotebookItemDetailVm> UpdateContentAsync(string ownerId, Guid id, string? title, string? body, Guid expectedVersion, CancellationToken ct = default)
    {
        // SECTION: Content autosave updates text only and preserves notebook metadata.
        var item = await LoadAccessibleForUpdate(ownerId, id, expectedVersion, NotebookAccessLevel.Editor, ct);
        item.Title = CleanTitle(title ?? string.Empty);
        ValidateBody(body);
        item.BodyMarkdown = body;
        Touch(item, _clock.UtcNow);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct);
        }

        await TryWriteAuditAsync("Notebook.UpdateContent", ownerId, item.Id, ct);
        return MapDetail(item, ownerId);
    }


    public async Task<NotebookItemDetailVm> UpdateChecklistAsync(string ownerId, Guid itemId, string? title, string? body, IReadOnlyList<NotebookChecklistEditRow> checklistRows, Guid expectedVersion, CancellationToken ct = default)
    {
        // SECTION: Checklist autosave updates editable checklist content only and preserves metadata.
        var item = await LoadAccessibleForUpdate(ownerId, itemId, expectedVersion, NotebookAccessLevel.Editor, ct);
        if (item.Type != NotebookItemType.Checklist)
        {
            throw new NotebookValidationException("The selected notebook item is not a checklist.");
        }

        // Validate the complete checklist request before mutating the tracked item.
        // This prevents failed validation from changing title, body, Version or row state.
        ValidateChecklistRows(item, checklistRows);

        item.Title = CleanTitle(title ?? string.Empty);
        ValidateBody(body);
        item.BodyMarkdown = body;
        Touch(item, _clock.UtcNow);
        var createdRowClientKeys = SyncChecklistItems(item, checklistRows, item.UpdatedAtUtc);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, itemId, expectedVersion, ex, ct);
        }

        await TryWriteAuditAsync("Notebook.UpdateChecklist", ownerId, item.Id, ct);
        var detail = MapDetail(item, ownerId);
        HydrateResponseClientKeys(detail, createdRowClientKeys);
        return detail;
    }


    public Task<NotebookItemDetailVm> UpdateAsync(string ownerId, Guid id, NotebookEditInput input, Guid expectedVersion, CancellationToken ct = default)
    {
        // SECTION: Legacy form adapter intentionally drops pin/favourite state for generic updates.
        return UpdateAsync(ownerId, id, new NotebookUpdateInput
        {
            Title = input.Title,
            BodyMarkdown = input.BodyMarkdown,
            Priority = input.Priority,
            ReminderAtUtc = input.ReminderAtUtc,
            ColorKey = input.ColorKey,
            Tags = input.Tags,
            ChecklistItems = input.ChecklistItems,
            ChecklistRows = input.ChecklistRows
        }, expectedVersion, ct);
    }

    public async Task<NotebookItemDetailVm> ArchiveAsync(string ownerId, Guid id, Guid expectedVersion, CancellationToken ct = default)
    {
        var item = await LoadOwnedForUpdate(ownerId, id, expectedVersion, ct);
        try
        {
            await ArchiveLoadedAsync(item, ownerId, ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct);
        }
        return MapDetail(item, ownerId);
    }

    public async Task<NotebookItemDetailVm> RestoreAsync(string ownerId, Guid id, Guid expectedVersion, CancellationToken ct = default)
    {
        var item = await LoadOwnedForUpdate(ownerId, id, expectedVersion, ct);
        try
        {
            await RestoreLoadedAsync(item, ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct);
        }
        await TryWriteAuditAsync("Notebook.Restore", ownerId, item.Id, ct);
        return MapDetail(item, ownerId);
    }

    public async Task<NotebookItemDetailVm> ReopenAsync(string ownerId, Guid id, Guid expectedVersion, CancellationToken ct = default)
    {
        var item = await LoadOwnedForUpdate(ownerId, id, expectedVersion, ct);
        try
        {
            await ReopenLoadedAsync(item, ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct);
        }
        await TryWriteAuditAsync("Notebook.Reopen", ownerId, item.Id, ct);
        return MapDetail(item, ownerId);
    }

    public Task<NotebookItemDetailVm> DeleteAsync(string ownerId, Guid id, Guid expectedVersion, CancellationToken ct = default)
        => MoveToTrashAsync(ownerId, id, expectedVersion, ct);

    public async Task<NotebookItemDetailVm> MoveToTrashAsync(string ownerId, Guid id, Guid expectedVersion, CancellationToken ct = default)
    {
        var item = await LoadOwnedForUpdate(ownerId, id, expectedVersion, ct);
        try
        {
            await MoveToTrashLoadedAsync(item, ownerId, ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct);
        }
        return MapDetail(item, ownerId);
    }

    public async Task<NotebookItemDetailVm> RestoreFromTrashAsync(string ownerId, Guid id, Guid expectedVersion, CancellationToken ct = default)
    {
        var item = await LoadOwnedTrashForUpdate(ownerId, id, expectedVersion, ct);
        item.DeletedAtUtc = null;
        Touch(item, _clock.UtcNow);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct);
        }
        await TryWriteAuditAsync("Notebook.RestoreFromTrash", ownerId, item.Id, ct);
        return MapDetail(item, ownerId);
    }

    public async Task DeletePermanentlyAsync(string ownerId, Guid id, Guid expectedVersion, CancellationToken ct = default)
    {
        var item = await LoadOwnedTrashForUpdate(ownerId, id, expectedVersion, ct);
        _db.NotebookItems.Remove(item);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct);
        }

        await TryWriteAuditAsync("Notebook.DeletePermanently", ownerId, id, ct);
    }

    public async Task<int> EmptyTrashAsync(string ownerId, CancellationToken ct = default)
    {
        var items = await _db.NotebookItems.Where(item => item.OwnerId == ownerId && item.DeletedAtUtc != null).ToListAsync(ct);
        if (items.Count == 0) return 0;
        _db.NotebookItems.RemoveRange(items);
        await _db.SaveChangesAsync(ct);
        try { await _audit.LogAsync("Notebook.EmptyTrash", userId: ownerId, data: new Dictionary<string, string?> { ["Count"] = items.Count.ToString() }); }
        catch (Exception ex) { _logger.LogError(ex, "Notebook trash was emptied for owner {OwnerId}, but audit logging failed.", ownerId); }
        return items.Count;
    }

    public async Task<int> PurgeExpiredTrashAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default)
    {
        var expired = await _db.NotebookItems.Where(item => item.DeletedAtUtc != null && item.DeletedAtUtc < cutoffUtc).ToListAsync(ct);
        if (expired.Count == 0) return 0;
        _db.NotebookItems.RemoveRange(expired);
        await _db.SaveChangesAsync(ct);
        return expired.Count;
    }

    public async Task<NotebookItemDetailVm> SetPinnedAsync(string ownerId, Guid id, bool isPinned, Guid expectedVersion, CancellationToken ct = default)
    {
        var item = await LoadOwnedForUpdate(ownerId, id, expectedVersion, ct);
        if (item.IsPinned == isPinned)
        {
            return MapDetail(item, ownerId);
        }

        // Determine the target position before mutating the tracked entity. This avoids
        // leaking a partial pin-state change into the defensive sort-order recovery path.
        var targetSortOrder = await GetTopSortOrderAsync(ownerId, isPinned, ct, item.Id);
        item.IsPinned = isPinned;
        item.SortOrder = targetSortOrder;
        Touch(item, _clock.UtcNow);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct);
        }

        await TryWriteAuditAsync(isPinned ? "Notebook.Pinned" : "Notebook.Unpinned", ownerId, item.Id, ct);
        return MapDetail(item, ownerId);
    }

    public async Task<NotebookItemDetailVm> SetReminderAsync(
        string ownerId,
        Guid id,
        DateTimeOffset? reminderAtUtc,
        NotebookPriority priority,
        Guid expectedVersion,
        CancellationToken ct = default)
    {
        var item = await LoadOwnedForUpdate(ownerId, id, expectedVersion, ct);
        NotebookRules.ValidatePriority(priority);
        if (reminderAtUtc.HasValue)
        {
            NotebookRules.ValidateReminder(reminderAtUtc, _clock.UtcNow);
        }

        var previousReminder = item.ReminderAtUtc;
        var previousPriority = item.Priority;
        if (previousReminder == reminderAtUtc && previousPriority == priority)
        {
            return MapDetail(item, ownerId);
        }

        item.ReminderAtUtc = reminderAtUtc;
        item.Priority = priority;
        Touch(item, _clock.UtcNow);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct);
        }

        var auditAction = previousReminder switch
        {
            null when reminderAtUtc.HasValue => "Notebook.ReminderSet",
            not null when reminderAtUtc is null => "Notebook.ReminderRemoved",
            _ => "Notebook.ReminderChanged"
        };

        await TryWriteAuditAsync(auditAction, ownerId, item.Id, ct, new Dictionary<string, string?>
        {
            ["PreviousReminderAtUtc"] = previousReminder?.ToString("O"),
            ["ReminderAtUtc"] = reminderAtUtc?.ToString("O"),
            ["PreviousPriority"] = previousPriority.ToString(),
            ["Priority"] = priority.ToString()
        });

        return MapDetail(item, ownerId);
    }

    public Task ReorderAsync(
        string ownerId,
        NotebookBoardSection section,
        IReadOnlyList<NotebookOrderItem> items,
        CancellationToken ct = default) =>
        ReorderAsync(ownerId, section, items, isRetry: false, ct);

    private async Task ReorderAsync(
        string ownerId,
        NotebookBoardSection section,
        IReadOnlyList<NotebookOrderItem> items,
        bool isRetry,
        CancellationToken ct)
    {
        var duplicateIds = items.GroupBy(item => item.Id).FirstOrDefault(group => group.Count() > 1);
        if (duplicateIds is not null)
        {
            throw new NotebookValidationException("A notebook item was submitted more than once.");
        }

        var isPinned = section == NotebookBoardSection.Pinned;
        var databaseItems = await _db.NotebookItems
            .Where(item =>
                item.OwnerId == ownerId &&
                item.DeletedAtUtc == null &&
                item.Status == NotebookItemStatus.Active &&
                item.IsPinned == isPinned)
            .OrderBy(item => item.SortOrder)
            .ThenByDescending(item => item.UpdatedAtUtc)
            .ToListAsync(ct);

        // The page may show only part of the section: a search, a filter, or a note added in another
        // tab. The cards it shows trade places among themselves; every other card stays where it is.
        // Versions are not compared: the order is not part of a note's content, and a colleague's
        // edit must not stop the owner from arranging the board.
        var byId = databaseItems.ToDictionary(item => item.Id);
        if (items.Any(item => !byId.ContainsKey(item.Id)))
        {
            throw new NotebookValidationException("The notebook board changed before the new order could be saved. Reload the page and try again.");
        }

        var shownIds = items.Select(item => item.Id).ToHashSet();
        var nextShown = 0;
        for (var index = 0; index < databaseItems.Count; index++)
        {
            var item = shownIds.Contains(databaseItems[index].Id) ? byId[items[nextShown++].Id] : databaseItems[index];
            item.SortOrder = checked(index * NotebookLimits.SortOrderStep);
        }

        try
        {
            // SaveChanges is transactional. Order is board metadata, so Version and UpdatedAtUtc remain unchanged.
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException) when (!isRetry)
        {
            // Somebody saved one of these notes in the same moment: read them again and arrange.
            _db.ChangeTracker.Clear();
            await ReorderAsync(ownerId, section, items, isRetry: true, ct);
            return;
        }
        catch (DbUpdateConcurrencyException ex)
        {
            var first = items.FirstOrDefault();
            if (first is null) throw;
            throw await CreateConcurrencyExceptionAsync(ownerId, first.Id, first.Version, ex, ct);
        }

        await TryWriteAuditAsync("Notebook.Reorder", ownerId, Guid.Empty, ct, new Dictionary<string, string?> { ["Section"] = section.ToString(), ["ItemCount"] = items.Count.ToString() });
    }

    public async Task<NotebookItemDetailVm> SetColourAsync(string ownerId, Guid id, string? colorKey, Guid expectedVersion, CancellationToken ct = default)
    {
        // SECTION: Dedicated colour mutation preserves all non-colour notebook metadata.
        var item = await LoadOwnedForUpdate(ownerId, id, expectedVersion, ct);
        item.ColorKey = NotebookRules.CleanColour(colorKey);
        Touch(item, _clock.UtcNow);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct);
        }

        await TryWriteAuditAsync("Notebook.SetColour", ownerId, item.Id, ct);
        return MapDetail(item, ownerId);
    }

    public async Task<NotebookItemDetailVm> SetLabelsAsync(string ownerId, Guid id, IReadOnlyList<string> labels, Guid expectedVersion, CancellationToken ct = default)
    {
        var item = await LoadOwnedForUpdate(ownerId, id, expectedVersion, ct);
        var cleanLabels = ValidateLabelNames(labels);
        await SyncTags(item, ownerId, cleanLabels, ct);
        Touch(item, _clock.UtcNow);
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException ex) { throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct); }
        await TryWriteAuditAsync("Notebook.SetLabels", ownerId, item.Id, ct);
        return MapDetail(item, ownerId);
    }

    public Task<IReadOnlyList<NotebookTagVm>> GetLabelsAsync(string ownerId, CancellationToken ct = default)
        => BuildAllTags(ownerId, ct);

    public async Task<NotebookTagVm> CreateLabelAsync(string ownerId, string name, CancellationToken ct = default)
    {
        var cleanName = ValidateLabelName(name);
        var normalized = NormalizeTag(cleanName);
        var existing = await _db.NotebookTags.AsNoTracking()
            .FirstOrDefaultAsync(x => x.OwnerId == ownerId && x.NormalizedName == normalized, ct);

        if (existing is not null)
        {
            var labels = await BuildAllTags(ownerId, ct);
            return labels.First(label => label.Id == existing.Id);
        }

        var tag = new NotebookTag
        {
            OwnerId = ownerId,
            Name = cleanName,
            NormalizedName = normalized
        };

        _db.NotebookTags.Add(tag);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear();
            var concurrent = await _db.NotebookTags.AsNoTracking()
                .FirstOrDefaultAsync(x => x.OwnerId == ownerId && x.NormalizedName == normalized, ct);
            if (concurrent is null) throw;
            var labels = await BuildAllTags(ownerId, ct);
            return labels.First(label => label.Id == concurrent.Id);
        }

        await TryWriteAuditAsync("Notebook.LabelCreated", ownerId, Guid.Empty, ct, new Dictionary<string, string?>
        {
            ["LabelId"] = tag.Id.ToString(),
            ["LabelName"] = tag.Name
        });

        return new NotebookTagVm
        {
            Id = tag.Id,
            Name = tag.Name,
            Count = 0
        };
    }


    public async Task<(IReadOnlyList<NotebookTagVm> Labels, IReadOnlyList<Guid> AffectedItemIds)> RenameLabelAsync(string ownerId, int labelId, string name, CancellationToken ct = default)
    {
        var cleanName = ValidateLabelName(name);
        var tag = await _db.NotebookTags
            .Include(x => x.Items)
            .Include(x => x.SystemItems)
            .FirstOrDefaultAsync(x => x.Id == labelId && x.OwnerId == ownerId, ct)
            ?? throw new KeyNotFoundException("The label could not be found.");
        var affected = tag.Items.Select(x => x.NotebookItemId).Distinct().ToArray();
        var normalized = NormalizeTag(cleanName);
        var target = await _db.NotebookTags
            .Include(x => x.Items)
            .Include(x => x.SystemItems)
            .FirstOrDefaultAsync(x => x.OwnerId == ownerId && x.NormalizedName == normalized && x.Id != labelId, ct);
        if (target is not null)
        {
            var existing = target.Items.Select(x => x.NotebookItemId).ToHashSet();
            foreach (var join in tag.Items.ToList())
            {
                if (!existing.Contains(join.NotebookItemId))
                {
                    target.Items.Add(new NotebookItemTag { NotebookItemId = join.NotebookItemId, NotebookTagId = target.Id });
                }
            }

            var existingSystem = target.SystemItems.Select(x => x.PreferenceId).ToHashSet();
            foreach (var join in tag.SystemItems.ToList())
            {
                if (!existingSystem.Contains(join.PreferenceId))
                {
                    target.SystemItems.Add(new NotebookSystemItemTag { PreferenceId = join.PreferenceId, NotebookTagId = target.Id });
                }
            }

            _db.NotebookTags.Remove(tag);
        }
        else { tag.Name = cleanName; tag.NormalizedName = normalized; }
        await _db.SaveChangesAsync(ct);
        return (await BuildAllTags(ownerId, ct), affected);
    }

    public async Task<(IReadOnlyList<NotebookTagVm> Labels, IReadOnlyList<Guid> AffectedItemIds)> DeleteLabelAsync(string ownerId, int labelId, CancellationToken ct = default)
    {
        var tag = await _db.NotebookTags
            .Include(x => x.Items)
            .Include(x => x.SystemItems)
            .FirstOrDefaultAsync(x => x.Id == labelId && x.OwnerId == ownerId, ct)
            ?? throw new KeyNotFoundException("The label could not be found.");
        var affected = tag.Items.Select(x => x.NotebookItemId).Distinct().ToArray();
        _db.NotebookTags.Remove(tag);
        await _db.SaveChangesAsync(ct);
        return (await BuildAllTags(ownerId, ct), affected);
    }

    public async Task<NotebookItemDetailVm> CompleteAsync(string ownerId, Guid id, bool isComplete, Guid expectedVersion, CancellationToken ct = default)
    {
        var item = await LoadOwnedForUpdate(ownerId, id, expectedVersion, ct);
        try
        {
            await CompleteLoadedAsync(item, isComplete, ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct);
        }
        await TryWriteAuditAsync(isComplete ? "Notebook.Complete" : "Notebook.Reopen", ownerId, item.Id, ct);
        return MapDetail(item, ownerId);
    }

    public async Task<NotebookItemDetailVm> ConvertTypeAsync(string ownerId, Guid id, NotebookItemType newType, Guid expectedVersion, NotebookConversionContent? restore = null, CancellationToken ct = default)
    {
        if (newType is not NotebookItemType.Note and not NotebookItemType.Checklist)
        {
            throw new NotebookValidationException("Notebook content can only be a note or checklist.");
        }

        var item = await LoadOwnedForUpdate(ownerId, id, expectedVersion, ct);
        if (NotebookRules.NormalizeContentType(item.Type) == newType)
        {
            return MapDetail(item, ownerId);
        }

        var now = _clock.UtcNow;
        await using var tx = await _db.Database.BeginTransactionAsync(ct);

        if (restore is not null)
        {
            // Undo of a conversion: put back the text, the rows and the ticks exactly as they were.
            ValidateBody(restore.Body);
            var rows = restore.ChecklistRows
                .Select((row, index) => new NotebookChecklistEditRow { Text = row.Text, IsDone = row.IsDone, SortOrder = index })
                .ToArray();
            if (newType == NotebookItemType.Note && rows.Length > 0)
            {
                throw new NotebookValidationException("A note without checkboxes cannot have checklist rows.");
            }

            item.ChecklistItems.Clear();
            ApplyChecklist(item, rows, now);
            item.BodyMarkdown = restore.Body;
        }
        else if (newType == NotebookItemType.Checklist)
        {
            var lines = (item.BodyMarkdown ?? string.Empty)
                .Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .ToArray();

            // Checked here so the note is not turned into a list that can no longer be saved.
            if (lines.Length > NotebookLimits.MaxChecklistRows)
            {
                throw new NotebookValidationException($"This note has {lines.Length:N0} lines. A checklist can have at most {NotebookLimits.MaxChecklistRows} items.");
            }

            if (lines.Any(line => line.Length > NotebookLimits.ChecklistTextMaxLength))
            {
                throw new NotebookValidationException($"A line in this note is longer than {NotebookLimits.ChecklistTextMaxLength} characters, the most a checklist item can hold. Break it into shorter lines first.");
            }

            item.ChecklistItems.Clear();
            var sortOrder = 0;
            foreach (var line in lines)
            {
                item.ChecklistItems.Add(new NotebookChecklistItem
                {
                    NotebookItemId = item.Id,
                    Text = ValidateChecklistText(line),
                    SortOrder = sortOrder++,
                    CreatedAtUtc = now
                });
            }

            item.BodyMarkdown = null;
        }
        else if (item.Type == NotebookItemType.Checklist && newType != NotebookItemType.Checklist)
        {
            var rowText = string.Join(Environment.NewLine, item.ChecklistItems
                .OrderBy(row => row.SortOrder)
                .Select(row => row.Text.Trim())
                .Where(text => text.Length > 0));
            // Text written above the checklist stays above the lines that were its rows.
            var parts = new[] { item.BodyMarkdown?.TrimEnd(), rowText }.Where(part => !string.IsNullOrWhiteSpace(part));
            var body = string.Join(Environment.NewLine + Environment.NewLine, parts);
            if (body.Length > NotebookLimits.BodyMaxLength)
            {
                throw new NotebookValidationException($"This checklist is too long to turn into plain text. A note can hold {NotebookLimits.BodyMaxLength:N0} characters.");
            }

            item.BodyMarkdown = body;
            item.ChecklistItems.Clear();
        }

        item.Type = NotebookRules.NormalizeContentType(newType);
        item.ColorKey = NotebookRules.CleanColour(item.ColorKey);
        Touch(item, now);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, id, expectedVersion, ex, ct);
        }
        await tx.CommitAsync(ct);
        await TryWriteAuditAsync("Notebook.TypeConverted", ownerId, item.Id, ct, new Dictionary<string, string?>
        {
            ["Type"] = item.Type.ToString()
        });
        return MapDetail(item, ownerId);
    }

    public async Task<NotebookItemDetailVm> DuplicateAsync(string ownerId, Guid id, CancellationToken ct = default)
    {
        var source = await LoadAccessible(ownerId, id, NotebookAccessLevel.Viewer, ct);
        var now = _clock.UtcNow;
        var copy = new NotebookItem
        {
            OwnerId = ownerId,
            Title = CleanTitle($"{source.Title} copy"),
            BodyMarkdown = source.BodyMarkdown,
            Type = NotebookRules.NormalizeContentType(source.Type),
            Priority = source.Priority,
            ReminderAtUtc = null,
            IsPinned = false,
            IsFavorite = false,
            ColorKey = NotebookRules.CleanColour(source.ColorKey),
            SortOrder = await GetTopSortOrderAsync(ownerId, isPinned: false, ct),
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            Version = Guid.NewGuid()
        };

        foreach (var row in source.ChecklistItems.OrderBy(row => row.SortOrder))
        {
            copy.ChecklistItems.Add(new NotebookChecklistItem
            {
                Text = row.Text,
                IsDone = row.IsDone,
                SortOrder = row.SortOrder,
                CreatedAtUtc = now,
                CompletedAtUtc = row.IsDone ? now : null
            });
        }

        if (source.OwnerId == ownerId)
        {
            foreach (var tag in source.Tags.Where(tag => tag.NotebookTag is not null))
            {
                copy.Tags.Add(new NotebookItemTag { NotebookItem = copy, NotebookTag = tag.NotebookTag });
            }
        }

        _db.NotebookItems.Add(copy);
        await _db.SaveChangesAsync(ct);
        await TryWriteAuditAsync("Notebook.Duplicate", ownerId, copy.Id, ct, new Dictionary<string, string?> { ["SourceNotebookItemId"] = source.Id.ToString() });
        return MapDetail(copy, ownerId);
    }

    public async Task<NotebookItemDetailVm> ToggleChecklistItemAsync(string ownerId, Guid itemId, int checklistItemId, bool isDone, Guid expectedVersion, CancellationToken ct = default)
    {
        var item = await LoadAccessibleForUpdate(ownerId, itemId, expectedVersion, NotebookAccessLevel.Editor, ct);
        var checklistItem = item.ChecklistItems.FirstOrDefault(row => row.Id == checklistItemId) ?? throw new KeyNotFoundException();
        checklistItem.IsDone = isDone;
        var now = _clock.UtcNow;
        checklistItem.CompletedAtUtc = isDone ? now : null;
        Touch(item, now);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw await CreateConcurrencyExceptionAsync(ownerId, itemId, expectedVersion, ex, ct);
        }
        await TryWriteAuditAsync(isDone ? "Notebook.ChecklistItemCompleted" : "Notebook.ChecklistItemReopened", ownerId, item.Id, ct, new Dictionary<string, string?>
        {
            ["ChecklistItemId"] = checklistItemId.ToString()
        });
        return MapDetail(item, ownerId);
    }

    public async Task<IReadOnlyList<NotebookCollaboratorVm>> GetCollaboratorsAsync(string userId, Guid itemId, CancellationToken ct = default)
    {
        var item = await LoadAccessible(userId, itemId, NotebookAccessLevel.Viewer, ct);
        return BuildCollaborators(item);
    }

    public async Task<IReadOnlyList<NotebookCollaboratorSearchVm>> SearchCollaboratorsAsync(string userId, Guid itemId, string query, int take = 10, CancellationToken ct = default)
    {
        var item = await LoadAccessible(userId, itemId, NotebookAccessLevel.Owner, ct);
        var term = (query ?? string.Empty).Trim();
        if (term.Length < 2) return Array.Empty<NotebookCollaboratorSearchVm>();
        take = Math.Clamp(take, 1, 20);
        var pattern = $"%{term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
        var excluded = item.Collaborators.Select(row => row.UserId).Append(item.OwnerId).ToArray();
        return await _db.Users.AsNoTracking()
            .Where(user => !user.IsDisabled && !user.PendingDeletion && !excluded.Contains(user.Id) &&
                (EF.Functions.ILike(user.FullName, pattern) || (user.Email != null && EF.Functions.ILike(user.Email, pattern)) || EF.Functions.ILike(user.Rank, pattern)))
            .OrderBy(user => user.FullName)
            .Take(take)
            .Select(user => new NotebookCollaboratorSearchVm
            {
                UserId = user.Id,
                DisplayName = string.IsNullOrWhiteSpace(user.FullName) ? (user.Email ?? user.UserName ?? "User") : user.FullName,
                Email = user.Email ?? string.Empty,
                Initials = string.Empty
            }).ToListAsync(ct);
    }

    public async Task<NotebookItemDetailVm> AddCollaboratorAsync(string ownerId, Guid itemId, string collaboratorUserId, NotebookCollaborationRole role, Guid expectedVersion, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(role)) throw new NotebookValidationException("Invalid collaborator role.");
        if (string.IsNullOrWhiteSpace(collaboratorUserId) || collaboratorUserId == ownerId) throw new NotebookValidationException("Select another active PRISM user.");

        var item = await LoadAccessibleForUpdate(ownerId, itemId, expectedVersion, NotebookAccessLevel.Owner, ct);
        var user = await _db.Users.FirstOrDefaultAsync(row => row.Id == collaboratorUserId && !row.IsDisabled && !row.PendingDeletion, ct)
            ?? throw new KeyNotFoundException("The selected user could not be found.");
        if (item.Collaborators.Any(row => row.UserId == collaboratorUserId)) return MapDetail(item, ownerId);

        var now = _clock.UtcNow;
        var collaboration = new NotebookItemCollaborator
        {
            NotebookItemId = item.Id,
            NotebookItem = item,
            UserId = user.Id,
            User = user,
            Role = role,
            AddedByUserId = ownerId,
            AddedAtUtc = now,
            Version = Guid.NewGuid()
        };

        item.Collaborators.Add(collaboration);
        Touch(item, now);

        if (_notifications is not null)
        {
            await _notifications.QueueSharedAsync(item, collaboration, ownerId, ct);
        }

        // Collaboration and its durable notification dispatch are persisted in one unit of work.
        await _db.SaveChangesAsync(ct);
        await TryWriteAuditAsync("Notebook.CollaboratorAdded", ownerId, item.Id, ct, new Dictionary<string, string?>
        {
            ["CollaboratorUserId"] = user.Id,
            ["Role"] = role.ToString(),
            ["CollaborationVersion"] = collaboration.Version.ToString("D")
        });
        return MapDetail(item, ownerId);
    }

    public async Task<NotebookItemDetailVm> UpdateCollaboratorRoleAsync(
        string ownerId,
        Guid itemId,
        string collaboratorUserId,
        NotebookCollaborationRole role,
        Guid expectedVersion,
        CancellationToken ct = default)
    {
        if (!Enum.IsDefined(role))
        {
            throw new NotebookValidationException("Invalid collaborator role.");
        }

        if (string.IsNullOrWhiteSpace(collaboratorUserId))
        {
            throw new NotebookValidationException("Select a valid collaborator.");
        }

        var item = await LoadOwnedForUpdate(ownerId, itemId, expectedVersion, ct);
        var collaboration = item.Collaborators.FirstOrDefault(row => row.UserId == collaboratorUserId)
            ?? throw new KeyNotFoundException("The collaborator could not be found.");

        if (collaboration.Role == role)
        {
            return MapDetail(item, ownerId);
        }

        var previousRole = collaboration.Role;
        collaboration.Role = role;
        collaboration.Version = Guid.NewGuid();
        Touch(item, _clock.UtcNow);

        if (_notifications is not null)
        {
            await _notifications.QueueRoleChangedAsync(item, collaboration, previousRole, ownerId, ct);
        }

        // Permission change and its durable notification dispatch share one transaction boundary.
        await _db.SaveChangesAsync(ct);
        await TryWriteAuditAsync("Notebook.CollaboratorRoleChanged", ownerId, item.Id, ct, new Dictionary<string, string?>
        {
            ["CollaboratorUserId"] = collaboratorUserId,
            ["PreviousRole"] = previousRole.ToString(),
            ["Role"] = role.ToString(),
            ["CollaborationVersion"] = collaboration.Version.ToString("D")
        });

        return MapDetail(item, ownerId);
    }

    public async Task<NotebookItemDetailVm> RemoveCollaboratorAsync(string ownerId, Guid itemId, string collaboratorUserId, Guid expectedVersion, CancellationToken ct = default)
    {
        var item = await LoadAccessibleForUpdate(ownerId, itemId, expectedVersion, NotebookAccessLevel.Owner, ct);
        var collaboration = item.Collaborators.FirstOrDefault(row => row.UserId == collaboratorUserId)
            ?? throw new KeyNotFoundException("The collaborator could not be found.");

        if (_notifications is not null)
        {
            await _notifications.QueueAccessRemovedAsync(item, collaboration, ownerId, ct);
        }

        item.Collaborators.Remove(collaboration);
        Touch(item, _clock.UtcNow);

        // Access removal and its durable notification dispatch are committed atomically.
        await _db.SaveChangesAsync(ct);
        await TryWriteAuditAsync("Notebook.CollaboratorRemoved", ownerId, item.Id, ct, new Dictionary<string, string?>
        {
            ["CollaboratorUserId"] = collaboratorUserId,
            ["CollaborationVersion"] = collaboration.Version.ToString("D")
        });
        return MapDetail(item, ownerId);
    }

    public async Task LeaveCollaborationAsync(string userId, Guid itemId, CancellationToken ct = default)
    {
        var collaboration = await _db.NotebookItemCollaborators
            .Include(row => row.User)
            .Include(row => row.NotebookItem).ThenInclude(item => item.Owner)
            .FirstOrDefaultAsync(row => row.NotebookItemId == itemId && row.UserId == userId, ct)
            ?? throw new KeyNotFoundException("The shared note could not be found.");

        var item = collaboration.NotebookItem;
        if (_notifications is not null)
        {
            await _notifications.QueueCollaborationLeftAsync(item, collaboration, userId, ct);
        }

        _db.NotebookItemCollaborators.Remove(collaboration);
        Touch(item, _clock.UtcNow);

        // Leaving the collaboration and notifying the owner use the same SaveChanges boundary.
        await _db.SaveChangesAsync(ct);
        await TryWriteAuditAsync("Notebook.CollaborationLeft", userId, itemId, ct, new Dictionary<string, string?>
        {
            ["OwnerUserId"] = item.OwnerId,
            ["CollaborationVersion"] = collaboration.Version.ToString("D")
        });
    }

    // SECTION: Helpers


    private async Task ArchiveLoadedAsync(NotebookItem item, string ownerId, CancellationToken ct)
    {
        item.Status = NotebookItemStatus.Archived;
        item.ArchivedAtUtc = _clock.UtcNow;
        Touch(item, item.ArchivedAtUtc.Value);
        await _db.SaveChangesAsync(ct);
        await TryWriteAuditAsync("Notebook.Archive", ownerId, item.Id, ct);
    }

    private async Task RestoreLoadedAsync(NotebookItem item, CancellationToken ct)
    {
        item.Status = NotebookItemStatus.Active;
        item.ArchivedAtUtc = null;
        Touch(item, _clock.UtcNow);
        await _db.SaveChangesAsync(ct);
    }

    private async Task ReopenLoadedAsync(NotebookItem item, CancellationToken ct)
    {
        item.Status = NotebookItemStatus.Active;
        item.CompletedAtUtc = null;
        Touch(item, _clock.UtcNow);
        await _db.SaveChangesAsync(ct);
    }

    private async Task MoveToTrashLoadedAsync(NotebookItem item, string ownerId, CancellationToken ct)
    {
        item.DeletedAtUtc = _clock.UtcNow;
        Touch(item, item.DeletedAtUtc.Value);
        await _db.SaveChangesAsync(ct);
        await TryWriteAuditAsync("Notebook.MoveToTrash", ownerId, item.Id, ct);
    }

    private async Task CompleteLoadedAsync(NotebookItem item, bool isComplete, CancellationToken ct)
    {
        item.Status = isComplete ? NotebookItemStatus.Completed : NotebookItemStatus.Active;
        var now = _clock.UtcNow;
        item.CompletedAtUtc = isComplete ? now : null;
        Touch(item, now);
        await _db.SaveChangesAsync(ct);
    }

    private async Task TryWriteAuditAsync(string action, string ownerId, Guid itemId, CancellationToken ct, Dictionary<string, string?>? data = null)
    {
        try
        {
            data ??= new Dictionary<string, string?>();
            data["Id"] = itemId.ToString();
            await _audit.LogAsync(action, userId: ownerId, data: data);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Notebook action {Action} succeeded for item {ItemId}, but audit logging failed.", action, itemId);
        }
    }

    private static void Touch(NotebookItem item, DateTimeOffset now)
    {
        item.UpdatedAtUtc = now;
        item.Version = Guid.NewGuid();
    }


    private async Task<NotebookItem?> FindByClientRequestIdAsync(string ownerId, Guid clientRequestId, CancellationToken ct)
    {
        return await _db.NotebookItems
            .AsNoTracking()
            .Include(item => item.Owner)
            .Include(item => item.Collaborators).ThenInclude(collaborator => collaborator.User)
            .Include(item => item.Tags)
                .ThenInclude(itemTag => itemTag.NotebookTag)
            .Include(item => item.ChecklistItems)
            .Include(item => item.Attachments)
            .FirstOrDefaultAsync(item =>
                item.OwnerId == ownerId &&
                item.ClientRequestId == clientRequestId &&
                item.DeletedAtUtc == null,
                ct);
    }

    private static bool IsClientRequestIdConflict(DbUpdateException ex)
    {
        if (ex.InnerException is PostgresException postgresException)
        {
            return postgresException.SqlState == PostgresErrorCodes.UniqueViolation &&
                   postgresException.ConstraintName?.Contains("ClientRequestId", StringComparison.OrdinalIgnoreCase) == true;
        }

        return ex.InnerException?.Message.Contains("ClientRequestId", StringComparison.OrdinalIgnoreCase) == true ||
               ex.Message.Contains("ClientRequestId", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<NotebookItem> LoadAccessible(string userId, Guid id, NotebookAccessLevel minimumAccess, CancellationToken ct)
    {
        var item = await _db.NotebookItems
            .Include(row => row.Owner)
            .Include(row => row.Collaborators).ThenInclude(row => row.User)
            .Include(row => row.Tags).ThenInclude(row => row.NotebookTag)
            .Include(row => row.ChecklistItems)
            .Include(row => row.Attachments)
            .FirstOrDefaultAsync(row => row.Id == id && row.DeletedAtUtc == null &&
                (row.OwnerId == userId || row.Collaborators.Any(collaborator => collaborator.UserId == userId)), ct)
            ?? throw new KeyNotFoundException();

        if (ResolveAccess(item, userId) < minimumAccess) throw new UnauthorizedAccessException();
        return item;
    }

    private async Task<NotebookItem> LoadAccessibleForUpdate(string userId, Guid id, Guid expectedVersion, NotebookAccessLevel minimumAccess, CancellationToken ct)
    {
        if (expectedVersion == Guid.Empty) throw new ArgumentException("A valid notebook version is required.", nameof(expectedVersion));
        var item = await LoadAccessible(userId, id, minimumAccess, ct);
        if (item.Version != expectedVersion)
            throw new NotebookConcurrencyException(id, expectedVersion, item.Version, MapDetail(item, userId));
        return item;
    }

    private async Task<NotebookItem> LoadOwned(string ownerId, Guid id, CancellationToken ct) =>
        await _db.NotebookItems
            .Include(item => item.Owner)
            .Include(item => item.Collaborators).ThenInclude(row => row.User)
            .Include(item => item.Tags)
                .ThenInclude(itemTag => itemTag.NotebookTag)
            .Include(item => item.ChecklistItems)
            .FirstOrDefaultAsync(item =>
                item.Id == id &&
                item.OwnerId == ownerId &&
                item.DeletedAtUtc == null,
                ct) ?? throw new KeyNotFoundException();


    private async Task<NotebookItem> LoadOwnedTrashForUpdate(string ownerId, Guid id, Guid expectedVersion, CancellationToken ct)
    {
        if (expectedVersion == Guid.Empty) throw new ArgumentException("A valid notebook version is required.", nameof(expectedVersion));
        var item = await _db.NotebookItems
            .Include(x => x.Owner)
            .Include(x => x.Collaborators).ThenInclude(x => x.User)
            .Include(x => x.Tags).ThenInclude(x => x.NotebookTag)
            .Include(x => x.ChecklistItems)
            .Include(x => x.Attachments)
            .FirstOrDefaultAsync(x => x.Id == id && x.OwnerId == ownerId && x.DeletedAtUtc != null, ct)
            ?? throw new KeyNotFoundException();
        if (item.Version != expectedVersion) throw new NotebookConcurrencyException(id, expectedVersion, item.Version, MapDetail(item, ownerId));
        return item;
    }

    private async Task<NotebookItem> LoadOwnedForUpdate(string ownerId, Guid id, Guid expectedVersion, CancellationToken ct)
    {
        var query = _db.NotebookItems
            .Include(item => item.Owner)
            .Include(item => item.Collaborators).ThenInclude(row => row.User)
            .Include(item => item.Tags)
                .ThenInclude(itemTag => itemTag.NotebookTag)
            .Include(item => item.ChecklistItems)
            .Where(item =>
                item.Id == id &&
                item.OwnerId == ownerId &&
                item.DeletedAtUtc == null);

        if (expectedVersion == Guid.Empty)
        {
            throw new ArgumentException("A valid notebook version is required.", nameof(expectedVersion));
        }

        var item = await query.FirstOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
        if (item.Version != expectedVersion)
        {
            throw new NotebookConcurrencyException(
                id,
                expectedVersion,
                item.Version,
                MapDetail(item, ownerId));
        }

        return item;
    }


    private async Task<NotebookConcurrencyException> CreateConcurrencyExceptionAsync(
        string ownerId,
        Guid itemId,
        Guid expectedVersion,
        DbUpdateConcurrencyException innerException,
        CancellationToken ct)
    {
        // SECTION: Reload the authoritative database state for a useful 409 response.
        // Clear tracked state first so the failed local mutation cannot leak into the response.
        _db.ChangeTracker.Clear();

        var currentItem = await _db.NotebookItems
            .AsNoTracking()
            .Include(item => item.Owner)
            .Include(item => item.Collaborators).ThenInclude(collaborator => collaborator.User)
            .Include(item => item.Tags)
                .ThenInclude(itemTag => itemTag.NotebookTag)
            .Include(item => item.ChecklistItems)
            .Include(item => item.Attachments)
            .FirstOrDefaultAsync(item =>
                item.Id == itemId &&
                (item.OwnerId == ownerId || item.Collaborators.Any(collaborator => collaborator.UserId == ownerId)),
                ct);

        return new NotebookConcurrencyException(
            itemId,
            expectedVersion,
            currentItem?.Version ?? Guid.Empty,
            currentItem is null ? null : MapDetail(currentItem, ownerId),
            innerException);
    }


    private NotebookItemDetailVm MapDetail(NotebookItem item, string? currentUserId = null)
    {
        var detail = ToDetailShell(item, TodayBounds(_clock.UtcNow), currentUserId);
        detail.BodyMarkdown = item.BodyMarkdown;
        detail.ChecklistItems = item.ChecklistItems
            .OrderBy(checklistItem => checklistItem.SortOrder)
            .Select(checklistItem => new NotebookChecklistItemVm
            {
                Id = checklistItem.Id,
                Text = checklistItem.Text,
                IsDone = checklistItem.IsDone,
                SortOrder = checklistItem.SortOrder
            })
            .ToArray();
        detail.Attachments = item.Attachments
            .Select(attachment => new NotebookAttachmentVm
            {
                Id = attachment.Id,
                FileName = attachment.OriginalFileName,
                ContentType = attachment.ContentType ?? string.Empty,
                SizeBytes = attachment.SizeBytes
            })
            .ToArray();

        return detail;
    }


    private static NotebookItemDetailVm ToDetailShell(NotebookItem item, (DateTimeOffset StartUtc, DateTimeOffset EndUtc, DateTimeOffset NowUtc) bounds, string? currentUserId = null)
    {
        var list = ToListVm(item, bounds, currentUserId);
        return new NotebookItemDetailVm
        {
            Id = list.Id,
            Title = list.Title,
            Preview = list.Preview,
            Type = list.Type,
            Status = list.Status,
            Priority = list.Priority,
            ReminderAtUtc = list.ReminderAtUtc,
            ReminderDisplay = list.ReminderDisplay,
            IsPinned = list.IsPinned,
            IsFavorite = list.IsFavorite,
            ColorKey = list.ColorKey,
            UpdatedAtUtc = list.UpdatedAtUtc,
            Tags = list.Tags,
            ChecklistTotal = list.ChecklistTotal,
            ChecklistDone = list.ChecklistDone,
            ChecklistPreviewItems = list.ChecklistPreviewItems,
            IsOverdue = list.IsOverdue,
            IsPastDue = list.IsPastDue,
            IsDueToday = list.IsDueToday,
            Version = list.Version,
            OwnerId = list.OwnerId,
            OwnerDisplayName = list.OwnerDisplayName,
            AccessLevel = list.AccessLevel,
            IsShared = list.IsShared,
            Collaborators = list.Collaborators
        };
    }

    private async Task<int> GetTopSortOrderAsync(string ownerId, bool isPinned, CancellationToken ct, Guid? excludeId = null)
    {
        var query = _db.NotebookItems.Where(item =>
            item.OwnerId == ownerId &&
            item.DeletedAtUtc == null &&
            item.Status == NotebookItemStatus.Active &&
            item.IsPinned == isPinned);

        if (excludeId.HasValue)
        {
            query = query.Where(item => item.Id != excludeId.Value);
        }

        var minimum = await query.Select(item => (int?)item.SortOrder).MinAsync(ct);
        if (!minimum.HasValue)
        {
            return 0;
        }

        var candidate = (long)minimum.Value - NotebookLimits.SortOrderStep;
        if (candidate >= int.MinValue)
        {
            return (int)candidate;
        }

        // Extremely defensive overflow recovery. Re-normalising board metadata does
        // not change content timestamps or optimistic-concurrency versions.
        var ordered = await query
            .OrderBy(item => item.SortOrder)
            .ThenByDescending(item => item.UpdatedAtUtc)
            .ThenBy(item => item.Id)
            .ToListAsync(ct);

        if (ordered.Count > (int.MaxValue / NotebookLimits.SortOrderStep) + 1)
        {
            throw new NotebookValidationException("The notebook board is too large to normalise safely.");
        }

        for (var index = 0; index < ordered.Count; index++)
        {
            ordered[index].SortOrder = checked(index * NotebookLimits.SortOrderStep);
        }

        await _db.SaveChangesAsync(ct);
        return -NotebookLimits.SortOrderStep;
    }

    // A card shows at most twelve lines, so it does not need the whole of a long note.
    private const int CardPreviewMaxLength = 1_500;

    private static string? CardPreview(string? body)
    {
        if (body is null || body.Length <= CardPreviewMaxLength) return body;
        // Never cut an emoji in half.
        var length = char.IsHighSurrogate(body[CardPreviewMaxLength - 1]) ? CardPreviewMaxLength - 1 : CardPreviewMaxLength;
        return body[..length] + "\u2026";
    }

    private static string CleanTitle(string title)
    {
        var trimmed = title.Trim();
        if (trimmed.Length > NotebookLimits.TitleMaxLength)
        {
            throw new NotebookValidationException($"Title cannot exceed {NotebookLimits.TitleMaxLength} characters.");
        }

        return string.IsNullOrWhiteSpace(trimmed) ? "Untitled" : trimmed;
    }

    private static void ValidateBody(string? body)
    {
        if ((body?.Length ?? 0) > NotebookLimits.BodyMaxLength)
        {
            throw new NotebookValidationException($"Body cannot exceed {NotebookLimits.BodyMaxLength} characters.");
        }
    }

    private static string NormalizeView(string? view)
    {
        var legacyTypeViews = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sticky"] = "home",
            ["notes"] = "home",
            ["checklists"] = "home"
        };

        if (!string.IsNullOrWhiteSpace(view) && legacyTypeViews.TryGetValue(view, out var normalizedLegacy))
        {
            return normalizedLegacy;
        }

        var allowedViews = new[] { "home", "today", "overdue", "reminders", "shared", "labels", "archive", "archived", "completed", "trash" };
        if (string.Equals(view, "archived", StringComparison.OrdinalIgnoreCase)) return "archive";
        return allowedViews.Contains(view) ? view! : "home";
    }

    private static string? NormalizeFilter(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return null;
        }

        return filter.Trim().ToLowerInvariant() switch
        {
            "note" or "notes" => "notes",
            "sticky" => "sticky",
            "checklist" or "checklists" => "checklists",
            _ => null
        };
    }

    private static string? NormalizeTagFilter(string? tag)
    {
        return string.IsNullOrWhiteSpace(tag) ? null : NormalizeTag(tag.Trim());
    }


    private static IQueryable<NotebookItem> ApplySearch(IQueryable<NotebookItem> query, string? rawSearch, string userId)
    {
        if (string.IsNullOrWhiteSpace(rawSearch))
        {
            return query;
        }

        var search = rawSearch.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        var pattern = $"%{search}%";
        return query.Where(item =>
            EF.Functions.ILike(item.Title, pattern) ||
            (item.BodyMarkdown != null && EF.Functions.ILike(item.BodyMarkdown, pattern)) ||
            // Labels are private: a shared note is not found by the label its owner gave it.
            item.Tags.Any(tag => tag.NotebookTag != null && tag.NotebookTag.OwnerId == userId && EF.Functions.ILike(tag.NotebookTag.Name, pattern)) ||
            item.ChecklistItems.Any(row => EF.Functions.ILike(row.Text, pattern)));
    }

    private static IQueryable<NotebookItem> ApplyTypeFilter(IQueryable<NotebookItem> query, string? filter)
    {
        return filter switch
        {
            "notes" => query.Where(item => item.Type == NotebookItemType.Note),
            "sticky" => query.Where(item => item.Type == NotebookItemType.Note),
            "checklists" => query.Where(item => item.Type == NotebookItemType.Checklist),
            _ => query
        };
    }

    private static IQueryable<NotebookItem> VisibleItems(IQueryable<NotebookItem> query)
    {
        return query.Where(item => item.Status == NotebookItemStatus.Active);
    }

    private static IQueryable<NotebookItem> ActiveItems(IQueryable<NotebookItem> query)
    {
        return query.Where(item => item.Status == NotebookItemStatus.Active);
    }

    private static IQueryable<NotebookItem> ReminderItems(IQueryable<NotebookItem> query)
    {
        return query.Where(item => item.ReminderAtUtc != null);
    }

    private static (DateTimeOffset StartUtc, DateTimeOffset EndUtc, DateTimeOffset NowUtc) TodayBounds(DateTimeOffset nowUtc)
    {
        var bounds = NotebookDateBounds.For(nowUtc);
        return (bounds.StartUtc, bounds.EndUtc, nowUtc);
    }

    private static NotebookItemListVm ToListVm(NotebookItem item, (DateTimeOffset StartUtc, DateTimeOffset EndUtc, DateTimeOffset NowUtc) bounds, string? currentUserId = null) => new()
    {
        Id = item.Id,
        Title = item.Title,
        Preview = CardPreview(item.BodyMarkdown),
        Type = item.Type,
        Status = item.Status,
        Priority = item.Priority,
        ReminderAtUtc = item.ReminderAtUtc,
        ReminderDisplay = NotebookReminderFormatter.FormatReminder(item.ReminderAtUtc, bounds.NowUtc),
        IsPinned = item.OwnerId == currentUserId && item.IsPinned,
        IsFavorite = item.IsFavorite,
        ColorKey = item.ColorKey ?? "white",
        UpdatedAtUtc = item.UpdatedAtUtc,
        DeletedAtUtc = item.DeletedAtUtc,
        Version = item.Version,
        OwnerId = item.OwnerId,
        OwnerDisplayName = DisplayName(item.Owner),
        AccessLevel = ResolveAccess(item, currentUserId),
        IsShared = item.Collaborators.Count > 0,
        Collaborators = BuildCollaborators(item),
        Tags = item.OwnerId == currentUserId || string.IsNullOrWhiteSpace(currentUserId)
            ? item.Tags.Select(tag => tag.NotebookTag?.Name ?? string.Empty).Where(tag => tag.Length > 0).ToArray()
            : Array.Empty<string>(),
        ChecklistTotal = item.ChecklistItems.Count,
        ChecklistDone = item.ChecklistItems.Count(checklistItem => checklistItem.IsDone),
        ChecklistPreviewItems = item.ChecklistItems
            .OrderBy(checklistItem => checklistItem.SortOrder)
            .Take(10)
            .Select(checklistItem => new NotebookChecklistItemVm
            {
                Id = checklistItem.Id,
                Text = checklistItem.Text,
                IsDone = checklistItem.IsDone,
                SortOrder = checklistItem.SortOrder
            })
            .ToArray(),
        IsOverdue = item.ReminderAtUtc < bounds.StartUtc && item.Status == NotebookItemStatus.Active,
        IsPastDue = item.ReminderAtUtc < bounds.NowUtc && item.Status == NotebookItemStatus.Active,
        IsDueToday = item.ReminderAtUtc >= bounds.StartUtc && item.ReminderAtUtc < bounds.EndUtc
    };

    private async Task<NotebookItemDetailVm?> LoadSelectedAsync(
        string ownerId,
        Guid? id,
        (DateTimeOffset StartUtc, DateTimeOffset EndUtc, DateTimeOffset NowUtc) bounds,
        CancellationToken ct)
    {
        if (id is null)
        {
            return null;
        }

        var item = await _db.NotebookItems
            .AsNoTracking()
            .Include(notebookItem => notebookItem.Owner)
            .Include(notebookItem => notebookItem.Collaborators).ThenInclude(collaborator => collaborator.User)
            .Include(notebookItem => notebookItem.Tags)
            .ThenInclude(itemTag => itemTag.NotebookTag)
            .Include(notebookItem => notebookItem.ChecklistItems)
            .Include(notebookItem => notebookItem.Attachments)
            .FirstOrDefaultAsync(notebookItem =>
                notebookItem.Id == id &&
                (notebookItem.OwnerId == ownerId || notebookItem.Collaborators.Any(collaborator => collaborator.UserId == ownerId)) &&
                notebookItem.DeletedAtUtc == null,
                ct);

        if (item is null)
        {
            return null;
        }

        var detail = ToDetailShell(item, bounds, ownerId);
        detail.BodyMarkdown = item.BodyMarkdown;
        detail.ChecklistItems = item.ChecklistItems
            .OrderBy(checklistItem => checklistItem.SortOrder)
            .Select(checklistItem => new NotebookChecklistItemVm
            {
                Id = checklistItem.Id,
                Text = checklistItem.Text,
                IsDone = checklistItem.IsDone,
                SortOrder = checklistItem.SortOrder
            })
            .ToArray();
        detail.Attachments = item.Attachments
            .Select(attachment => new NotebookAttachmentVm
            {
                Id = attachment.Id,
                FileName = attachment.OriginalFileName,
                ContentType = attachment.ContentType ?? string.Empty,
                SizeBytes = attachment.SizeBytes
            })
            .ToArray();

        return detail;
    }

    private async Task<NotebookSummaryVm> BuildSummary(
        string ownerId,
        (DateTimeOffset StartUtc, DateTimeOffset EndUtc, DateTimeOffset NowUtc) bounds,
        CancellationToken ct)
    {
        var query = _db.NotebookItems
            .AsNoTracking()
            .Where(item =>
                item.DeletedAtUtc == null &&
                item.Status == NotebookItemStatus.Active &&
                (item.OwnerId == ownerId || item.Collaborators.Any(collaborator => collaborator.UserId == ownerId)));

        return new NotebookSummaryVm
        {
            TotalActive = await query.CountAsync(item => item.Status == NotebookItemStatus.Active, ct),
            DueToday = await query.CountAsync(item => item.ReminderAtUtc >= bounds.StartUtc && item.ReminderAtUtc < bounds.EndUtc, ct),
            Overdue = await query.CountAsync(item => item.ReminderAtUtc < bounds.StartUtc && item.Status == NotebookItemStatus.Active, ct),
            StickyCount = 0,
            PinnedCount = await query.CountAsync(item => item.OwnerId == ownerId && item.IsPinned, ct),
            ChecklistCount = await query.CountAsync(item => item.Type == NotebookItemType.Checklist, ct),
            CompletedCount = await _db.NotebookItems.AsNoTracking().CountAsync(item => item.OwnerId == ownerId && item.DeletedAtUtc == null && item.Status == NotebookItemStatus.Completed, ct)
        };
    }

    private async Task<IReadOnlyList<NotebookRailItemVm>> BuildRail(
        string ownerId,
        string active,
        (DateTimeOffset StartUtc, DateTimeOffset EndUtc, DateTimeOffset NowUtc) bounds,
        CancellationToken ct)
    {
        var accessibleQuery = _db.NotebookItems
            .AsNoTracking()
            .Where(item =>
                item.DeletedAtUtc == null &&
                (item.OwnerId == ownerId || item.Collaborators.Any(collaborator => collaborator.UserId == ownerId)));
        var ownedQuery = accessibleQuery.Where(item => item.OwnerId == ownerId);

        async Task<int> CountAsync(string view) => view switch
        {
            "home" => await accessibleQuery.CountAsync(item => item.Status == NotebookItemStatus.Active, ct),
            "today" => await accessibleQuery.CountAsync(item =>
                item.Status == NotebookItemStatus.Active &&
                item.ReminderAtUtc != null &&
                item.ReminderAtUtc >= bounds.StartUtc &&
                item.ReminderAtUtc < bounds.EndUtc,
                ct),
            "overdue" => await accessibleQuery.CountAsync(item =>
                item.Status == NotebookItemStatus.Active &&
                item.ReminderAtUtc != null &&
                item.ReminderAtUtc < bounds.StartUtc,
                ct),
            "reminders" => await ReminderItems(ActiveItems(accessibleQuery)).CountAsync(ct),
            "shared" => await _db.NotebookItemCollaborators.AsNoTracking().CountAsync(collaborator => collaborator.UserId == ownerId && collaborator.NotebookItem.DeletedAtUtc == null && collaborator.NotebookItem.Status == NotebookItemStatus.Active, ct),
            "archive" or "archived" => await ownedQuery.CountAsync(item => item.Status == NotebookItemStatus.Archived, ct),
            "completed" => await ownedQuery.CountAsync(item => item.Status == NotebookItemStatus.Completed, ct),
            "trash" => await _db.NotebookItems.AsNoTracking().CountAsync(item => item.OwnerId == ownerId && item.DeletedAtUtc != null, ct),
            _ => 0
        };

        var rows = new[]
        {
            ("home", "All Notes", "bi-journal-text"),
            ("today", "Today", "bi-calendar-check"),
            ("overdue", "Overdue", "bi-exclamation-circle"),
            ("reminders", "Reminders", "bi-bell"),
            ("shared", "Shared with me", "bi-people"),
            ("archive", "Archive", "bi-archive"),
            ("completed", "Completed", "bi-check2-circle"),
            ("trash", "Trash", "bi-trash3")
        };

        var list = new List<NotebookRailItemVm>();
        foreach (var row in rows)
        {
            list.Add(new NotebookRailItemVm
            {
                Key = row.Item1 == "archived" ? "archive" : row.Item1,
                Label = row.Item2,
                Icon = row.Item3,
                Url = $"/Notebook?view={row.Item1}",
                Count = await CountAsync(row.Item1),
                IsActive = row.Item1 == active
            });
        }

        return list;
    }

    private async Task<IReadOnlyList<NotebookTagVm>> BuildTags(string ownerId, CancellationToken ct)
    {
        return await _db.NotebookTags
            .AsNoTracking()
            .Where(tag => tag.OwnerId == ownerId)
            .Select(tag => new NotebookTagVm
            {
                Id = tag.Id,
                Name = tag.Name,
                Count = tag.Items.Count(join =>
                    join.NotebookItem != null &&
                    join.NotebookItem.DeletedAtUtc == null &&
                    join.NotebookItem.Status == NotebookItemStatus.Active)
                    + tag.SystemItems.Count()
            })
            .OrderBy(tag => tag.Name)
            .ToArrayAsync(ct);
    }

    private static NotebookAccessLevel ResolveAccess(NotebookItem item, string? currentUserId)
    {
        if (string.IsNullOrWhiteSpace(currentUserId) || item.OwnerId == currentUserId) return NotebookAccessLevel.Owner;
        var collaboration = item.Collaborators.FirstOrDefault(row => row.UserId == currentUserId);
        return collaboration?.Role switch
        {
            NotebookCollaborationRole.Editor => NotebookAccessLevel.Editor,
            NotebookCollaborationRole.Viewer => NotebookAccessLevel.Viewer,
            _ => NotebookAccessLevel.None
        };
    }

    private static IReadOnlyList<NotebookCollaboratorVm> BuildCollaborators(NotebookItem item)
    {
        var rows = new List<NotebookCollaboratorVm>
        {
            new()
            {
                UserId = item.OwnerId,
                DisplayName = DisplayName(item.Owner),
                Email = item.Owner?.Email ?? string.Empty,
                Initials = Initials(DisplayName(item.Owner)),
                Role = NotebookCollaborationRole.Editor,
                IsOwner = true
            }
        };
        rows.AddRange(item.Collaborators.OrderBy(row => DisplayName(row.User)).Select(row => new NotebookCollaboratorVm
        {
            UserId = row.UserId,
            DisplayName = DisplayName(row.User),
            Email = row.User?.Email ?? string.Empty,
            Initials = Initials(DisplayName(row.User)),
            Role = row.Role,
            IsOwner = false
        }));
        return rows;
    }

    private static string DisplayName(ApplicationUser? user)
        => string.IsNullOrWhiteSpace(user?.FullName) ? (user?.Email ?? user?.UserName ?? "Unknown user") : user.FullName.Trim();

    private static string Initials(string value)
    {
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Concat(parts.Take(2).Select(part => char.ToUpperInvariant(part[0])));
    }

    private static void ApplyChecklist(NotebookItem item, IReadOnlyList<NotebookChecklistEditRow> rows, DateTimeOffset now)
    {
        var requestedRows = rows
            .Where(row => !string.IsNullOrWhiteSpace(row.Text))
            .OrderBy(row => row.SortOrder)
            .ToList();
        ValidateChecklistRowCount(requestedRows.Count);

        var sortOrder = 0;
        foreach (var row in requestedRows)
        {
            var text = row.Text.Trim();
            item.ChecklistItems.Add(new NotebookChecklistItem
            {
                Text = ValidateChecklistText(text),
                IsDone = row.IsDone,
                SortOrder = sortOrder++,
                CreatedAtUtc = now,
                CompletedAtUtc = row.IsDone ? now : null
            });
        }
    }

    private static void HydrateResponseClientKeys(NotebookItemDetailVm detail, IReadOnlyList<(NotebookChecklistItem Entity, string? ClientKey)> createdRows)
    {
        if (createdRows.Count == 0) return;

        var clientKeysByRowId = createdRows
            .Where(row => row.Entity.Id != 0 && !string.IsNullOrWhiteSpace(row.ClientKey))
            .ToDictionary(row => row.Entity.Id, row => row.ClientKey);

        foreach (var row in detail.ChecklistItems)
        {
            if (clientKeysByRowId.TryGetValue(row.Id, out var clientKey))
            {
                row.ClientKey = clientKey;
            }
        }
    }

    private static void ValidateChecklistRows(NotebookItem item, IReadOnlyList<NotebookChecklistEditRow> rows)
    {
        var requestedRows = rows
            .Where(row => !string.IsNullOrWhiteSpace(row.Text))
            .OrderBy(row => row.SortOrder)
            .ToList();
        ValidateChecklistRowCount(requestedRows.Count);

        var submittedIds = requestedRows
            .Where(row => row.Id.HasValue)
            .Select(row => row.Id!.Value)
            .ToArray();

        if (submittedIds.Length != submittedIds.Distinct().Count())
        {
            throw new NotebookValidationException("The checklist contains duplicate row identifiers.");
        }

        var duplicateClientKeys = requestedRows
            .Where(row => !string.IsNullOrWhiteSpace(row.ClientKey))
            .GroupBy(row => row.ClientKey!, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();

        if (duplicateClientKeys.Length > 0)
        {
            throw new NotebookValidationException("The checklist contains duplicate client row identifiers.");
        }

        var existingIds = item.ChecklistItems
            .Where(row => row.Id != 0)
            .Select(row => row.Id)
            .ToHashSet();

        if (submittedIds.Any(id => !existingIds.Contains(id)))
        {
            throw new NotebookValidationException("Checklist row ids must belong to the notebook item.");
        }

        foreach (var requested in requestedRows)
        {
            ValidateChecklistText(requested.Text.Trim());
        }
    }

    private List<(NotebookChecklistItem Entity, string? ClientKey)> SyncChecklistItems(NotebookItem item, IReadOnlyList<NotebookChecklistEditRow> rows, DateTimeOffset now)
    {
        var requestedRows = rows
            .Where(row => !string.IsNullOrWhiteSpace(row.Text))
            .OrderBy(row => row.SortOrder)
            .ToList();
        ValidateChecklistRowCount(requestedRows.Count);

        var submittedIds = requestedRows.Where(row => row.Id.HasValue).Select(row => row.Id!.Value).ToArray();
        if (submittedIds.Length != submittedIds.Distinct().Count())
        {
            throw new NotebookValidationException("The checklist contains duplicate row identifiers.");
        }

        var duplicateClientKeys = requestedRows
            .Where(row => !string.IsNullOrWhiteSpace(row.ClientKey))
            .GroupBy(row => row.ClientKey!, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        if (duplicateClientKeys.Length > 0)
        {
            throw new NotebookValidationException("The checklist contains duplicate client row identifiers.");
        }

        var existingById = item.ChecklistItems.ToDictionary(row => row.Id);
        if (submittedIds.Any(id => !existingById.ContainsKey(id)))
        {
            throw new NotebookValidationException("Checklist row ids must belong to the notebook item.");
        }

        var requestedIds = submittedIds.ToHashSet();
        var createdRows = new List<(NotebookChecklistItem Entity, string? ClientKey)>();
        var nextSortOrder = 0;

        foreach (var requested in requestedRows)
        {
            var text = ValidateChecklistText(requested.Text.Trim());

            if (requested.Id.HasValue && existingById.TryGetValue(requested.Id.Value, out var existing))
            {
                existing.Text = text;
                existing.IsDone = requested.IsDone;
                existing.CompletedAtUtc = requested.IsDone ? existing.CompletedAtUtc ?? now : null;
                existing.SortOrder = nextSortOrder++;
                continue;
            }

            var created = new NotebookChecklistItem
            {
                NotebookItemId = item.Id,
                Text = text,
                IsDone = requested.IsDone,
                SortOrder = nextSortOrder++,
                CreatedAtUtc = now,
                CompletedAtUtc = requested.IsDone ? now : null
            };
            item.ChecklistItems.Add(created);
            createdRows.Add((created, requested.ClientKey));
        }

        foreach (var row in item.ChecklistItems.Where(row => row.Id != 0 && !requestedIds.Contains(row.Id)).ToList())
        {
            item.ChecklistItems.Remove(row);
        }

        return createdRows;
    }

    private static void ValidateChecklistRowCount(int count)
    {
        if (count > NotebookLimits.MaxChecklistRows)
        {
            throw new NotebookValidationException($"Checklist cannot exceed {NotebookLimits.MaxChecklistRows} rows.");
        }
    }

    private static string ValidateChecklistText(string text)
    {
        if (text.Length > NotebookLimits.ChecklistTextMaxLength)
        {
            throw new NotebookValidationException($"Checklist text cannot exceed {NotebookLimits.ChecklistTextMaxLength} characters.");
        }

        return text;
    }

    private async Task SyncTags(NotebookItem item, string ownerId, IReadOnlyList<string> tags, CancellationToken ct)
    {
        var requestedNames = ValidateLabelNames(tags).ToList();

        var requestedKeys = requestedNames
            .Select(NormalizeTag)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var existingJoins = item.Tags.ToList();
        var existingByKey = existingJoins
            .Where(join => join.NotebookTag is not null)
            .ToDictionary(
                join => join.NotebookTag!.NormalizedName,
                join => join,
                StringComparer.OrdinalIgnoreCase);

        foreach (var join in existingJoins)
        {
            var existingKey = join.NotebookTag?.NormalizedName;
            if (string.IsNullOrWhiteSpace(existingKey) || !requestedKeys.Contains(existingKey))
            {
                item.Tags.Remove(join);
            }
        }

        foreach (var requestedName in requestedNames)
        {
            var normalizedName = NormalizeTag(requestedName);
            if (existingByKey.ContainsKey(normalizedName))
            {
                continue;
            }

            var tag = await _db.NotebookTags.FirstOrDefaultAsync(
                notebookTag => notebookTag.OwnerId == ownerId && notebookTag.NormalizedName == normalizedName,
                ct);

            if (tag is null)
            {
                tag = new NotebookTag
                {
                    OwnerId = ownerId,
                    Name = requestedName,
                    NormalizedName = normalizedName
                };

                _db.NotebookTags.Add(tag);
            }

            item.Tags.Add(new NotebookItemTag
            {
                NotebookItem = item,
                NotebookTag = tag
            });
        }
    }

    private async Task<IReadOnlyList<NotebookTagVm>> BuildAllTags(string ownerId, CancellationToken ct)
    {
        return await _db.NotebookTags.AsNoTracking().Where(x => x.OwnerId == ownerId)
            .Select(x => new NotebookTagVm
            {
                Id = x.Id,
                Name = x.Name,
                Count = x.Items.Count(j => j.NotebookItem != null && j.NotebookItem.DeletedAtUtc == null && j.NotebookItem.Status == NotebookItemStatus.Active)
                    + x.SystemItems.Count()
            })
            .OrderBy(x => x.Name).ToArrayAsync(ct);
    }

    private static IReadOnlyList<string> ValidateLabelNames(IReadOnlyList<string>? labels)
    {
        var result = (labels ?? Array.Empty<string>()).Select(ValidateLabelName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (result.Length > NotebookLimits.MaxLabelsPerItem) throw new NotebookValidationException($"A note can have at most {NotebookLimits.MaxLabelsPerItem} labels.");
        return result;
    }

    private static string ValidateLabelName(string? name)
    {
        var value = (name ?? string.Empty).Trim().TrimStart('#').Trim();
        if (value.Length == 0) throw new NotebookValidationException("Label name is required.");
        if (value.Length > NotebookLimits.LabelNameMaxLength) throw new NotebookValidationException($"Label name cannot exceed {NotebookLimits.LabelNameMaxLength} characters.");
        return value;
    }

    private static string NormalizeTag(string tag) => tag.ToUpperInvariant();
}
