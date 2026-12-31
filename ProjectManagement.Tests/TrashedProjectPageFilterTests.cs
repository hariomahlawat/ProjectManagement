using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure;
using ProjectManagement.Models;
using Xunit;

namespace ProjectManagement.Tests;

public sealed class TrashedProjectPageFilterTests
{
    [Theory]
    [InlineData("/Projects/Overview", "GET", "HoD", "hod", true)]
    [InlineData("/Projects/Overview", "GET", "Admin", "admin", true)]
    [InlineData("/Projects/Overview", "GET", "Project Officer", "po", true)]
    [InlineData("/Projects/Overview", "GET", "Project Officer", "other-po", false)]
    [InlineData("/Projects/Overview", "POST", "HoD", "hod", false)]
    [InlineData("/Projects/Procurement/Edit", "POST", "HoD", "hod", false)]
    [InlineData("/Projects/Documents/Index", "GET", "HoD", "hod", false)]
    public async Task TrashedProject_NeverReachesThePage(string page, string method, string role, string user, bool seesNotice)
    {
        var (result, ran) = await RunAsync(page, method, role, user, new() { ["id"] = "7" });

        Assert.False(ran);
        if (seesNotice)
        {
            Assert.Equal(TrashedProjectPageFilter.InTrashPage, Assert.IsType<RedirectToPageResult>(result).PageName);
        }
        else
        {
            Assert.IsType<NotFoundResult>(result);
        }
    }

    [Theory]
    [InlineData("/Projects/Overview", "id", "8")]
    [InlineData("/Projects/Remarks/Index", "projectId", "8")]
    [InlineData("/Projects/InTrash", "id", "7")]
    [InlineData("/Projects/Index", "page", "/Projects/Index")]
    public async Task OtherPages_AreLeftAlone(string page, string key, string value)
    {
        var (result, ran) = await RunAsync(page, "GET", "HoD", "hod", new() { [key] = value });

        Assert.True(ran);
        Assert.Null(result);
    }

    [Fact]
    public async Task RemarksRoute_UsesItsOwnParameterName()
    {
        var (result, _) = await RunAsync("/Projects/Remarks/Index", "GET", "HoD", "hod", new() { ["projectId"] = "7" });

        Assert.IsType<NotFoundResult>(result);
    }

    private static async Task<(IActionResult? Result, bool Ran)> RunAsync(
        string page, string method, string role, string user, RouteValueDictionary route)
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Projects.AddRange(
            new Project { Id = 7, Name = "In Trash", CreatedByUserId = "u", LeadPoUserId = "po", IsDeleted = true },
            new Project { Id = 8, Name = "Live", CreatedByUserId = "u" });
        await db.SaveChangesAsync();

        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, user), new Claim(ClaimTypes.Role, role) }, "test"))
        };
        http.Request.Method = method;
        var pageContext = new PageContext(new ActionContext(http, new RouteData(route),
            new CompiledPageActionDescriptor { ViewEnginePath = page }));
        var context = new PageHandlerExecutingContext(
            pageContext, new List<IFilterMetadata>(), null, new Dictionary<string, object?>(), new object());
        var ran = false;
        await new TrashedProjectPageFilter(db).OnPageHandlerExecutionAsync(context, () =>
        {
            ran = true;
            return Task.FromResult(new PageHandlerExecutedContext(pageContext, new List<IFilterMetadata>(), null, new object()));
        });
        return (context.Result, ran);
    }
}
