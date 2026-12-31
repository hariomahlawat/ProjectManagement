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
            ProjectIds(context) is not { Count: > 0 } projectIds)
        {
            await next();
            return;
        }

        var trashed = await _db.Projects
            .AsNoTracking()
            .Where(project => projectIds.Contains(project.Id) && project.IsDeleted)
            .Select(project => new { project.Id, project.LeadPoUserId })
            .FirstOrDefaultAsync(context.HttpContext.RequestAborted);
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
            ? new RedirectToPageResult(InTrashPage, new { id = trashed.Id })
            : new NotFoundResult();
    }

    public static bool MaySeeTrashNotice(ClaimsPrincipal user, string? leadPoUserId) =>
        user.IsInRole("Admin") || user.IsInRole("HoD") ||
        (!string.IsNullOrEmpty(leadPoUserId) &&
         string.Equals(user.FindFirstValue(ClaimTypes.NameIdentifier), leadPoUserId, StringComparison.OrdinalIgnoreCase));

    // What the page was given counts as well as the address: some pages take ?id=7, and a posted
    // field can differ from the route. Under /Projects an int "id" is always a project; other
    // records have their own names or, like ARPP issues, a long id.
    private static List<int> ProjectIds(PageHandlerExecutingContext context)
    {
        var ids = new List<int>();
        foreach (var name in new[] { "id", "projectId" })
        {
            if (context.HandlerArguments.TryGetValue(name, out var bound) && bound is int argument)
            {
                ids.Add(argument);
            }

            if (context.RouteData.Values.TryGetValue(name, out var raw) &&
                int.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture),
                    NumberStyles.Integer, CultureInfo.InvariantCulture, out var routed))
            {
                ids.Add(routed);
            }
        }

        return ids;
    }
}
