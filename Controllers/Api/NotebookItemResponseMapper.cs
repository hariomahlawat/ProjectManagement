using ProjectManagement.Contracts.Notebook;
using ProjectManagement.ViewModels.Notebook;

namespace ProjectManagement.Controllers.Api;

// The one shape in which a note reaches the browser. Conflict answers (409) use it too: when they
// carried the server's own model, the editor found no "body" in it and emptied the note.
public static class NotebookItemResponseMapper
{
    public static NotebookCollaboratorResponse ToCollaboratorResponse(NotebookCollaboratorVm row) => new()
    {
        UserId = row.UserId,
        DisplayName = row.DisplayName,
        Email = row.Email,
        Initials = string.IsNullOrWhiteSpace(row.Initials) ? Initials(row.DisplayName) : row.Initials,
        Role = row.Role,
        IsOwner = row.IsOwner
    };

    public static string Initials(string value)
    {
        var parts = (value ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Concat(parts.Take(2).Select(part => char.ToUpperInvariant(part[0])));
    }

    public static NotebookItemResponse ToResponse(NotebookItemDetailVm item) => new()
    {
        Id = item.Id,
        Title = item.Title,
        Body = item.BodyMarkdown,
        Type = item.Type,
        Status = item.Status,
        Priority = item.Priority,
        IsPinned = item.IsPinned,
        ColorKey = item.ColorKey,
        ReminderAtUtc = item.ReminderAtUtc,
        ReminderDisplay = item.ReminderDisplay,
        UpdatedAtUtc = item.UpdatedAtUtc,
        DeletedAtUtc = item.DeletedAtUtc,
        Version = item.Version,
        OwnerId = item.OwnerId,
        OwnerDisplayName = item.OwnerDisplayName,
        AccessLevel = item.AccessLevel.ToString(),
        IsShared = item.IsShared,
        CanEditContent = item.CanEditContent,
        CanToggleChecklist = item.CanToggleChecklist,
        CanManageMetadata = item.CanManageMetadata,
        CanManageLifecycle = item.CanManageLifecycle,
        CanManageCollaborators = item.CanManageCollaborators,
        CanDuplicate = item.CanDuplicate,
        CanLeave = item.CanLeave,
        Collaborators = item.Collaborators.Select(ToCollaboratorResponse).ToList(),
        ChecklistRows = item.ChecklistItems.Select(row => new NotebookChecklistRowResponse { Id = row.Id, ClientKey = row.ClientKey, Text = row.Text, IsDone = row.IsDone, SortOrder = row.SortOrder }).ToList(),
        Labels = item.Tags.Select(tag => new NotebookLabelResponse { Name = tag }).ToList()
    };
}
