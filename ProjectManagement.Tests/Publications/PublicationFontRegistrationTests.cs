using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ProjectManagement.Services.Publications;
using ProjectManagement.Utilities.Reporting;
using Xunit;

namespace ProjectManagement.Tests.Publications;

/// <summary>
/// QuestPDF's font collection belongs to the process. Several application hosts registering fonts
/// at once crashed the test process with an access violation (25 Dec 2026).
/// </summary>
public sealed class PublicationFontRegistrationTests
{
    [Fact]
    public async Task TheSameFont_IsAddedOnce_HoweverManyCallersAskAtOnce()
    {
        var path = Path.Combine(
            PublicationFontContract.InspectDmSans(FindRepository()).DirectoryPath!,
            PublicationFontContract.RequiredDmSansFiles[0]);
        var family = $"PRISM test {Guid.NewGuid():N}"; // not used by any other test

        var added = await Task.WhenAll(Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() => PublicationFontRegistration.Register(family, path))));

        Assert.Equal(1, added.Count(wasAdded => wasAdded));
    }

    [Fact]
    public void OnlyTheSharedRegistration_AddsFontsToQuestPdf()
    {
        var repository = FindRepository();
        // Every source folder, but not build output, packages or other checkouts (.claude/worktrees).
        static bool IsSource(string folder) =>
            !Path.GetFileName(folder).StartsWith('.')
            && Path.GetFileName(folder) is not ("bin" or "obj" or "node_modules" or "wwwroot");
        static IEnumerable<string> SourceFiles(string folder) =>
            Directory.EnumerateFiles(folder, "*.cs")
                .Concat(Directory.EnumerateDirectories(folder).Where(IsSource).SelectMany(SourceFiles));

        var callers = SourceFiles(repository)
            .Where(file => File.ReadAllText(file).Contains("FontManager." + "Register", StringComparison.Ordinal))
            .Select(Path.GetFileName);

        Assert.Equal(new[] { "PublicationFontRegistration.cs" }, callers);
    }

    private static string FindRepository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "ProjectManagement.csproj")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new DirectoryNotFoundException("The repository folder was not found.");
    }
}
