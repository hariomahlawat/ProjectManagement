using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using ProjectManagement.Controllers.Api;
using ProjectManagement.Services.Notebook;
using ProjectManagement.ViewModels.Notebook;

namespace ProjectManagement.Tests;

public sealed class NotebookConcurrencyTests
{
    [Fact]
    public async Task Notebook_filter_maps_stale_version_to_conflict_with_current_item()
    {
        // SECTION: API concurrency response regression guard
        var itemId = Guid.NewGuid();
        var currentVersion = Guid.NewGuid();
        var currentItem = new NotebookItemDetailVm
        {
            Id = itemId,
            Title = "Authoritative title",
            BodyMarkdown = "Authoritative body",
            ChecklistItems = [new NotebookChecklistItemVm { Id = 7, Text = "Row", IsDone = true }],
            Tags = ["Urgent"],
            Version = currentVersion
        };

        var filter = new NotebookApiExceptionFilter();
        var context = new ExceptionContext(
            new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()),
            [])
        {
            Exception = new NotebookConcurrencyException(
                itemId,
                Guid.NewGuid(),
                currentVersion,
                currentItem)
        };

        await filter.OnExceptionAsync(context);

        var result = Assert.IsType<ConflictObjectResult>(context.Result);
        Assert.True(context.ExceptionHandled);

        var json = JsonSerializer.Serialize(result.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal("notebook_concurrency_conflict", root.GetProperty("code").GetString());
        Assert.Equal(currentVersion.ToString("D"), root.GetProperty("currentVersion").GetString());

        var responseItem = root.GetProperty("currentItem");
        Assert.Equal(itemId, responseItem.GetProperty("id").GetGuid());
        Assert.Equal("Authoritative title", responseItem.GetProperty("title").GetString());
        Assert.Equal(currentVersion, responseItem.GetProperty("version").GetGuid());

        // The editor reads these names. With the server's own ("bodyMarkdown", "checklistItems",
        // "tags") it showed an empty note after a conflict, and the next key saved it empty.
        Assert.Equal("Authoritative body", responseItem.GetProperty("body").GetString());
        var row = Assert.Single(responseItem.GetProperty("checklistRows").EnumerateArray());
        Assert.Equal("Row", row.GetProperty("text").GetString());
        Assert.True(row.GetProperty("isDone").GetBoolean());
        Assert.Equal("Urgent", Assert.Single(responseItem.GetProperty("labels").EnumerateArray()).GetProperty("name").GetString());
    }
}
