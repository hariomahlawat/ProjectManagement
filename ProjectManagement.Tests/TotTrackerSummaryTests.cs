using System;
using System.Collections.Generic;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.Pages.Tot;
using ProjectManagement.Models;
using ProjectManagement.Utilities.PartialDates;
using Xunit;

namespace ProjectManagement.Tests;

public sealed class TotTrackerSummaryTests
{
    [Fact]
    public void FromProjects_ComputesStatusAndRequestMetrics()
    {
        var rows = new List<ProjectTotTrackerRow>
        {
            CreateRow(
                projectId: 1,
                totStatus: ProjectTotStatus.Completed,
                requestState: ProjectTotRequestDecisionState.Approved,
                totMetCompletedOn: new DateOnly(2024, 1, 15),
                totFirstProductionModelManufactured: true),
            CreateRow(
                projectId: 2,
                totStatus: ProjectTotStatus.InProgress,
                requestState: ProjectTotRequestDecisionState.Pending),
            CreateRow(
                projectId: 3,
                totStatus: ProjectTotStatus.NotStarted,
                requestState: null),
            CreateRow(
                projectId: 4,
                totStatus: ProjectTotStatus.NotRequired,
                requestState: ProjectTotRequestDecisionState.Rejected)
        };

        var summary = IndexModel.TotTrackerSummary.FromProjects(rows);

        Assert.Equal(4, summary.TotalProjects);
        Assert.Equal(1, summary.TotNotRequired);
        Assert.Equal(3, summary.ProjectsRequiringTot);
        Assert.Equal(1, summary.TotNotStarted);
        Assert.Equal(1, summary.TotInProgress);
        Assert.Equal(1, summary.TotCompleted);
        Assert.Equal(1, summary.PendingApprovals);
        Assert.Equal(1, summary.ApprovedRequests);
        Assert.Equal(1, summary.RejectedRequests);
        Assert.Equal(1, summary.ProjectsWithMetCompleted);
        Assert.Equal(1, summary.ProjectsWithFirstProductionModel);
    }

    [Fact]
    public void FromProjects_WhenNoProjects_ReturnsEmptySummary()
    {
        var summary = IndexModel.TotTrackerSummary.FromProjects(Array.Empty<ProjectTotTrackerRow>());

        Assert.Equal(0, summary.TotalProjects);
        Assert.Equal(0, summary.ProjectsRequiringTot);
        Assert.Equal(0, summary.PendingApprovals);
    }

    [Theory]
    [InlineData(6, 3, "Of the 6 projects completed since 2024 that need it, 3 have completed Transfer of Technology.")]
    [InlineData(6, 1, "Of the 6 projects completed since 2024 that need it, 1 has completed Transfer of Technology.")]
    [InlineData(6, 6, "All 6 projects completed since 2024 that need Transfer of Technology have completed it.")]
    [InlineData(6, 0, "None of the 6 projects completed since 2024 that need Transfer of Technology has completed it.")]
    [InlineData(1, 1, "The one project completed since 2024 that needs Transfer of Technology has completed it.")]
    [InlineData(1, 0, "The one project completed since 2024 that needs Transfer of Technology has not completed it.")]
    [InlineData(0, 0, "No project completed since 2024 needs Transfer of Technology yet.")]
    public void Narrative_TellsOfTheRecentlyCompletedProjects(int recent, int completed, string expected)
    {
        var position = ProjectTotPosition.Empty with { NeedTot = 118, Completed = 65, Recent = recent, RecentCompleted = completed };

        Assert.Equal(expected, ProjectTotOverview.Narrative(position, 2024));
    }

    [Theory]
    [InlineData(2022, 2025, "3 years after completion")]
    [InlineData(2024, 2025, "1 year after completion")]
    [InlineData(2025, 2025, "Same year as completion")]
    [InlineData(2025, 2024, "Before project completion")]
    public void RowNote_SaysHowLongAfterTheProjectToTWasCompleted(int projectYear, int totYear, string expected)
    {
        var facts = ProjectTotRegisterFactsBuilder.BuildFacts(
            CreateRow(1, ProjectTotStatus.Completed, null, projectCompletedYear: projectYear, totCompletedOn: new DateOnly(totYear, 6, 1)),
            new DateOnly(2026, 11, 5));

        Assert.Equal(expected, ProjectTotOverview.RowNote(facts));
    }

    [Fact]
    public void RowNote_ForWaitingProjects()
    {
        var today = new DateOnly(2026, 11, 5);
        // Old projects may simply have no data, so nothing is said of how long they have waited.
        Assert.Null(ProjectTotOverview.RowNote(ProjectTotRegisterFactsBuilder.BuildFacts(CreateRow(1, ProjectTotStatus.NotStarted, null, projectCompletedYear: 1998), today)));
        Assert.Null(ProjectTotOverview.RowNote(ProjectTotRegisterFactsBuilder.BuildFacts(CreateRow(2, ProjectTotStatus.NotStarted, null, projectCompletedYear: 2024), today)));
        Assert.Equal("Waiting for a decision", ProjectTotOverview.RowNote(ProjectTotRegisterFactsBuilder.BuildFacts(CreateRow(3, ProjectTotStatus.NotStarted, ProjectTotRequestDecisionState.Pending, projectCompletedYear: 1998), today)));
    }

    [Fact]
    public void RowNote_TellsOfARejectedRequest_ButNotAnApprovedOne()
    {
        var today = new DateOnly(2026, 11, 5);
        // 21:00 UTC on 2 Nov is 02:30 IST on 3 Nov.
        var rejected = CreateRow(1, ProjectTotStatus.NotStarted, ProjectTotRequestDecisionState.Rejected, projectCompletedYear: 1998)
            with { DecidedOnUtc = new DateTime(2026, 11, 2, 21, 0, 0, DateTimeKind.Utc) };
        var approved = CreateRow(2, ProjectTotStatus.Completed, ProjectTotRequestDecisionState.Approved, projectCompletedYear: 2024, totCompletedOn: new DateOnly(2025, 6, 1))
            with { DecidedOnUtc = new DateTime(2026, 11, 2, 21, 0, 0, DateTimeKind.Utc) };

        Assert.Equal("Request rejected 03 Nov 2026", ProjectTotOverview.RowNote(ProjectTotRegisterFactsBuilder.BuildFacts(rejected, today)));
        Assert.Equal("1 year after completion", ProjectTotOverview.RowNote(ProjectTotRegisterFactsBuilder.BuildFacts(approved, today)));
    }

    [Fact]
    public void BuildYearlyCompletions_ShowsYearsWithoutCompletionsAsZero()
    {
        var rows = new List<ProjectTotTrackerRow>
        {
            CreateRow(1, ProjectTotStatus.Completed, null, totCompletedOn: new DateOnly(2009, 5, 1)),
            CreateRow(2, ProjectTotStatus.Completed, null, totCompletedOn: new DateOnly(2012, 1, 1)),
            CreateRow(3, ProjectTotStatus.Completed, null, totCompletedOn: new DateOnly(2012, 12, 31)),
            // Not counted: not completed, or completed without a date.
            CreateRow(4, ProjectTotStatus.InProgress, null, totCompletedOn: new DateOnly(2010, 1, 1)),
            CreateRow(5, ProjectTotStatus.Completed, null)
        };

        var points = ProjectTotOverview.BuildYearlyCompletions(rows);

        Assert.Equal(new[] { (2009, 1), (2010, 0), (2011, 0), (2012, 2) }, points);
        Assert.Empty(ProjectTotOverview.BuildYearlyCompletions(Array.Empty<ProjectTotTrackerRow>()));
    }

    [Fact]
    public void OldSummaryAddress_OpensTheOneToTPage()
    {
        var result = Assert.IsType<Microsoft.AspNetCore.Mvc.RedirectToPageResult>(new SummaryModel().OnGet());

        Assert.Equal("/Tot/Index", result.PageName);
        Assert.Equal("ProjectOfficeReports", result.RouteValues?["area"]);
    }

    private static ProjectTotTrackerRow CreateRow(
        int projectId,
        ProjectTotStatus? totStatus,
        ProjectTotRequestDecisionState? requestState,
        DateOnly? projectCompletedOn = null,
        int? projectCompletedYear = null,
        DateOnly? totMetCompletedOn = null,
        bool? totFirstProductionModelManufactured = null,
        DateOnly? totCompletedOn = null)
        => new(
            ProjectId: projectId,
            ProjectName: $"Project {projectId}",
            SponsoringUnit: "Unit",
            ProjectCompletedOn: projectCompletedOn,
            ProjectCompletedYear: projectCompletedYear,
            TotStatus: totStatus,
            TotStartedOn: null,
            TotStartDatePrecision: PartialDatePrecision.None,
            TotCompletedOn: totCompletedOn,
            TotCompletionDatePrecision: totCompletedOn.HasValue ? PartialDatePrecision.Day : PartialDatePrecision.None,
            TotMetDetails: null,
            TotMetCompletedOn: totMetCompletedOn,
            TotFirstProductionModelManufactured: totFirstProductionModelManufactured,
            TotFirstProductionModelManufacturedOn: null,
            TotLastApprovedBy: null,
            TotLastApprovedOnUtc: null,
            RequestState: requestState,
            RequestedStatus: null,
            RequestedStartedOn: null,
            RequestedStartDatePrecision: PartialDatePrecision.None,
            RequestedCompletedOn: null,
            RequestedCompletionDatePrecision: PartialDatePrecision.None,
            RequestedMetDetails: null,
            RequestedMetCompletedOn: null,
            RequestedFirstProductionModelManufactured: null,
            RequestedFirstProductionModelManufacturedOn: null,
            RequestedBy: null,
            RequestedOnUtc: null,
            DecidedBy: null,
            DecidedOnUtc: null,
            RequestRowVersion: null,
            RequestMetadataAvailable: false,
            LatestExternalRemark: null,
            LatestInternalRemark: null,
            LeadProjectOfficer: null);
}
