using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Remarks;
using ProjectManagement.Services;
using ProjectManagement.Tests.Fakes;
using ProjectManagement.Utilities.PartialDates;
using ProjectManagement.Utilities.Reporting;
using Xunit;

namespace ProjectManagement.Tests;

public sealed class ProjectTotExportServiceTests
{
    [Fact]
    public async Task ExportAsync_InvalidDateRange_ReturnsFailure()
    {
        await using var context = CreateContext();
        var trackerService = new ProjectTotTrackerReadService(context);
        var workbookBuilder = new RecordingProjectTotWorkbookBuilder();
        var clock = FakeClock.AtUtc(new DateTimeOffset(2024, 5, 1, 8, 0, 0, TimeSpan.Zero));
        var service = new ProjectTotExportService(trackerService, workbookBuilder, clock);

        var request = new ProjectTotExportRequest(
            TotStatus: null,
            StartedFrom: new DateOnly(2024, 5, 10),
            StartedTo: new DateOnly(2024, 5, 1),
            CompletedFrom: null,
            CompletedTo: null,
            SearchTerm: null,
            RequestedByUserId: "user-1");

        var result = await service.ExportAsync(request, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Null(result.File);
        Assert.NotEmpty(result.Errors);
        Assert.Null(workbookBuilder.Context);
    }

    [Fact]
    public async Task ExportAsync_WithFilters_ReturnsWorkbookWithFilteredRows()
    {
        await using var context = CreateContext();
        context.Projects.AddRange(
            new Project
            {
                Id = 10,
                Name = "Project Helios",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                Tot = new ProjectTot
                {
                    ProjectId = 10,
                    Status = ProjectTotStatus.Completed,
                    StartedOn = new DateOnly(2024, 1, 10),
                    StartDatePrecision = PartialDatePrecision.Day,
                    CompletedOn = new DateOnly(2024, 2, 15),
                    CompletionDatePrecision = PartialDatePrecision.Day,
                    LastApprovedByUserId = "hod-1",
                    LastApprovedOnUtc = new DateTime(2024, 2, 20, 6, 0, 0, DateTimeKind.Utc)
                },
                TotRequest = new ProjectTotRequest
                {
                    ProjectId = 10,
                    ProposedStatus = ProjectTotStatus.Completed,
                    ProposedStartDatePrecision = PartialDatePrecision.None,
                    ProposedCompletionDatePrecision = PartialDatePrecision.None,
                    DecisionState = ProjectTotRequestDecisionState.Pending,
                    SubmittedByUserId = "po-1",
                    SubmittedOnUtc = new DateTime(2024, 2, 22, 8, 0, 0, DateTimeKind.Utc)
                }
            },
            new Project
            {
                Id = 11,
                Name = "Project Iris",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                Tot = new ProjectTot
                {
                    ProjectId = 11,
                    Status = ProjectTotStatus.Completed,
                    StartedOn = new DateOnly(2023, 12, 1),
                    StartDatePrecision = PartialDatePrecision.Day,
                    CompletedOn = new DateOnly(2024, 1, 5),
                    CompletionDatePrecision = PartialDatePrecision.Day
                },
                TotRequest = new ProjectTotRequest
                {
                    ProjectId = 11,
                    ProposedStatus = ProjectTotStatus.Completed,
                    ProposedStartDatePrecision = PartialDatePrecision.None,
                    ProposedCompletionDatePrecision = PartialDatePrecision.None,
                    DecisionState = ProjectTotRequestDecisionState.Approved,
                    SubmittedByUserId = "po-2",
                    SubmittedOnUtc = new DateTime(2024, 1, 6, 8, 0, 0, DateTimeKind.Utc),
                    DecidedByUserId = "hod-2",
                    DecidedOnUtc = new DateTime(2024, 1, 7, 9, 0, 0, DateTimeKind.Utc)
                }
            });

        await context.SaveChangesAsync();

        var trackerService = new ProjectTotTrackerReadService(context);
        var workbookBuilder = new RecordingProjectTotWorkbookBuilder();
        var clock = FakeClock.AtUtc(new DateTimeOffset(2024, 5, 1, 8, 0, 0, TimeSpan.Zero));
        var service = new ProjectTotExportService(trackerService, workbookBuilder, clock);

        var request = new ProjectTotExportRequest(
            TotStatus: ProjectTotStatus.Completed,
            StartedFrom: null,
            StartedTo: null,
            CompletedFrom: new DateOnly(2024, 2, 1),
            CompletedTo: new DateOnly(2024, 2, 28),
            SearchTerm: " Helios ",
            RequestedByUserId: "export-user");

        var result = await service.ExportAsync(request, CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.File);
        var file = result.File!;
        Assert.Equal("tot-export-20240501T080000Z.xlsx", file.FileName);
        Assert.Equal(ProjectTotExportFile.ExcelContentType, file.ContentType);
        Assert.Equal(workbookBuilder.Payload, file.Content);

        var contextSnapshot = workbookBuilder.Context;
        Assert.NotNull(contextSnapshot);
        Assert.Equal(new DateOnly(2024, 2, 1), contextSnapshot!.Filter.CompletedFrom);
        Assert.Equal(new DateOnly(2024, 2, 28), contextSnapshot.Filter.CompletedTo);
        Assert.False(contextSnapshot.Filter.OnlyPendingRequests);
        Assert.Null(contextSnapshot.Filter.RequestState);
        Assert.Equal("Helios", contextSnapshot.Filter.SearchTerm);
        var row = Assert.Single(contextSnapshot.Rows);
        Assert.Equal(10, row.ProjectId);
    }

    [Fact]
    public async Task ExportAsync_CarriesRequestAndScopeFilters()
    {
        await using var context = CreateContext();
        context.Projects.AddRange(
            new Project
            {
                Id = 20,
                Name = "Pending one",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                Tot = new ProjectTot { ProjectId = 20, Status = ProjectTotStatus.InProgress, StartedOn = new DateOnly(2024, 1, 1), StartDatePrecision = PartialDatePrecision.Year },
                TotRequest = new ProjectTotRequest
                {
                    ProjectId = 20,
                    ProposedStatus = ProjectTotStatus.Completed,
                    DecisionState = ProjectTotRequestDecisionState.Pending,
                    SubmittedByUserId = "po-1",
                    SubmittedOnUtc = new DateTime(2024, 2, 22, 8, 0, 0, DateTimeKind.Utc)
                }
            },
            new Project
            {
                Id = 21,
                Name = "Not required pending",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                Tot = new ProjectTot { ProjectId = 21, Status = ProjectTotStatus.NotRequired },
                TotRequest = new ProjectTotRequest
                {
                    ProjectId = 21,
                    ProposedStatus = ProjectTotStatus.NotStarted,
                    DecisionState = ProjectTotRequestDecisionState.Pending,
                    SubmittedByUserId = "po-1",
                    SubmittedOnUtc = new DateTime(2024, 2, 22, 8, 0, 0, DateTimeKind.Utc)
                }
            },
            new Project
            {
                Id = 22,
                Name = "No request",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                Tot = new ProjectTot { ProjectId = 22, Status = ProjectTotStatus.InProgress, StartedOn = new DateOnly(2024, 1, 1), StartDatePrecision = PartialDatePrecision.Year }
            });
        await context.SaveChangesAsync();

        var workbookBuilder = new RecordingProjectTotWorkbookBuilder();
        var service = new ProjectTotExportService(
            new ProjectTotTrackerReadService(context),
            workbookBuilder,
            FakeClock.AtUtc(new DateTimeOffset(2024, 5, 1, 8, 0, 0, TimeSpan.Zero)));

        var request = new ProjectTotExportRequest(
            TotStatus: null,
            StartedFrom: null,
            StartedTo: null,
            CompletedFrom: null,
            CompletedTo: null,
            SearchTerm: null,
            RequestedByUserId: "export-user",
            RequestState: ProjectTotRequestDecisionState.Approved,
            OnlyPendingRequests: true,
            RequiresTotOnly: true,
            MetCompletedOnly: false);

        var result = await service.ExportAsync(request, CancellationToken.None);

        Assert.True(result.Success);
        var filter = workbookBuilder.Context!.Filter;
        Assert.True(filter.OnlyPendingRequests);
        Assert.Null(filter.RequestState);
        Assert.True(filter.RequiresTotOnly);
        var row = Assert.Single(workbookBuilder.Context.Rows);
        Assert.Equal(20, row.ProjectId);
    }

    [Fact]
    public async Task ExportAsync_ProjectCompletedSinceYear_KeepsTheSameProjectsAsTheRegister()
    {
        await using var context = CreateContext();
        context.Projects.AddRange(
            new Project { Id = 30, Name = "Completed 1998, not started", LifecycleStatus = ProjectLifecycleStatus.Completed, CompletedYear = 1998, Tot = new ProjectTot { ProjectId = 30, Status = ProjectTotStatus.NotStarted } },
            new Project { Id = 31, Name = "Completed 2024, not started", LifecycleStatus = ProjectLifecycleStatus.Completed, CompletedYear = 2024, Tot = new ProjectTot { ProjectId = 31, Status = ProjectTotStatus.NotStarted } },
            new Project { Id = 32, Name = "Completed 2005, ToT done", LifecycleStatus = ProjectLifecycleStatus.Completed, CompletedYear = 2005, Tot = new ProjectTot { ProjectId = 32, Status = ProjectTotStatus.Completed, CompletedOn = new DateOnly(2006, 1, 1), CompletionDatePrecision = PartialDatePrecision.Year } },
            new Project { Id = 33, Name = "Completed 2025, not required", LifecycleStatus = ProjectLifecycleStatus.Completed, CompletedYear = 2025, Tot = new ProjectTot { ProjectId = 33, Status = ProjectTotStatus.NotRequired } },
            // The completion date wins over the recorded year.
            new Project { Id = 34, Name = "Completed on a 2019 date", LifecycleStatus = ProjectLifecycleStatus.Completed, CompletedOn = new DateOnly(2019, 6, 1), CompletedYear = 2025 });
        await context.SaveChangesAsync();

        var workbookBuilder = new RecordingProjectTotWorkbookBuilder();
        var service = new ProjectTotExportService(
            new ProjectTotTrackerReadService(context),
            workbookBuilder,
            FakeClock.AtUtc(new DateTimeOffset(2026, 11, 5, 8, 0, 0, TimeSpan.Zero)));

        var result = await service.ExportAsync(
            new ProjectTotExportRequest(null, null, null, null, null, null, "export-user", RequiresTotOnly: true, ProjectCompletedSinceYear: 2024),
            CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(2024, workbookBuilder.Context!.Filter.ProjectCompletedSinceYear);
        Assert.Equal(31, Assert.Single(workbookBuilder.Context.Rows).ProjectId);
    }

    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }

    private sealed class RecordingProjectTotWorkbookBuilder : IProjectTotExcelWorkbookBuilder
    {
        private static readonly byte[] _payload = { 1, 2, 3, 4 };

        public ProjectTotExcelWorkbookContext? Context { get; private set; }

        public byte[] Payload => _payload;

        public byte[] Build(ProjectTotExcelWorkbookContext context)
        {
            Context = context;
            return _payload;
        }
    }
}

public sealed class ProjectTotExcelWorkbookBuilderTests
{
    [Fact]
    public void Build_WithRows_ProducesWorkbookWithMetadata()
    {
        var rows = new List<ProjectTotTrackerRow>
        {
            new(
                ProjectId: 21,
                ProjectName: "Project Orion",
                SponsoringUnit: "Aerospace",
                ProjectCompletedOn: new DateOnly(2024, 2, 29),
                ProjectCompletedYear: null,
                TotStatus: ProjectTotStatus.Completed,
                TotStartedOn: new DateOnly(2024, 1, 1),
                TotStartDatePrecision: PartialDatePrecision.Year,
                TotCompletedOn: new DateOnly(2024, 2, 29),
                TotCompletionDatePrecision: PartialDatePrecision.Month,
                TotMetDetails: "MET signed off",
                TotMetCompletedOn: new DateOnly(2024, 2, 18),
                TotFirstProductionModelManufactured: true,
                TotFirstProductionModelManufacturedOn: new DateOnly(2024, 2, 19),
                TotLastApprovedBy: "hod-1",
                TotLastApprovedOnUtc: new DateTime(2024, 2, 21, 9, 0, 0, DateTimeKind.Utc),
                RequestState: ProjectTotRequestDecisionState.Pending,
                RequestedStatus: ProjectTotStatus.Completed,
                RequestedStartedOn: new DateOnly(2024, 1, 5),
                RequestedStartDatePrecision: PartialDatePrecision.Day,
                RequestedCompletedOn: new DateOnly(2024, 2, 25),
                RequestedCompletionDatePrecision: PartialDatePrecision.Day,
                RequestedMetDetails: "Awaiting sign-off",
                RequestedMetCompletedOn: new DateOnly(2024, 2, 24),
                RequestedFirstProductionModelManufactured: false,
                RequestedFirstProductionModelManufacturedOn: null,
                RequestedBy: "po-1",
                RequestedOnUtc: new DateTime(2024, 2, 26, 6, 0, 0, DateTimeKind.Utc),
                DecidedBy: null,
                DecidedOnUtc: null,
                RequestRowVersion: Array.Empty<byte>(),
                RequestMetadataAvailable: true,
                LatestExternalRemark: new ProjectTotRemarkSummary(
                    21,
                    "External insight",
                    new DateOnly(2024, 2, 15),
                    new DateTime(2024, 2, 16, 5, 30, 0, DateTimeKind.Utc),
                    RemarkType.External),
                LatestInternalRemark: new ProjectTotRemarkSummary(
                    21,
                    "Internal memo",
                    null,
                    new DateTime(2024, 2, 17, 7, 0, 0, DateTimeKind.Utc),
                    RemarkType.Internal),
                LeadProjectOfficer: "Lead Project Officer")
        };

        var filter = new ProjectTotTrackerFilter
        {
            TotStatus = ProjectTotStatus.Completed,
            RequestState = null,
            OnlyPendingRequests = true,
            SearchTerm = "Innovation",
            StartedFrom = new DateOnly(2024, 1, 1),
            StartedTo = new DateOnly(2024, 1, 31),
            CompletedFrom = new DateOnly(2024, 2, 1),
            CompletedTo = new DateOnly(2024, 2, 29)
        };

        var generatedAt = new DateTimeOffset(2024, 3, 1, 12, 0, 0, TimeSpan.Zero);
        var context = new ProjectTotExcelWorkbookContext(rows, generatedAt, filter);
        var builder = new ProjectTotExcelWorkbookBuilder();

        var bytes = builder.Build(context);
        Assert.NotEmpty(bytes);

        using var stream = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(stream);
        var worksheet = workbook.Worksheet(1);

        Assert.Equal("ToT Tracker", worksheet.Name);
        Assert.Equal("S.No.", worksheet.Cell(1, 1).GetString());
        Assert.Equal("Project", worksheet.Cell(1, 2).GetString());
        Assert.Equal("Project Orion", worksheet.Cell(2, 2).GetString());
        Assert.Equal("Aerospace", worksheet.Cell(2, 3).GetString());
        Assert.Equal("Lead Project Officer", worksheet.Cell(2, 4).GetString());
        Assert.Equal("Completed", worksheet.Cell(2, 5).GetString());
        Assert.Equal("2024", worksheet.Cell(2, 6).GetString());
        Assert.Equal("Feb 2024", worksheet.Cell(2, 7).GetString());
        Assert.Equal("MET signed off", worksheet.Cell(2, 8).GetString());
        Assert.Equal("Yes", worksheet.Cell(2, 10).GetString());
        Assert.Equal("Latest external remark", worksheet.Cell(1, 12).GetString());
        Assert.Equal(
            "External insight\nEvent: 15-Feb-2024\nPosted: 16-Feb-2024 11:00 IST",
            worksheet.Cell(2, 12).GetString());

        var lastColumn = worksheet.LastColumnUsed();
        Assert.NotNull(lastColumn);
        Assert.Equal(12, lastColumn!.ColumnNumber());

        var metadataRow = rows.Count + 3;
        Assert.Equal("Export generated", worksheet.Cell(metadataRow, 1).GetString());
        Assert.Equal(new DateTime(2024, 3, 1, 17, 30, 0), worksheet.Cell(metadataRow, 2).GetDateTime());
        Assert.Contains("IST", worksheet.Cell(metadataRow, 2).Style.DateFormat.Format);
        Assert.Equal("Completed", worksheet.Cell(metadataRow + 1, 2).GetString());
        Assert.Equal("Only pending approvals", worksheet.Cell(metadataRow + 2, 2).GetString());
        Assert.Equal("2024-01-01", worksheet.Cell(metadataRow + 3, 2).GetString());
        Assert.Equal("2024-02-29", worksheet.Cell(metadataRow + 6, 2).GetString());
        Assert.Equal("Innovation", worksheet.Cell(metadataRow + 7, 2).GetString());
    }
}
