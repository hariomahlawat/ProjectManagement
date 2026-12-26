using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using ProjectManagement.Areas.Common.Pages.Search;
using ProjectManagement.Data;
using ProjectManagement.Features.MediaLibrary.Domain;
using ProjectManagement.Features.MediaLibrary.Services;
using ProjectManagement.Services.SearchV2.Models;
using ProjectManagement.Services.SearchV2.Query;
using Xunit;

namespace ProjectManagement.Tests.Search;

/// <summary>Photos on the Search page: a row on the first page of All, and a tab of their own.</summary>
public sealed class SearchPagePhotosTests
{
    [Fact]
    public async Task All_ShowsARowOfPhotos_BesideTheResults()
    {
        var photos = new StubPhotos(Found(12, 8));
        var page = await RunAsync(photos, page => { });

        Assert.Equal(8, page.Photos.Count);
        Assert.Equal(12, page.PhotoTotal);
        Assert.Equal(1, page.Search.FilteredHits);
        Assert.Single(page.Search.Results);
        Assert.Equal(8, photos.Asked!.PageSize);
    }

    [Fact]
    public async Task OnlyPhotosMatch_WhenNoRecordDoes()
    {
        Assert.True((await RunAsync(new StubPhotos(Found(12, 8)), page => { }, new FixedGateway(hits: 0))).OnlyPhotosMatch);
        Assert.False((await RunAsync(new StubPhotos(Found(12, 8)), page => { })).OnlyPhotosMatch);
        Assert.False((await RunAsync(new StubPhotos(Found(0, 0)), page => { }, new FixedGateway(hits: 0))).OnlyPhotosMatch);
    }

    [Fact]
    public async Task AnotherTab_AndLaterPages_ShowOnlyTheCount()
    {
        foreach (var change in new Action<IndexModel>[] { page => page.Category = ["Projects"], page => page.Cursor = "next" })
        {
            var page = await RunAsync(new StubPhotos(Found(12, 8)), change);
            Assert.Empty(page.Photos);
            Assert.Equal(12, page.PhotoTotal);
        }
    }

    [Fact]
    public async Task PhotosTab_ShowsPhotosAsTheResults_AndStillAsksForTheOtherTabsCounts()
    {
        var photos = new StubPhotos(Found(90, 40, hasMore: true));
        var gateway = new FixedGateway();
        var page = await RunAsync(photos, page =>
        {
            page.Category = ["Photos"];
            page.PhotoPage = 2;
            page.Project = [7];
        }, gateway);

        Assert.True(page.IsPhotosTab);
        Assert.Equal(40, page.Photos.Count);
        Assert.True(page.HasMorePhotos);
        Assert.Equal(90, page.Search.FilteredHits);
        Assert.Empty(page.Search.Results);
        Assert.Equal((2, 40), (photos.Asked!.Page, photos.Asked.PageSize));
        Assert.Equal([7], photos.Asked.ProjectIds);
        // "Photos" is not a category of the index: asking for it would empty every other count.
        Assert.Null(gateway.LastRequest!.Categories);
        Assert.Equal("Projects", Assert.Single(page.Search.Facets.Categories).Value);
        Assert.Equal("7", Assert.Single(page.Search.Facets.Projects).Value);
    }

    // A photo has no source, status, file type or stage, so with such a filter none is offered.
    [Fact]
    public async Task FiltersPhotosDoNotHave_LeaveThemOut()
    {
        foreach (var change in new Action<IndexModel>[]
                 {
                     page => page.Source = ["IPR"], page => page.Status = ["Active"],
                     page => page.FileType = ["PDF"], page => page.Stage = ["AON"]
                 })
        {
            var photos = new StubPhotos(Found(12, 8));
            var page = await RunAsync(photos, change);
            Assert.Null(photos.Asked);
            Assert.Null(page.PhotoTotal);
            Assert.Single(page.Search.Results);
        }
    }

    [Fact]
    public async Task PhotosThatCannotBeSearched_NeverTakeTheOtherResultsDown()
    {
        var all = await RunAsync(new StubPhotos(null), page => { });
        Assert.Empty(all.Photos);
        Assert.Single(all.Search.Results);
        Assert.False(all.Search.IsUnavailable);
        Assert.True(all.PhotosFailed);

        // On their own tab the reader is told, not shown "No photos".
        var tab = await RunAsync(new StubPhotos(null), page => page.Category = ["Photos"]);
        Assert.True(tab.Search.IsUnavailable);
        Assert.False(tab.PhotosOff);
    }

    [Fact]
    public async Task WithThePhotoLibrarySwitchedOff_AnOldPhotosLinkSaysSo_NotTryAgain()
    {
        var tab = await RunAsync(new StubPhotos(null, isOn: false), page => page.Category = ["Photos"]);
        Assert.True(tab.PhotosOff);
        Assert.False(tab.Search.IsUnavailable);

        var all = await RunAsync(new StubPhotos(null, isOn: false), page => { });
        Assert.False(all.PhotosOff);
        Assert.False(all.PhotosFailed);
    }

    // Razor writes a null data attribute as an empty one: the row's photos were taken for
    // numbered results, and a click on one was refused.
    [Fact]
    public async Task OnlyAPhotoInTheGrid_IsMarkedAsAResult_AndBothSendTheirClick()
    {
        var photo = new SearchPhotoTile(5, "asset-9", "/t", "/d", null, null, "/r", "Kestrel", "Project", "1 Jan 2026", null);
        var row = await RenderTileAsync((photo, false));
        var grid = await RenderTileAsync((photo, true));

        Assert.DoesNotContain("data-search-hit", row);
        Assert.DoesNotContain("data-search-result", row);
        Assert.Contains("data-search-photo", row);
        Assert.Contains("data-search-hit", grid);
        Assert.Contains("data-search-result", grid);
        Assert.All(new[] { row, grid }, html =>
        {
            Assert.Contains("data-search-entity-type=\"Photo\"", html);
            Assert.Contains("data-search-entity-key=\"asset-9\"", html);
            Assert.Contains("data-search-rank=\"5\"", html);
            Assert.Contains("data-search-source=\"Photos\"", html);
        });
    }

    // Without a tick box the next Apply dropped the filter without a word.
    [Fact]
    public async Task AppliedFiltersThatMatchNothing_StayInTheFilterPanel()
    {
        var page = await RunAsync(new StubPhotos(null), page =>
        {
            page.Source = ["IPR"];
            page.Project = [7, 9];
            page.Status = [" ", "Active"];
        });

        Assert.Equal(("IPR", 0L), (page.Search.Facets.Sources[0].Value, page.Search.Facets.Sources[0].Count));
        Assert.Equal(["Project 7", "Project 9"], page.Search.Facets.Projects.Select(facet => facet.Label));
        Assert.Equal(["Active"], page.Search.Facets.Statuses.Select(facet => facet.Value));
        Assert.Empty(page.Search.Facets.Stages);
    }

    private static SearchPhotoResult Found(int total, int count, bool hasMore = false) => new(
        total,
        Enumerable.Range(1, count).Select(id => new SearchPhoto(id, new MediaLibraryQueryItem(
            id, Guid.Empty, MediaAssetOrigin.ActivityPhoto, MediaAssetKind.Photo, MediaClassification.Unknown,
            $"activity-photo:{id}", "3", "activity:3", "activity:3", "Kestrel demo", "Inspections", "Activity",
            "Kestrel demo", null, null, Guid.Empty, "a.jpg", 1, DateTimeOffset.UnixEpoch, 4, 3, null, false, 0, 1, null, [], 0, []))).ToArray(),
        hasMore,
        [new SearchFacetValue("7", total, "Kestrel")]);

    private static async Task<IndexModel> RunAsync(StubPhotos photos, Action<IndexModel> change, FixedGateway? gateway = null)
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var page = new IndexModel(gateway ?? new FixedGateway(), new TestEnvironment(), new DenyAll(), db, photos)
        {
            Q = "kestrel",
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity("Test")) } },
            Url = new PlainUrlHelper()
        };
        change(page);
        await page.OnGetAsync(CancellationToken.None);
        return page;
    }

    private static async Task<string> RenderTileAsync((SearchPhotoTile Photo, bool InGrid) model)
    {
        var environment = new TestEnvironment { ApplicationName = typeof(IndexModel).Assembly.GetName().Name! };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IWebHostEnvironment>(environment);
        services.AddSingleton<IHostEnvironment>(environment);
        services.AddSingleton(new System.Diagnostics.DiagnosticListener("tests"));
        services.AddSingleton<System.Diagnostics.DiagnosticSource>(provider => provider.GetRequiredService<System.Diagnostics.DiagnosticListener>());
        services.AddRazorPages().AddApplicationPart(typeof(IndexModel).Assembly);
        await using var provider = services.BuildServiceProvider();
        var action = new ActionContext(new DefaultHttpContext { RequestServices = provider }, new RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var view = provider.GetRequiredService<IRazorViewEngine>().GetView(null, "/Areas/Common/Pages/Search/_PhotoTile.cshtml", isMainPage: false).View!;
        await using var writer = new StringWriter();
        var data = new ViewDataDictionary<(SearchPhotoTile, bool)>(new EmptyModelMetadataProvider(), new ModelStateDictionary()) { Model = model };
        await view.RenderAsync(new ViewContext(
            action, view, data, new TempDataDictionary(action.HttpContext, provider.GetRequiredService<ITempDataProvider>()), writer, new HtmlHelperOptions()));
        return writer.ToString();
    }

    private sealed class StubPhotos(SearchPhotoResult? result, bool isOn = true) : ISearchPhotoService
    {
        public SearchPhotoRequest? Asked { get; private set; }

        public Task<SearchPhotoWords?> ReadWordsAsync(string? query, CancellationToken cancellationToken)
            => Task.FromResult(isOn ? new SearchPhotoWords("'kestrel'", "'kestrel'", string.Empty) : null);

        public Task<SearchPhotoResult?> FindAsync(SearchPhotoRequest request, CancellationToken cancellationToken)
        {
            Asked = request;
            return Task.FromResult(result);
        }
    }

    private sealed class FixedGateway(int hits = 1) : ISearchGateway
    {
        public SearchRequest? LastRequest { get; private set; }

        public Task<SearchGatewayResponse> SearchAsync(SearchRequest request, ClaimsPrincipal user, CancellationToken cancellationToken)
        {
            LastRequest = request;
            var hit = new SearchResult(
                1, "ProjectTot", "3", "Project", "3", null, "ToT", "Trackers", "Kestrel", Array.Empty<SearchTextSegment>(),
                null, "/x", null, Array.Empty<SearchTextSegment>(), null, null, null, null, 1, 1, Array.Empty<SearchRelatedResult>(), null);
            return Task.FromResult(SearchGatewayResponse.Empty(request.Query) with
            {
                Results = hits == 0 ? [] : [hit],
                TotalHits = hits,
                FilteredHits = hits,
                Facets = SearchFacets.Empty with { Categories = [new SearchFacetValue("Projects", 1)], DetailedLoaded = true }
            });
        }

        public Task<IReadOnlyList<SearchSuggestion>> SuggestAsync(string query, ClaimsPrincipal user, int? limit, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<SearchSuggestion>>(Array.Empty<SearchSuggestion>());

        public Task LogClickAsync(string query, string entityType, string entityKey, int rank, string sourceModule, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class PlainUrlHelper : IUrlHelper
    {
        public ActionContext ActionContext { get; } = new(new DefaultHttpContext(), new RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        public string? Action(UrlActionContext actionContext) => null;
        public string? Content(string? contentPath) => contentPath;
        public bool IsLocalUrl(string? url) => true;
        public string? Link(string? routeName, object? values) => null;
        public string? RouteUrl(UrlRouteContext routeContext) => "/page";
    }

    private sealed class DenyAll : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements)
            => Task.FromResult(AuthorizationResult.Failed());

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
            => Task.FromResult(AuthorizationResult.Failed());
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

/// <summary>For the page tests that are not about photos.</summary>
internal sealed class NoPhotos : ISearchPhotoService
{
    public static readonly NoPhotos Instance = new();

    public Task<SearchPhotoWords?> ReadWordsAsync(string? query, CancellationToken cancellationToken)
        => Task.FromResult<SearchPhotoWords?>(null);

    public Task<SearchPhotoResult?> FindAsync(SearchPhotoRequest request, CancellationToken cancellationToken)
        => Task.FromResult<SearchPhotoResult?>(null);
}
