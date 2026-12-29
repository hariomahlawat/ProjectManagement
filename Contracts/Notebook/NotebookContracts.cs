using System.ComponentModel.DataAnnotations;
using ProjectManagement.Models;
using ProjectManagement.Services.Notebook;

namespace ProjectManagement.Contracts.Notebook;

// SECTION: Notebook API request contracts
public abstract class NotebookVersionedRequest
{
    [Required]
    public Guid Version { get; set; }
}

public sealed class CreateNotebookItemRequest
{
    [StringLength(NotebookLimits.TitleMaxLength)] public string? Title { get; set; }
    [StringLength(NotebookLimits.BodyMaxLength)] public string? Body { get; set; }
    public NotebookItemType Type { get; set; } = NotebookItemType.Note;
    public NotebookPriority Priority { get; set; } = NotebookPriority.Normal;
    public DateTimeOffset? ReminderAtUtc { get; set; }
    [StringLength(32)] public string? ColorKey { get; set; }
    public bool IsPinned { get; set; }
    [Required]
    public List<NotebookChecklistEditRow> ChecklistRows { get; set; } = [];
    [Required]
    public List<string> Labels { get; set; } = [];

    [Required]
    public Guid ClientRequestId { get; set; }
}

public sealed class UpdateNotebookItemRequest
{
    [Required]
    public Guid Version { get; set; }

    [StringLength(NotebookLimits.TitleMaxLength)] public string? Title { get; set; }
    [StringLength(NotebookLimits.BodyMaxLength)] public string? Body { get; set; }
    public NotebookPriority? Priority { get; set; }
    public DateTimeOffset? ReminderAtUtc { get; set; }
    [StringLength(32)] public string? ColorKey { get; set; }
    public List<NotebookChecklistEditRow>? ChecklistRows { get; set; }
    public List<string>? Labels { get; set; }
}


public sealed class UpdateNotebookChecklistRequest
{
    [Required]
    public Guid Version { get; set; }

    [StringLength(NotebookLimits.TitleMaxLength)]
    public string? Title { get; set; }

    [StringLength(NotebookLimits.BodyMaxLength)]
    public string? Body { get; set; }

    [Required]
    public List<NotebookChecklistEditRow> ChecklistRows { get; set; } = [];
}

public sealed class UpdateNotebookContentRequest
{
    [Required]
    public Guid Version { get; set; }

    [StringLength(NotebookLimits.TitleMaxLength)]
    public string? Title { get; set; }

    [StringLength(NotebookLimits.BodyMaxLength)]
    public string? Body { get; set; }
}

public sealed class SetNotebookPinRequest : NotebookVersionedRequest
{
    public bool IsPinned { get; set; }
}

public sealed class SetNotebookReminderRequest : NotebookVersionedRequest
{
    public DateTimeOffset? ReminderAtUtc { get; set; }
    public NotebookPriority Priority { get; set; } = NotebookPriority.Normal;
}

public sealed class SetNotebookColourRequest : NotebookVersionedRequest
{
    [StringLength(32)]
    public string? ColorKey { get; set; }
}

public sealed class SetNotebookLabelsRequest : NotebookVersionedRequest
{
    [Required]
    public List<string> Labels { get; set; } = [];
}



public sealed class CreateNotebookLabelRequest
{
    [Required, StringLength(NotebookLimits.LabelNameMaxLength)]
    public string Name { get; set; } = string.Empty;
}

public sealed class RenameNotebookLabelRequest
{
    [Required, StringLength(NotebookLimits.LabelNameMaxLength)]
    public string Name { get; set; } = string.Empty;
}

public sealed class ConvertNotebookItemRequest : NotebookVersionedRequest
{
    // Sent by Undo: the exact content the note had before it was converted.
    public NotebookConversionRestoreRequest? Restore { get; set; }
}

public sealed class NotebookConversionRestoreRequest
{
    public string? Body { get; set; }
    public List<NotebookChecklistEditRow>? ChecklistRows { get; set; }
}

public sealed class ArchiveNotebookItemRequest : NotebookVersionedRequest
{
}

public sealed class CompleteNotebookItemRequest : NotebookVersionedRequest
{
}

public sealed class ReopenNotebookItemRequest : NotebookVersionedRequest
{
}

public sealed class RestoreNotebookItemRequest : NotebookVersionedRequest
{
}

public sealed class DeleteNotebookItemRequest : NotebookVersionedRequest
{
}

public sealed class RestoreNotebookTrashItemRequest : NotebookVersionedRequest
{
}

public sealed class PermanentlyDeleteNotebookItemRequest : NotebookVersionedRequest
{
}


public sealed class ReorderNotebookItemsRequest
{
    [Required]
    public string Section { get; set; } = string.Empty;

    [Required]
    public List<ReorderNotebookItemRequest> Items { get; set; } = [];
}

public sealed class ReorderNotebookItemRequest : NotebookVersionedRequest
{
    public Guid Id { get; set; }
}

public sealed class ToggleChecklistItemRequest
{
    public bool IsDone { get; set; }

    [Required]
    public Guid Version { get; set; }
}

// SECTION: Notebook API response contracts
public sealed class NotebookChecklistRowResponse
{
    public int Id { get; set; }
    public string? ClientKey { get; set; }
    public string Text { get; set; } = string.Empty;
    public bool IsDone { get; set; }
    public int SortOrder { get; set; }
}

public sealed class NotebookLabelResponse
{
    public string Name { get; set; } = string.Empty;
}

public sealed class NotebookLabelSummaryResponse
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Count { get; set; }
}

public sealed class NotebookLabelsMutationResponse
{
    public NotebookLabelSummaryResponse? Label { get; set; }
    public List<NotebookLabelSummaryResponse> Labels { get; set; } = [];
    public List<Guid> AffectedItemIds { get; set; } = [];
}

public sealed class NotebookItemResponse
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Body { get; set; }
    public NotebookItemType Type { get; set; }
    public NotebookItemStatus Status { get; set; }
    public NotebookPriority Priority { get; set; }
    public bool IsPinned { get; set; }
    public string? ColorKey { get; set; }
    public DateTimeOffset? ReminderAtUtc { get; set; }
    public string? ReminderDisplay { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; set; }
    public List<NotebookChecklistRowResponse> ChecklistRows { get; set; } = [];
    public List<NotebookLabelResponse> Labels { get; set; } = [];
    public Guid Version { get; set; }
    public string OwnerId { get; set; } = string.Empty;
    public string OwnerDisplayName { get; set; } = string.Empty;
    public string AccessLevel { get; set; } = "Owner";
    public bool IsShared { get; set; }
    public bool CanEditContent { get; set; }
    public bool CanToggleChecklist { get; set; }
    public bool CanManageMetadata { get; set; }
    public bool CanManageLifecycle { get; set; }
    public bool CanManageCollaborators { get; set; }
    public bool CanDuplicate { get; set; }
    public bool CanLeave { get; set; }
    public List<NotebookCollaboratorResponse> Collaborators { get; set; } = [];
}


// SECTION: Notebook composite mutation responses
public sealed class NotebookCountsResponse
{
    public int Home { get; init; }
    public int Today { get; init; }
    public int Overdue { get; init; }
    public int Reminders { get; init; }
    public int Shared { get; init; }
    public int Labels { get; init; }
    public int Archive { get; init; }
    public int Completed { get; init; }
    public int Trash { get; init; }
    public int Pinned { get; init; }
    public int Others { get; init; }
}

public sealed class NotebookMutationResponse
{
    public NotebookItemResponse? Item { get; init; }

    public Guid? RemovedItemId { get; init; }

    public string? CardHtml { get; init; }

    public NotebookCountsResponse? Counts { get; init; }
}


// SECTION: Notebook collaboration contracts
public sealed class AddNotebookCollaboratorRequest : NotebookVersionedRequest
{
    [Required]
    public string UserId { get; set; } = string.Empty;

    public NotebookCollaborationRole Role { get; set; } = NotebookCollaborationRole.Viewer;
}

public sealed class UpdateNotebookCollaboratorRoleRequest : NotebookVersionedRequest
{
    public NotebookCollaborationRole Role { get; set; } = NotebookCollaborationRole.Viewer;
}

public sealed class RemoveNotebookCollaboratorRequest : NotebookVersionedRequest
{
}

public sealed class NotebookCollaboratorResponse
{
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Initials { get; set; } = string.Empty;
    public NotebookCollaborationRole Role { get; set; }
    public bool IsOwner { get; set; }
}

public sealed class NotebookCollaboratorSearchResponse
{
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Initials { get; set; } = string.Empty;
}
