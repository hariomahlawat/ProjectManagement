using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Configuration;
using ProjectManagement.Infrastructure;
using ProjectManagement.Services;
using ProjectManagement.Services.ActionTasks;
using ProjectManagement.Services.Chat;
using Xunit;

namespace ProjectManagement.Tests;

/// <summary>
/// IIS answers some requests on its own, before the application sees them. These tests keep
/// web.config above what the modules send and accept.
/// </summary>
public sealed class WebConfigContractTests
{
    [Theory]
    [InlineData("appsettings.json")]
    [InlineData("appsettings.Production.json")]
    public void UploadLimit_IsAboveWhatTheApplicationAccepts(string settingsFile)
    {
        var accepted = UploadRequestLimitResolver.Resolve(Settings(settingsFile));

        Assert.True(Limit("maxAllowedContentLength") > accepted);
    }

    [Theory]
    [InlineData("appsettings.json")]
    [InlineData("appsettings.Production.json")]
    public void SocialMediaPhotoBatch_FitsInOneRequest(string settingsFile)
    {
        var settings = Settings(settingsFile);
        var options = settings.GetSection("ProjectOfficeReports:SocialMediaPhotos").Get<SocialMediaPhotoOptions>()!;

        Assert.True(options.MaxBatchSizeBytes >= options.MaxFileSizeBytes);
        Assert.True(options.MaxBatchSizeBytes < UploadRequestLimitResolver.Resolve(settings));
        Assert.Equal(new SocialMediaPhotoOptions().MaxBatchSizeBytes, options.MaxBatchSizeBytes);
    }

    [Theory]
    [InlineData("appsettings.json")]
    [InlineData("appsettings.Production.json")]
    public void FilesOfOneForm_FitInOneRequest(string settingsFile)
    {
        var settings = Settings(settingsFile);
        var accepted = UploadRequestLimitResolver.Resolve(settings);
        var documents = settings.GetSection("ProjectDocuments").Get<ProjectDocumentOptions>()!;

        Assert.NotNull(settings["ProjectDocuments:MaxBatchSizeMb"]);
        Assert.Equal(new ProjectDocumentOptions().MaxBatchSizeMb, documents.MaxBatchSizeMb);
        Assert.True(documents.MaxBatchSizeMb >= documents.MaxSizeMb);
        Assert.True(documents.MaxBatchSizeMb * 1024L * 1024L < accepted);
        Assert.True(ActionTaskCollaborationService.MaxTotalFileSizeBytes < accepted);
        Assert.True(ProjectCommentService.MaxTotalAttachmentSizeBytes < accepted);
    }

    [Theory]
    [InlineData(null, 208)]
    [InlineData("100", 208)]
    [InlineData("230", 238)]
    public void RequestLimit_CoversTheFixedTotalsAndTheDocumentSetting(string? documentBatch, long expectedMegabytes)
    {
        // An older settings file without the new key, and with the other limits lowered.
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ProjectVideos:MaxFileSizeBytes"] = "104857600",
            ["ProjectDocuments:MaxBatchSizeMb"] = documentBatch
        }).Build();

        Assert.Equal(expectedMegabytes * 1024 * 1024, UploadRequestLimitResolver.Resolve(settings));
    }

    [Fact]
    public void QueryStringLimit_HoldsTheLongestRequestsPrismSends()
    {
        // Chat catch-up asks about this many messages at once, each number up to ten digits and a comma.
        var chatCatchUp = "ids=".Length + ChatService.MaxStateCheck * 11;
        // Review people in selected photos; photos-library.js sends at most this many.
        var photoSelection = 250 * "&AssetIds=1234567890".Length + 200;

        Assert.True(Limit("maxQueryString") >= Math.Max(chatCatchUp, photoSelection));
        // HTTP.sys refuses a request line and headers over 16 KB together; leave room for the cookie.
        Assert.True(Limit("maxQueryString") <= 8192);
    }

    [Fact]
    public void ModulesSection_IsAbsent()
    {
        // Windows Server locks this section unless the ASP.NET role feature is installed;
        // IIS then answers every request with 500.19.
        Assert.Null(WebServer().Element("modules"));
    }

    [Fact]
    public void Application_RunsInProcess_WithTimeToStartAndStop()
    {
        var module = WebServer().Element("aspNetCore")!;

        Assert.Equal("inprocess", (string?)module.Attribute("hostingModel"));
        Assert.Equal(3600, (int)module.Attribute("startupTimeLimit")!);
        Assert.Equal(45, (int)module.Attribute("shutdownTimeLimit")!);
    }

    private static long Limit(string name)
        => (long)WebServer().Element("security")!.Element("requestFiltering")!.Element("requestLimits")!.Attribute(name)!;

    private static XElement WebServer()
        => XDocument.Load(Path.Combine(RepositoryRoot(), "web.config")).Descendants("system.webServer").Single();

    private static IConfiguration Settings(string file)
        => new ConfigurationBuilder().AddJsonFile(Path.Combine(RepositoryRoot(), file)).Build();

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ProjectManagement.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
