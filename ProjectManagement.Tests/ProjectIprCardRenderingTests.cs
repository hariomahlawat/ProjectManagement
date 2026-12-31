using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using ProjectManagement.Application.Ipr;
using ProjectManagement.Infrastructure.Data;
using ProjectManagement.Tests.Infrastructure;
using Xunit;

namespace ProjectManagement.Tests;

/// <summary>The "Patents and copyrights" card on the project page.</summary>
public sealed class ProjectIprCardRenderingTests
{
    private static readonly IServiceProvider Services = BuildServiceProvider();

    [Fact]
    public async Task WithoutRecords_ThereIsNoCard()
        => Assert.Equal(string.Empty, (await RenderAsync()).Trim());

    [Fact]
    public async Task EachRecordShowsItsPositionItsLinkAndItsPdfs()
    {
        var html = await RenderAsync(
            Row(5, IprType.Patent, IprStatus.Filed, "Demo patent", 51),
            Row(6, IprType.Patent, IprStatus.Granted, "Demo granted", 61, 62),
            Row(7, IprType.Copyright, IprStatus.Granted, null));

        Assert.Contains("aria-label=\"3 records\"", html, StringComparison.Ordinal);
        Assert.Contains("Patent · Pending", html, StringComparison.Ordinal);
        Assert.Contains("Patent · Granted", html, StringComparison.Ordinal);
        Assert.Contains("Copyright · Registered", html, StringComparison.Ordinal);
        // Without a title the filing number stands in.
        Assert.Contains("<strong title=\"IPR-7\">IPR-7</strong>", html, StringComparison.Ordinal);
        foreach (var id in new[] { 5, 6, 7 })
        {
            Assert.Contains($"selectedRecordId={id}", html, StringComparison.OrdinalIgnoreCase);
        }

        // One file opens at once, several are a menu, none gives no button.
        Assert.Contains("aria-label=\"Open PDF of Demo patent\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"2 PDFs of Demo granted\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("of IPR-7\"", html, StringComparison.Ordinal);
        foreach (var file in new[] { 51, 61, 62 })
        {
            Assert.Contains($"attachmentId={file}", html, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static IprListRowDto Row(int id, IprType type, IprStatus status, string? title, params int[] files) => new(
        id, $"IPR-{id}", title, type, status, DateTimeOffset.UtcNow, null, null, 1, "Demo project", files.Length,
        files.Select(file => new IprListAttachmentDto(file, $"demo-{file}.pdf", 1024, "Demo user", DateTimeOffset.UtcNow)).ToList(),
        null);

    private static async Task<string> RenderAsync(params IprListRowDto[] rows)
    {
        using var scope = Services.CreateScope();
        var provider = scope.ServiceProvider;
        var httpContext = new DefaultHttpContext { RequestServices = provider };
        RazorPageTestRouting.EnableEndpointRouting(httpContext);
        var routeData = new RouteData();
        routeData.Values["page"] = "/Projects/Overview";
        var descriptor = new PageActionDescriptor
        {
            ViewEnginePath = "/Projects/Overview",
            RelativePath = "/Pages/Projects/Overview.cshtml"
        };
        descriptor.RouteValues["page"] = "/Projects/Overview";
        var actionContext = new ActionContext(httpContext, routeData, descriptor);

        var view = provider.GetRequiredService<IRazorViewEngine>()
            .GetView(executingFilePath: null, viewPath: "/Pages/Projects/_ProjectIprCard.cshtml", isMainPage: false).View
            ?? throw new InvalidOperationException("The project's IPR card was not found.");
        await using var writer = new StringWriter();
        var viewData = new ViewDataDictionary<IReadOnlyList<IprListRowDto>>(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        {
            Model = rows
        };
        var tempData = new TempDataDictionary(httpContext, provider.GetRequiredService<ITempDataProvider>());
        await view.RenderAsync(new ViewContext(actionContext, view, viewData, tempData, writer, new HtmlHelperOptions()));
        return WebUtility.HtmlDecode(writer.ToString());
    }

    private static IServiceProvider BuildServiceProvider()
    {
        // SECTION: Minimal MVC services required to render Razor Pages in tests.
        var contentRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var webRoot = Path.Combine(contentRoot, "wwwroot");
        var environment = new TestWebHostEnvironment
        {
            ApplicationName = typeof(Program).Assembly.GetName().Name!,
            ContentRootPath = contentRoot,
            WebRootPath = webRoot,
            ContentRootFileProvider = new PhysicalFileProvider(contentRoot),
            WebRootFileProvider = Directory.Exists(webRoot) ? new PhysicalFileProvider(webRoot) : new NullFileProvider(),
            EnvironmentName = Environments.Development
        };

        var services = new ServiceCollection();
        var diagnosticListener = new DiagnosticListener("Microsoft.AspNetCore");
        services.AddSingleton<DiagnosticListener>(diagnosticListener);
        services.AddSingleton<DiagnosticSource>(diagnosticListener);
        services.AddSingleton<IWebHostEnvironment>(environment);
        services.AddSingleton<IHostEnvironment>(environment);
        services.AddLogging();
        services.AddRouting();
        services.AddRazorPages();
        services.AddControllersWithViews();
        RazorPageTestRouting.AddPageEndpoints(services);
        return services.BuildServiceProvider();
    }

    private sealed class TestWebHostEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
