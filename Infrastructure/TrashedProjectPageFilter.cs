using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;

namespace ProjectManagement.Infrastructure;

/// <summary>
/// A project in Trash is closed to reading and writing on every page under /Projects. Applied to
/// the folder in Program.cs, so a new project page is covered without a check of its own. The
/// people who look after the project are told where it went; everyone else gets "not found".
/// </summary>
public sealed class TrashedProjectPageFilter : IAsyncPageFilter
{
    public const string InTrashPage = "/Projects/InTrash";
    private const string OverviewPage = "/Projects/Overview";

    private readonly ApplicationDbContext _db;

    public TrashedProjectPageFilter(ApplicationDbContext db) =>
        _db = db ?? throw new ArgumentNullException(nameof(db));

    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var page = context.ActionDescriptor.ViewEnginePath;
        if (string.Equals(page, InTrashPage, StringComparison.OrdinalIgnoreCase) ||
            !TryGetProjectId(context.RouteData.Values, out var projectId))
        {
            await next();
            return;
        }

        var trashed = await _db.Projects
            .AsNoTracking()
            .Where(project => project.Id == projectId && project.IsDeleted)
            .Select(project => new { project.LeadPoUserId })
            .SingleOrDefaultAsync(context.HttpContext.RequestAborted);
        if (trashed is null)
        {
            await next();
            return;
        }

        // Only the page a person opens moves on. A script or an old form must not take the
        // redirected page for success.
        context.Result = string.Equals(page, OverviewPage, StringComparison.OrdinalIgnoreCase) &&
                         HttpMethods.IsGet(context.HttpContext.Request.Method) &&
                         MaySeeTrashNotice(context.HttpContext.User, trashed.LeadPoUserId)
            ? new RedirectToPageResult(InTrashPage, new { id = projectId })
            : new NotFoundResult();
    }

    public static bool MaySeeTrashNotice(ClaimsPrincipal user, string? leadPoUserId) =>
        user.IsInRole("Admin") || user.IsInRole("HoD") ||
        (!string.IsNullOrEmpty(leadPoUserId) &&
         string.Equals(user.FindFirstValue(ClaimTypes.NameIdentifier), leadPoUserId, StringComparison.OrdinalIgnoreCase));

    private static bool TryGetProjectId(RouteValueDictionary values, out int projectId)
    {
        var raw = values.TryGetValue("id", out var id) ? id
            : values.TryGetValue("projectId", out var other) ? other : null;
        return int.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture),
            NumberStyles.None, CultureInfo.InvariantCulture, out projectId);
    }
}
