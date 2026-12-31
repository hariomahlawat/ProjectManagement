using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ProjectManagement.Configuration;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure;

namespace ProjectManagement.Pages.Projects;

/// <summary>Where a project's own page leads after it was moved to Trash.</summary>
[Authorize]
public sealed class InTrashModel : PageModel
{
    private readonly ApplicationDbContext _db;
    private readonly ProjectRetentionOptions _retention;

    public InTrashModel(ApplicationDbContext db, IOptions<ProjectRetentionOptions> retention)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _retention = retention?.Value ?? throw new ArgumentNullException(nameof(retention));
    }

    public string ProjectName { get; private set; } = string.Empty;
    public string? Reason { get; private set; }
    public DateTimeOffset? MovedOn { get; private set; }
    public DateTimeOffset? KeptUntil => MovedOn?.AddDays(_retention.EffectiveTrashRetentionDays);

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct)
    {
        var project = await _db.Projects
            .AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => new { item.Name, item.IsDeleted, item.DeletedAt, item.DeleteReason, item.LeadPoUserId })
            .SingleOrDefaultAsync(ct);

        if (project is null || (project.IsDeleted && !TrashedProjectPageFilter.MaySeeTrashNotice(User, project.LeadPoUserId)))
        {
            return NotFound();
        }

        // Restored since: the project's own page is there again.
        if (!project.IsDeleted)
        {
            return RedirectToPage("/Projects/Overview", new { id });
        }

        ProjectName = project.Name;
        Reason = project.DeleteReason;
        MovedOn = project.DeletedAt;
        return Page();
    }
}
