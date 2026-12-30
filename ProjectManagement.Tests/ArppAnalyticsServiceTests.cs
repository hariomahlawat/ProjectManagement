using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Analytics;
using ProjectManagement.Models.Arpp;
using ProjectManagement.Models.Execution;
using ProjectManagement.Models.Stages;
using ProjectManagement.Services.Analytics;
using ProjectManagement.Services.Arpp;
using ProjectManagement.Services.Projects;
using ProjectManagement.Services.Reports.ArppFyProjectUpdate;
using ProjectManagement.Services.Stages;
using Xunit;

namespace ProjectManagement.Tests;

/// <summary>Analytics → ARPP mode: the rules the service owns (year choice, cost bands, supply-order placement, past AoN and the AoN split).</summary>
public sealed class ArppAnalyticsServiceTests
{
    private static readonly DateOnly Today = new(2026, 10, 25); // FY 2026-27

    [Fact]
    public async Task BuildAsync_OpensOnTheCurrentYearWhenPublished_ElseLatestWithANote()
    {
        await using var db = CreateDb();
        var onCurrent = new ArppAnalyticsService(db, new FakeLibrary(2026), new FakeFyUpdate(new[] { 2026, 2025 }));
        var current = await onCurrent.BuildAsync(null, Today);
        Assert.Equal(2026, current.FinancialYearStart);
        Assert.True(current.IsCurrentFinancialYear);
        Assert.Null(current.FallbackNote);

        var onlyOld = new ArppAnalyticsService(db, new FakeLibrary(2025), new FakeFyUpdate(new[] { 2025, 2024 }));
        var fallback = await onlyOld.BuildAsync(null, Today);
        Assert.Equal(2025, fallback.FinancialYearStart);
        Assert.False(fallback.IsCurrentFinancialYear);
        Assert.Contains("showing FY 2025-26", fallback.FallbackNote);

        var requested = await onlyOld.BuildAsync(2024, Today);
        Assert.Equal(2024, requested.FinancialYearStart);
        Assert.Null(requested.FallbackNote); // the user asked for it: no note
    }

    [Fact]
    public async Task BuildAsync_WithoutAnyPublishedYear_HasNoData()
    {
        await using var db = CreateDb();
        var service = new ArppAnalyticsService(db, new FakeLibrary(2026), new FakeFyUpdate(Array.Empty<int>()));

        var vm = await service.BuildAsync(null, Today);

        Assert.False(vm.HasData);
        Assert.Empty(vm.AvailableFinancialYears);
        Assert.Equal(2026, vm.FinancialYearStart);
    }

    [Fact]
    public async Task BuildAsync_GroupsListedProjectsByCostBandCategoryAndStanding()
    {
        await using var db = CreateDb();
        var library = new FakeLibrary(2026,
            Row(1, "Small", ArppCategory.New, 5_000_000m),            // under 1 Cr
            Row(2, "Medium", ArppCategory.CommittedLiability, 30_000_000m), // 1 to 5 Cr
            Row(3, "Large", ArppCategory.CarryForward, 150_000_000m),  // 5 to 20 Cr
            Row(4, "Huge", ArppCategory.New, 400_000_000m));           // 20 Cr and above
        var fy = new FakeFyUpdate(new[] { 2026 },
            Update(1, "Small", ProjectLifecycleStatus.Active, StageCodes.DEVP),
            Update(2, "Medium", ProjectLifecycleStatus.Completed, null),
            Update(3, "Large", ProjectLifecycleStatus.Cancelled, null),
            Update(4, "Huge", ProjectLifecycleStatus.Active, null));

        var vm = await new ArppAnalyticsService(db, library, fy).BuildAsync(2026, Today);

        Assert.Equal(4, vm.ListedCount);
        Assert.Equal(585_000_000m, vm.ListedIpaValue);
        Assert.Equal(2, vm.NewCount);
        Assert.Equal(1, vm.CommittedLiabilityCount);
        Assert.Equal(1, vm.CarryForwardCount);

        Assert.Equal(new[] { "lt1", "1to5", "ge20" }, vm.ByCostBand.Select(group => group.Key).ToArray());
        Assert.All(vm.ByCostBand, group => Assert.Equal(1, group.Count));

        Assert.Equal(2, vm.OngoingCount);
        Assert.Equal(1, vm.CompletedCount);
        Assert.Equal(1, vm.CancelledCount);
        // The slides' listing leaves the cancelled project (Large, CF, 15 Cr) out.
        Assert.Equal(new ArppListingVm(3, 435_000_000m, 2, 1, 0), vm.ListedExcludingCancelled);

        // Standing board: Completed first, then stages (Development, then Unassigned for the one without a stage); the cancelled one is not shown.
        Assert.Equal(new[] { "COMPLETED", StageCodes.DEVP, "UNASSIGNED" }, vm.StandingBoard.Select(group => group.Key).ToArray());
        Assert.Equal(1, vm.ByStage.Single(stage => stage.StageCode == StageCodes.DEVP).Count);
    }

    [Fact]
    public async Task BuildAsync_CountsASupplyOrderOnlyOnEvidenceOfPlacement()
    {
        await using var db = CreateDb();
        var library = new FakeLibrary(2026, Row(1, "Dated", ArppCategory.New, 10_000_000m), Row(2, "Beyond SO", ArppCategory.New, 10_000_000m), Row(3, "At SO", ArppCategory.New, 10_000_000m), Row(4, "Amount only", ArppCategory.New, 10_000_000m), Row(5, "Done", ArppCategory.New, 10_000_000m), Row(6, "Dropped after SO", ArppCategory.New, 10_000_000m), Row(7, "Early", ArppCategory.New, 10_000_000m));
        var fy = new FakeFyUpdate(new[] { 2026 },
            Update(1, "Dated", ProjectLifecycleStatus.Active, StageCodes.AON, supplyOrderDate: new DateOnly(2026, 6, 1), supplyOrderAmount: 8_000_000m),
            Update(2, "Beyond SO", ProjectLifecycleStatus.Active, StageCodes.DEVP),
            Update(3, "At SO", ProjectLifecycleStatus.Active, StageCodes.SO),
            Update(4, "Amount only", ProjectLifecycleStatus.Active, StageCodes.PNC, supplyOrderAmount: 9_000_000m),
            Update(5, "Done", ProjectLifecycleStatus.Completed, null, supplyOrderAmount: 5_000_000m),
            Update(6, "Dropped after SO", ProjectLifecycleStatus.Cancelled, StageCodes.DEVP, supplyOrderAmount: 4_000_000m),
            Update(7, "Early", ProjectLifecycleStatus.Active, StageCodes.SOW));

        var vm = await new ArppAnalyticsService(db, library, fy).BuildAsync(2026, Today);

        // Only projects still in work count as "placed"; the completed project's value is reported on its own.
        Assert.Equal(2, vm.SupplyOrderCount); // "Beyond SO" and "Dated"
        Assert.Equal(8_000_000m, vm.SupplyOrderValue); // only the dated order carries an amount
        Assert.Equal(5_000_000m, vm.CompletedSupplyOrderValue);
        Assert.Equal(13_000_000m, vm.TotalSupplyOrderValue);
        // The page says what the slides and the Dashboard say: "Dated" has its order though its stage is still
        // recorded as AoN, so it stands under Development, where its line names that stage.
        var steps = AnalyticsSteps.Arpp(vm);
        Assert.Equal(new[] { vm.PreAonCount, vm.AonToSupplyOrderCount, vm.SupplyOrderCount, vm.CompletedCount }, steps.Select(step => step.Count));
        Assert.All(steps, step => Assert.Equal(step.Count, vm.StandingBoard.Where(group => step.StageCodes.Contains(group.Key)).Sum(group => group.Projects.Count)));
        Assert.Equal(StageCodes.AON, vm.StandingBoard.Single(group => group.Key == StageCodes.DEVP).Projects.Single(project => project.ProjectName == "Dated").Detail);
        // The rest: ongoing without a supply order ("At SO", "Amount only", "Early"); the cancelled one is in no card.
        // No AoN stage rows here, so the stage decides: SO and PNC are past AoN, SoW is not.
        Assert.Equal(3, vm.BeforeSupplyOrderCount);
        Assert.Equal(2, vm.AonToSupplyOrderCount);
        Assert.Equal(1, vm.PreAonCount);
        Assert.Equal(vm.OngoingCount, vm.SupplyOrderCount + vm.AonToSupplyOrderCount + vm.PreAonCount);
    }

    [Fact]
    public async Task BuildAsync_PastAonIsTheAonStageCompleted_WithOrWithoutADate()
    {
        await using var db = CreateDb();
        db.ProjectStages.AddRange(
            Stage(1, StageStatus.Completed, new DateOnly(2026, 5, 1)),
            Stage(2, StageStatus.Completed, null),     // completed, date never entered
            Stage(3, StageStatus.InProgress, null),    // at the AoN stage: AoN not yet granted
            Stage(4, StageStatus.Skipped, null),       // AoN not required
            Stage(5, StageStatus.NotStarted, null),
            Stage(6, StageStatus.Completed, null));    // completed project
        await db.SaveChangesAsync();
        var library = new FakeLibrary(2026,
            Row(1, "Dated", ArppCategory.New, 10_000_000m),
            Row(2, "Undated", ArppCategory.New, 10_000_000m),
            Row(3, "Awaiting AoN", ArppCategory.New, 10_000_000m),
            Row(4, "Skipped", ArppCategory.New, 10_000_000m),
            Row(5, "Early", ArppCategory.New, 10_000_000m),
            Row(6, "Done", ArppCategory.New, 10_000_000m));
        var fy = new FakeFyUpdate(new[] { 2026 },
            Update(1, "Dated", ProjectLifecycleStatus.Active, StageCodes.TEC, aonDate: new DateOnly(2026, 5, 1)),
            Update(2, "Undated", ProjectLifecycleStatus.Active, StageCodes.TEC),
            Update(3, "Awaiting AoN", ProjectLifecycleStatus.Active, StageCodes.AON),
            Update(4, "Skipped", ProjectLifecycleStatus.Active, StageCodes.BID),
            Update(5, "Early", ProjectLifecycleStatus.Active, StageCodes.SOW),
            Update(6, "Done", ProjectLifecycleStatus.Completed, null));

        var vm = await new ArppAnalyticsService(db, library, fy).BuildAsync(2026, Today);

        // Dated, done, skipped, and completed without a date.
        Assert.Equal(4, vm.PastAonCount);

        // The cards use the same rule: AoN to SO for the three ongoing past AoN, Pre-AoN for the other two.
        Assert.Equal(3, vm.AonToSupplyOrderCount);
        Assert.Equal(2, vm.PreAonCount);
        Assert.Equal(vm.OngoingCount, vm.SupplyOrderCount + vm.AonToSupplyOrderCount + vm.PreAonCount);
    }

    [Fact]
    public async Task BuildAsync_OnThePage_PostDevelopmentCountsAsCompleted_AndCancelledIsNowhere()
    {
        await using var db = CreateDb();
        var library = new FakeLibrary(2026,
            Row(1, "Building", ArppCategory.New, 10_000_000m),
            Row(2, "Accepting", ArppCategory.New, 10_000_000m),
            Row(3, "Paying", ArppCategory.New, 10_000_000m),
            Row(4, "Done", ArppCategory.New, 10_000_000m),
            Row(5, "Dropped", ArppCategory.New, 10_000_000m));
        var fy = new FakeFyUpdate(new[] { 2026 },
            Update(1, "Building", ProjectLifecycleStatus.Active, StageCodes.DEVP, supplyOrderDate: new DateOnly(2026, 6, 1), supplyOrderAmount: 8_000_000m),
            Update(2, "Accepting", ProjectLifecycleStatus.Active, StageCodes.ATP, supplyOrderDate: new DateOnly(2026, 6, 1), supplyOrderAmount: 3_000_000m),
            Update(3, "Paying", ProjectLifecycleStatus.Active, StageCodes.PAYMENT),
            Update(4, "Done", ProjectLifecycleStatus.Completed, null, supplyOrderAmount: 5_000_000m),
            Update(5, "Dropped", ProjectLifecycleStatus.Cancelled, StageCodes.DEVP, supplyOrderAmount: 4_000_000m));

        var vm = await new ArppAnalyticsService(db, library, fy).BuildAsync(2026, Today);

        Assert.Equal(new[] { "COMPLETED", StageCodes.DEVP }, vm.StandingBoard.Select(group => group.Key).ToArray());
        var completed = vm.StandingBoard[0];
        Assert.Equal(new[] { "Accepting", "Done", "Paying" }, completed.Projects.Select(project => project.ProjectName).ToArray());
        Assert.Equal(StageCodes.ATP, completed.Projects[0].Detail); // still says where it is
        Assert.Equal(new[] { 0, 0, 1, 3 }, AnalyticsSteps.Arpp(vm).Select(step => step.Count));
        Assert.Equal(8_000_000m, vm.SupplyOrderValue);
        Assert.Equal(8_000_000m, vm.CompletedSupplyOrderValue);
        Assert.Equal(vm.ListedExcludingCancelled.Count, vm.StandingBoard.Sum(group => group.Count));
        Assert.Equal(4, vm.ByCfa.Sum(group => group.Count));
        // The slides and the Dashboard read the same figures.
        Assert.Equal((3, 1, 1, 1), (vm.CompletedCount, vm.SupplyOrderCount, vm.OngoingCount, vm.CancelledCount));
        Assert.Equal(
            new[] { "Accepting", "Done", "Paying" },
            vm.ProjectLines.Where(line => line.Bucket == ArppProgressBucket.Completed).Select(line => line.ProjectName).OrderBy(name => name).ToArray());
    }

    [Fact]
    public async Task BuildAsync_APastYear_CountsWhereTheProjectsStoodOn31March()
    {
        await using var db = CreateDb();
        var library = new FakeLibrary(2025,
            Row(1, "Was at Bid", ArppCategory.New, 10_000_000m),
            Row(2, "Was before AoN", ArppCategory.New, 10_000_000m),
            Row(3, "SoW or AoN", ArppCategory.New, 10_000_000m),
            Row(4, "Ordered by then", ArppCategory.New, 10_000_000m),
            Row(5, "Done by then", ArppCategory.New, 10_000_000m),
            Row(6, "Completed, year only", ArppCategory.New, 10_000_000m),
            Row(7, "Every stage done", ArppCategory.New, 10_000_000m));
        // Today every one of them is further on; the page must not use today's position for a past year.
        var fy = new FakeFyUpdate(new[] { 2026, 2025 },
            Update(1, "Was at Bid", ProjectLifecycleStatus.Active, StageCodes.DEVP, supplyOrderAmount: 7_000_000m),
            Update(2, "Was before AoN", ProjectLifecycleStatus.Active, StageCodes.TEC),
            Update(3, "SoW or AoN", ProjectLifecycleStatus.Active, StageCodes.BID),
            Update(4, "Ordered by then", ProjectLifecycleStatus.Completed, null, supplyOrderAmount: 6_000_000m),
            Update(5, "Done by then", ProjectLifecycleStatus.Completed, null, supplyOrderAmount: 5_000_000m),
            Update(6, "Completed, year only", ProjectLifecycleStatus.Completed, null),
            Update(7, "Every stage done", ProjectLifecycleStatus.Active, StageCodes.TOT));
        var yearEnd = new DateOnly(2026, 3, 31);
        var positions = new FakePositions(
            Position(1, LifecycleAsOf.Active, Known(StageCodes.BID), pastAon: true, supplyOrder: false, aonDate: new DateOnly(2026, 2, 24)),
            Position(2, LifecycleAsOf.Active, Known(StageCodes.SOW), pastAon: false, supplyOrder: false),
            Position(3, LifecycleAsOf.Active, Range(StageCodes.SOW, StageCodes.AON), pastAon: false, supplyOrder: false),
            Position(4, LifecycleAsOf.Active, Known(StageCodes.DEVP), pastAon: true, supplyOrder: true, soDate: new DateOnly(2026, 1, 5)),
            Position(5, LifecycleAsOf.Completed, StagePositionAsOf.None, pastAon: true, supplyOrder: null),
            Position(6, LifecycleAsOf.NotKnown, StagePositionAsOf.None, pastAon: null, supplyOrder: null),
            Position(7, LifecycleAsOf.Active, Concluded, pastAon: true, supplyOrder: true));

        var vm = await new ArppAnalyticsService(db, library, fy, positions).BuildAsync(2025, Today);

        Assert.Equal(yearEnd, positions.AskedFor);
        Assert.Equal(yearEnd, vm.AsOfDate);
        Assert.Equal(2, vm.CompletedCount);                  // done, and every stage finished though not yet closed
        Assert.Equal(5_000_000m, vm.CompletedSupplyOrderValue);
        Assert.Equal(1, vm.SupplyOrderCount);                // ordered by then, though completed today
        Assert.Equal(6_000_000m, vm.SupplyOrderValue);
        Assert.Equal(1, vm.AonToSupplyOrderCount);           // was at Bid
        Assert.Equal(2, vm.PreAonCount);                     // before AoN, and SoW-or-AoN (both before AoN)
        Assert.Equal(1, vm.NotKnownCount);                   // completed, year only
        Assert.Equal(1, vm.CardNotKnownCount);
        Assert.Equal(vm.ListedCount, vm.CompletedCount + vm.SupplyOrderCount + vm.AonToSupplyOrderCount + vm.PreAonCount + vm.CardNotKnownCount);

        // The steps on the page say what the slides and the Dashboard say, also for a project whose exact
        // stage is not known: it stands in the Not known row, which its step opens too.
        var steps = AnalyticsSteps.Arpp(vm);
        Assert.Equal(new[] { vm.PreAonCount, vm.AonToSupplyOrderCount, vm.SupplyOrderCount, vm.CompletedCount }, steps.Select(step => step.Count));
        Assert.Equal(new[] { "NOT_KNOWN", null, null, null }, steps.Select(step => step.AlsoOpens));
        // By category, under the names of the chart's series: a category switched off leaves the figure too.
        Assert.Equal(steps[0].Count, vm.StandingBoard.Where(group => steps[0].StageCodes.Contains(group.Key)).Sum(group => group.Count) + steps[0].AlsoCounts!.Values.Sum());
        Assert.All(steps[0].AlsoCounts!.Keys, category => Assert.Contains(category, vm.StageCategoryOrder));

        var notKnown = vm.StandingBoard.Single(group => group.Key == "NOT_KNOWN");
        Assert.Equal("Not known on 31 Mar 2026", notKnown.Name);
        Assert.Contains(notKnown.Projects, project => project.ProjectName == "SoW or AoN" && project.Detail!.Contains("(dates not recorded)"));
    }

    [Fact]
    public async Task BuildAsync_APastYear_StagesLeftOpen_AreCompletedOnlyWhenAllAreAfterDevelopment()
    {
        await using var db = CreateDb();
        var library = new FakeLibrary(2025,
            Row(1, "ATP or Payment", ArppCategory.New, 10_000_000m),
            Row(2, "Development or ATP", ArppCategory.New, 10_000_000m));
        var fy = new FakeFyUpdate(new[] { 2026, 2025 },
            Update(1, "ATP or Payment", ProjectLifecycleStatus.Active, StageCodes.TOT, supplyOrderAmount: 4_000_000m),
            Update(2, "Development or ATP", ProjectLifecycleStatus.Active, StageCodes.TOT, supplyOrderAmount: 6_000_000m));
        var positions = new FakePositions(
            Position(1, LifecycleAsOf.Active, Range(StageCodes.ATP, StageCodes.PAYMENT), pastAon: true, supplyOrder: true),
            Position(2, LifecycleAsOf.Active, Range(StageCodes.DEVP, StageCodes.ATP), pastAon: true, supplyOrder: true));

        var vm = await new ArppAnalyticsService(db, library, fy, positions).BuildAsync(2025, Today);

        Assert.Equal((1, 0, 1), (vm.CompletedCount, vm.SupplyOrderCount, vm.CardNotKnownCount));
        Assert.Equal(4_000_000m, vm.CompletedSupplyOrderValue);
        Assert.Equal(new[] { 0, 0, 0, 1 }, AnalyticsSteps.Arpp(vm).Select(step => step.Count));
        // It names the stages it may be at.
        var completed = vm.StandingBoard.Single(group => group.Key == "COMPLETED").Projects.Single();
        Assert.Equal(("ATP or Payment", $"{StageCodes.DisplayNameOf(StageCodes.ATP)} or {StageCodes.DisplayNameOf(StageCodes.PAYMENT)}"), (completed.ProjectName, completed.Detail));
        Assert.Equal("Development or ATP", vm.StandingBoard.Single(group => group.Key == "NOT_KNOWN").Projects.Single().ProjectName);
        Assert.Equal(new[] { ArppProgressBucket.Completed, ArppProgressBucket.NotKnown }, vm.ProjectLines.OrderBy(line => line.ProjectId).Select(line => line.Bucket));
    }

    [Fact]
    public async Task BuildAsync_APastYearOnItsTodaySwitch_CountsToday()
    {
        await using var db = CreateDb();
        var positions = new FakePositions();
        var library = new FakeLibrary(2025, Row(1, "Moved on", ArppCategory.New, 10_000_000m));
        var fy = new FakeFyUpdate(new[] { 2026, 2025 }, Update(1, "Moved on", ProjectLifecycleStatus.Active, StageCodes.DEVP));

        var onYearEnd = await new ArppAnalyticsService(db, library, fy, positions).BuildAsync(2025, Today);
        var onToday = await new ArppAnalyticsService(db, library, fy, new FakePositions()).BuildAsync(2025, Today, showToday: true);

        // Both offer the switch (the year's 31 March); only the year-end view asks for the position on it.
        Assert.Equal(new DateOnly(2026, 3, 31), onYearEnd.YearEndDate);
        Assert.False(onYearEnd.ShowsToday);
        Assert.Equal(new DateOnly(2026, 3, 31), onToday.YearEndDate);
        Assert.True(onToday.ShowsToday);
        Assert.Null(onToday.AsOfDate);
        Assert.Equal(1, onToday.SupplyOrderCount); // today's stage, Development, is beyond the supply order
    }

    [Fact]
    public async Task BuildAsync_StacksStagesByParentCategory_OnlyThosePresent()
    {
        await using var db = CreateDb();
        db.ProjectCategories.AddRange(
            new ProjectCategory { Id = 1, Name = "DCD Projects", SortOrder = 1 },
            new ProjectCategory { Id = 2, Name = "CoE", SortOrder = 2 },
            new ProjectCategory { Id = 3, Name = "Other R&D Projects", SortOrder = 3 },   // not in this year's ARPP
            new ProjectCategory { Id = 4, Name = "AR/VR", ParentId = 2, SortOrder = 1 }); // under CoE
        db.Projects.AddRange(
            new Project { Id = 1, Name = "Drive", CategoryId = 1 },
            new Project { Id = 2, Name = "Goggles", CategoryId = 4 },
            new Project { Id = 3, Name = "Range", CategoryId = 1 });
        await db.SaveChangesAsync();
        var library = new FakeLibrary(2026,
            Row(1, "Drive", ArppCategory.New, 10_000_000m),
            Row(2, "Goggles", ArppCategory.New, 10_000_000m),
            Row(3, "Range", ArppCategory.New, 10_000_000m));
        var fy = new FakeFyUpdate(new[] { 2026 },
            Update(1, "Drive", ProjectLifecycleStatus.Active, StageCodes.TEC),
            Update(2, "Goggles", ProjectLifecycleStatus.Active, StageCodes.TEC),
            Update(3, "Range", ProjectLifecycleStatus.Active, StageCodes.AON));

        var vm = await new ArppAnalyticsService(db, library, fy).BuildAsync(2026, Today);

        // Only DCD and CoE appear (the sub-category counts under its root); Other R&D, with no listed project, does not.
        Assert.Equal(new[] { "CoE", "DCD Projects" }, vm.ByStageByCategory.Select(point => point.CategoryName).Distinct().OrderBy(name => name).ToArray());
        Assert.Equal(1, vm.ByStageByCategory.Single(point => point.StageCode == StageCodes.AON).Count);
        var tec = vm.StandingCategories[StageCodes.TEC];
        Assert.Equal(new[] { "DCD Projects", "CoE" }, tec.Select(category => category.Name).ToArray()); // their own order
        Assert.Equal("Drive", tec[0].Projects.Single().ProjectName);
    }

    [Fact]
    public async Task BuildAsync_ProjectLines_FollowTheCardsWithPdcAndCompletion()
    {
        await using var db = CreateDb();
        db.Projects.AddRange(
            new Project { Id = 1, Name = "Late devp" },
            new Project { Id = 2, Name = "On time devp" },
            new Project { Id = 3, Name = "Paid" },
            new Project { Id = 4, Name = "Done", LifecycleStatus = ProjectLifecycleStatus.Completed, CompletedYear = 2026, CompletedMonth = 1 },
            new Project { Id = 5, Name = "Early" });
        db.ProjectStages.AddRange(
            new ProjectStage { ProjectId = 1, StageCode = StageCodes.DEVP, SortOrder = 11, Status = StageStatus.InProgress, PlannedDue = new DateOnly(2026, 6, 22) },
            new ProjectStage { ProjectId = 2, StageCode = StageCodes.DEVP, SortOrder = 11, Status = StageStatus.InProgress, PlannedDue = new DateOnly(2027, 2, 20) },
            new ProjectStage { ProjectId = 3, StageCode = StageCodes.DEVP, SortOrder = 11, Status = StageStatus.Completed, PlannedDue = new DateOnly(2026, 1, 1) });
        await db.SaveChangesAsync();
        var library = new FakeLibrary(2026,
            Row(1, "Late devp", ArppCategory.New, 10_000_000m),
            Row(2, "On time devp", ArppCategory.New, 10_000_000m),
            Row(3, "Paid", ArppCategory.New, 10_000_000m),
            Row(4, "Done", ArppCategory.New, 10_000_000m),
            Row(5, "Early", ArppCategory.New, 10_000_000m));
        var fy = new FakeFyUpdate(new[] { 2026 },
            Update(1, "Late devp", ProjectLifecycleStatus.Active, StageCodes.DEVP),
            Update(2, "On time devp", ProjectLifecycleStatus.Active, StageCodes.DEVP),
            Update(3, "Paid", ProjectLifecycleStatus.Active, StageCodes.PAYMENT),
            Update(4, "Done", ProjectLifecycleStatus.Completed, null),
            Update(5, "Early", ProjectLifecycleStatus.Active, StageCodes.SOW));

        var vm = await new ArppAnalyticsService(db, library, fy).BuildAsync(2026, Today);
        var lines = vm.ProjectLines.ToDictionary(line => line.ProjectName);

        Assert.Equal(ArppProgressBucket.UnderDevelopment, lines["Late devp"].Bucket);
        Assert.Equal(new DateOnly(2026, 6, 22), lines["Late devp"].DevelopmentPdc);
        Assert.True(lines["Late devp"].PdcOverdue);
        Assert.False(lines["On time devp"].PdcOverdue);
        // Past Development: completed, with its stage in place of a completion date and no PDC.
        Assert.Equal((ArppProgressBucket.Completed, StageCodes.PAYMENT), (lines["Paid"].Bucket, lines["Paid"].StageCode));
        Assert.Null(lines["Paid"].DevelopmentPdc);
        Assert.Null(lines["Paid"].CompletedLabel);
        Assert.Equal(ArppProgressBucket.Completed, lines["Done"].Bucket);
        Assert.Equal("Jan 2026", lines["Done"].CompletedLabel);
        Assert.Equal(ArppProgressBucket.PreAon, lines["Early"].Bucket);
        // The lines and the cards agree.
        Assert.Equal(vm.SupplyOrderCount, vm.ProjectLines.Count(line => line.Bucket == ArppProgressBucket.UnderDevelopment));
        Assert.Equal(vm.PreAonCount, vm.ProjectLines.Count(line => line.Bucket == ArppProgressBucket.PreAon));
    }

    [Fact]
    public async Task BuildAsync_APastYear_TakesTheCompletionFromTheDatesPosition()
    {
        await using var db = CreateDb();
        // Completed in Feb 2026, reactivated and completed again in Aug 2026: today's record says Aug 2026.
        db.Projects.Add(new Project { Id = 1, Name = "Redone", LifecycleStatus = ProjectLifecycleStatus.Completed, CompletedOn = new DateOnly(2026, 8, 10) });
        await db.SaveChangesAsync();
        var library = new FakeLibrary(2025, Row(1, "Redone", ArppCategory.New, 10_000_000m));
        var fy = new FakeFyUpdate(new[] { 2026, 2025 }, Update(1, "Redone", ProjectLifecycleStatus.Completed, null));
        var positions = new FakePositions(Position(1, LifecycleAsOf.Completed, StagePositionAsOf.None, pastAon: true, supplyOrder: null, completedOn: new DateOnly(2026, 2, 14)));

        var vm = await new ArppAnalyticsService(db, library, fy, positions).BuildAsync(2025, Today);

        Assert.Equal("Feb 2026", vm.ProjectLines.Single().CompletedLabel);
    }

    [Fact]
    public async Task BuildAsync_TheCurrentYear_StaysOnToday()
    {
        await using var db = CreateDb();
        var positions = new FakePositions();
        var library = new FakeLibrary(2026, Row(1, "Now", ArppCategory.New, 10_000_000m));
        var fy = new FakeFyUpdate(new[] { 2026 }, Update(1, "Now", ProjectLifecycleStatus.Active, StageCodes.SOW));

        var vm = await new ArppAnalyticsService(db, library, fy, positions).BuildAsync(2026, Today);

        Assert.Null(vm.AsOfDate);
        Assert.Null(vm.YearEndDate); // no switch for the current year
        Assert.Null(positions.AskedFor);
        Assert.Equal(1, vm.PreAonCount);
    }

    // SECTION: Fixtures
    private static ApplicationDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }

    private static ArppLibraryCurrentRow Row(int projectId, string name, ArppCategory category, decimal ipaCost, string cfa = "HQ", string fund = "Revenue", string dfpds = "Schedule I") =>
        new(projectId, projectId, $"P-{projectId}", name, "Active", projectId.ToString(), null, category, ipaCost, cfa, fund, dfpds, 2026, 1, "ARPP", ArppIssueKind.Original, 0, new DateOnly(2026, 4, 1));

    private static ArppFyProjectUpdateRow Update(
        int projectId,
        string name,
        ProjectLifecycleStatus lifecycle,
        string? stageCode,
        DateOnly? pdc = null,
        DateOnly? supplyOrderDate = null,
        decimal? supplyOrderAmount = null,
        bool archived = false,
        DateOnly? aonDate = null) =>
        new(projectId, projectId, null, name, null, null, null, "Est", aonDate, supplyOrderAmount, ProjectSupplyOrderValueBasis.None, supplyOrderDate, pdc, ArppCategory.New, null, null, lifecycle, archived, stageCode, stageCode ?? "—", 0);

    private static ProjectStage Stage(int projectId, StageStatus status, DateOnly? completedOn) =>
        new() { ProjectId = projectId, StageCode = StageCodes.AON, SortOrder = 3, Status = status, CompletedOn = completedOn };

    private static StagePositionAsOf Known(string code) =>
        new(true, code, StageCodes.DisplayNameOf(code), new[] { new ProjectLifecycleStageSnapshot(code, StageCodes.DisplayNameOf(code), StageStatus.InProgress, 0, null, true) }, false);

    private static StagePositionAsOf Concluded { get; } =
        new(true, null, "Workflow concluded", Array.Empty<ProjectLifecycleStageSnapshot>(), true);

    private static StagePositionAsOf Range(string from, string to) =>
        new(false, null, $"{StageCodes.DisplayNameOf(from)} or {StageCodes.DisplayNameOf(to)}",
            new[] { from, to }.Select((code, index) => new ProjectLifecycleStageSnapshot(code, StageCodes.DisplayNameOf(code), StageStatus.InProgress, index, null, true)).ToArray(), false);

    private static ProjectPositionAsOf Position(int projectId, LifecycleAsOf lifecycle, StagePositionAsOf stage, bool? pastAon, bool? supplyOrder, DateOnly? aonDate = null, DateOnly? soDate = null, DateOnly? completedOn = null) =>
        new(projectId, lifecycle, stage, pastAon, aonDate, false, supplyOrder, soDate, completedOn);

    private sealed class FakePositions : IProjectPositionAsOfService
    {
        private readonly IReadOnlyDictionary<int, ProjectPositionAsOf> _positions;
        public FakePositions(params ProjectPositionAsOf[] positions) => _positions = positions.ToDictionary(position => position.ProjectId);
        public DateOnly? AskedFor { get; private set; }

        public Task<IReadOnlyDictionary<int, ProjectPositionAsOf>> ResolveAsync(IReadOnlyCollection<int> projectIds, DateOnly asOf, CancellationToken cancellationToken = default)
        {
            AskedFor = asOf;
            return Task.FromResult(_positions);
        }
    }

    private sealed class FakeLibrary : IArppLibraryService
    {
        private readonly int _year;
        private readonly IReadOnlyList<ArppLibraryCurrentRow> _rows;
        public FakeLibrary(int year, params ArppLibraryCurrentRow[] rows) { _year = year; _rows = rows; }

        public Task<ArppLibraryCurrentPosition?> GetCurrentPositionAsync(int financialYearStart, string? query, CancellationToken cancellationToken = default) =>
            Task.FromResult<ArppLibraryCurrentPosition?>(new ArppLibraryCurrentPosition(financialYearStart, _rows, Array.Empty<ArppLibraryCurrentRow>(), Array.Empty<ArppLibraryUnlinkedRow>(), 0));

        public Task<ArppLibraryNavigation> GetNavigationAsync(string? query, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArppLibraryDocument?> GetDocumentAsync(long issueId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArppLibraryProjectHistory?> GetProjectHistoryAsync(int projectId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ArppLibraryAttachmentDownload?> OpenAttachmentAsync(long issueId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FakeFyUpdate : IArppFyProjectUpdateService
    {
        private readonly IReadOnlyList<int> _years;
        private readonly IReadOnlyList<ArppFyProjectUpdateRow> _rows;
        public FakeFyUpdate(IReadOnlyList<int> years, params ArppFyProjectUpdateRow[] rows) { _years = years; _rows = rows; }

        public Task<IReadOnlyList<int>> GetAvailableFinancialYearsAsync(CancellationToken cancellationToken = default) => Task.FromResult(_years);

        public Task<ArppFyProjectUpdateReport?> BuildAsync(int financialYearStart, CancellationToken cancellationToken = default) =>
            Task.FromResult<ArppFyProjectUpdateReport?>(new ArppFyProjectUpdateReport(financialYearStart, DateTimeOffset.UtcNow, _rows, Array.Empty<ArppFyReportWarning>(), 0));
    }
    // END SECTION
}
