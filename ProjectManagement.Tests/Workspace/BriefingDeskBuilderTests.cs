using ProjectManagement.Models;
using ProjectManagement.Models.Execution;
using ProjectManagement.Services.Workspace;
using ProjectManagement.ViewModels;
using ProjectManagement.ViewModels.Workspace;
using Xunit;

namespace ProjectManagement.Tests.Workspace;

public sealed class BriefingDeskBuilderTests
{
    private static readonly DateOnly Today = new(2026, 10, 21);

    // SECTION: Projects
    [Fact]
    public void Project_WithFreshUpdateAndFuturePdc_IsBriefReady()
    {
        var desk = Build(projects: new[] { Project(daysSinceUpdate: 3, pdcInDays: 30) });

        var item = Assert.Single(desk.Sections.Single().Items);
        Assert.True(item.IsBriefReady);
        Assert.Equal(1, desk.ReadyCount);
        Assert.All(item.Checks, check => Assert.Equal(BriefingDeskCheckState.Done, check.State));
    }

    [Fact]
    public void Project_WithoutAnyUpdate_IsNotReady_AndAsksForTheWeeklyUpdate()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: null, pdcInDays: 30) }));

        Assert.False(item.IsBriefReady);
        var update = item.Checks.Single(check => check.Key == "update");
        Assert.Equal(BriefingDeskCheckState.Open, update.State);
        Assert.Equal(BriefingDeskRoute.Update, update.Route);
        Assert.Equal("Remark", update.Label);
    }

    [Theory]
    [InlineData(6, true, false, BriefingDeskTone.Neutral)]
    [InlineData(7, true, true, BriefingDeskTone.Warning)]
    [InlineData(9, true, true, BriefingDeskTone.Warning)]
    [InlineData(10, false, false, BriefingDeskTone.Danger)]
    public void Project_RemarkWindow_IsAmberFromSevenDays_AndRedFromTen(int days, bool ready, bool dueSoon, BriefingDeskTone tone)
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: days, pdcInDays: 30) }));

        var update = item.Checks.Single(check => check.Key == "update");
        Assert.Equal(ready, item.IsBriefReady);
        Assert.Equal(dueSoon, update.IsDueSoon);
        Assert.Equal(tone, item.Facts.Single(fact => fact.Text.StartsWith("Remark", StringComparison.Ordinal)).Tone);
        // The box is open from amber, so the PO posts before it turns red.
        Assert.Equal(days >= BriefingDeskBuilder.UpdateDueSoonDays, item.IsUpdateDue);
    }

    [Fact]
    public void Project_Tags_UseOneMeaningPerColour()
    {
        // Red blocks readiness (a missing PDC), a plain fact is neutral (a set PDC, a recent remark).
        var missing = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 2, pdcInDays: null) }));
        var set = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 0, pdcInDays: 30) }));

        Assert.Equal(BriefingDeskTone.Danger, missing.Facts.Single(fact => fact.Key == BriefingDeskFactKeys.Pdc).Tone);
        Assert.Equal(BriefingDeskTone.Neutral, set.Facts.Single(fact => fact.Key == BriefingDeskFactKeys.Pdc).Tone);
        Assert.Equal(BriefingDeskTone.Neutral, set.Facts.Single(fact => fact.Key == BriefingDeskFactKeys.Remark).Tone);
    }

    [Fact]
    public void Project_StageNotConfirmed_IsNotReady_AndAsksForARemarkWithTheTick()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 2, pdcInDays: 30, stageConfirmedDaysAgo: null) }));

        Assert.False(item.IsBriefReady);
        // The remark and the stage are one step: one post with the tick does both.
        Assert.DoesNotContain(item.Checks, check => check.Key == "stage");
        var update = item.Checks.Single(check => check.Key == "update");
        Assert.Equal(BriefingDeskCheckState.Open, update.State);
        Assert.Equal(BriefingDeskRoute.Update, update.Route);
        Assert.Equal("Confirm stage DEVP", update.Label);
        Assert.Contains("Stage is still DEVP · Development", update.Detail);
        Assert.Equal("/Projects/Overview/1", update.SecondaryUrl);
        Assert.Equal(ProjectManagement.Infrastructure.ProjectTab.Name(1), update.SecondaryTarget);
        Assert.True(item.IsUpdateDue);
        // The remark box offers the tick for the current stage.
        Assert.Equal("DEVP", item.StageToConfirm?.Code);
        Assert.Equal("DEVP · Development", item.StageToConfirm?.Label);
    }

    [Fact]
    public void Project_NoRemarkAndNoConfirmation_IsOneStep()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: null, pdcInDays: 30, stageConfirmedDaysAgo: null) }));

        Assert.Equal(1, item.OpenCount);
        var update = item.Checks.Single(check => check.Key == "update");
        Assert.Equal("Remark", update.Label);
        Assert.EndsWith("with the stage ticked.", update.Detail);
    }

    [Fact]
    public void Project_StageConfirmation_LapsesWithTheRemarkWindow()
    {
        var recent = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: 30, stageConfirmedDaysAgo: 9) }));
        var lapsed = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: 30, stageConfirmedDaysAgo: 10) }));

        var recentUpdate = recent.Checks.Single(check => check.Key == "update");
        Assert.Equal(BriefingDeskCheckState.Done, recentUpdate.State);
        Assert.True(recent.IsBriefReady);
        // Due soon is counted from the older of the remark and the confirmation.
        Assert.True(recentUpdate.IsDueSoon);
        Assert.Equal("Posted yesterday, stage confirmed 9 days ago. Post again within 1 day.", recentUpdate.Detail);
        Assert.Equal(BriefingDeskCheckState.Open, lapsed.Checks.Single(check => check.Key == "update").State);
        Assert.False(lapsed.IsBriefReady);
    }

    [Fact]
    public void Project_WithoutACurrentStage_SendsThePoToTheProjectPage()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: null);
        project.Row.CurrentStageCode = "—";

        var item = SingleItem(Build(projects: new[] { project }));

        Assert.Null(item.StageToConfirm);
        var stage = item.Checks.Single(check => check.Key == "stage");
        Assert.Equal(BriefingDeskCheckState.Open, stage.State);
        Assert.Equal("/Projects/Overview/1", stage.SecondaryUrl);
        Assert.DoesNotContain(item.Checks, check => check.Key == "pdc");
    }

    [Fact]
    public void Project_Facts_CarryKeysTheRegisterPlacesThemBy()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 8, pdcInDays: 30) }));

        Assert.Equal(
            new[] { BriefingDeskFactKeys.Stage, BriefingDeskFactKeys.Pdc, BriefingDeskFactKeys.Remark },
            item.Facts.Select(fact => fact.Key));
    }

    [Fact]
    public void Project_CurrentStageWithoutASavedRow_IsNotOfferedForConfirmation()
    {
        // The workflow supplies DEVP as current, but only SO has a saved stage row. A remark cannot
        // be tagged with an unsaved stage, so the box offers no tick and the step sends the PO to
        // the project page to record the stage.
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30, stageConfirmedDaysAgo: null) with
        {
            Stages = new[] { new BriefingDeskStageInput("SO", "Supply Order", StageStatus.Completed, 1) }
        };

        var item = SingleItem(Build(projects: new[] { project }));

        Assert.Null(item.StageToConfirm);
        var stage = item.Checks.Single(check => check.Key == "stage");
        Assert.Equal(BriefingDeskCheckState.Open, stage.State);
        Assert.Equal(BriefingDeskRoute.Direct, stage.Route);
        Assert.Contains("not recorded on the project", stage.Detail);
        Assert.Equal("/Projects/Overview/1", stage.SecondaryUrl);
    }

    [Fact]
    public void Project_ChecksFollowTheOrderThePoWorksThrough()
    {
        var health = new WorkspaceRecordHealthVm
        {
            ProjectId = 1,
            GapDetails = new[] { Gap("L1_COST", "Procurement at a glance", "L1 Cost", 4.17m, "/Projects/Overview/1?oc=procurement#procurement") }
        };

        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: null, health: health) }));

        Assert.Equal(new[] { "update", "pdc", "procurement" }, item.Checks.Select(check => check.Key));
    }

    [Fact]
    public void Project_NextLine_NamesEveryOpenStepBriefly()
    {
        var health = new WorkspaceRecordHealthVm
        {
            ProjectId = 1,
            GapDetails = new[] { Gap("L1_COST", "Procurement at a glance", "L1 Cost", 4.17m, "/Projects/Overview/1?oc=procurement#procurement") }
        };

        var several = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: null, pdcInDays: null, health: health) }));
        var one = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: null) }));

        Assert.Equal("Remark · Set DEVP PDC · Procurement", several.NextStepText);
        Assert.Equal("Set DEVP PDC", one.NextStepText);
    }

    [Theory]
    [InlineData("At least three published, non-archived project documents are required.", "At least three published, non-archived project documents are recommended.")]
    [InlineData("At least one project video is required as supporting evidence.", "At least one project video is recommended as supporting evidence.")]
    [InlineData("Required for every project and must contain a meaningful description.", "Recommended for every project and should contain a meaningful description.")]
    public void Improvements_PutRecordHealthReasonsAsRecommendations(string reason, string expected)
    {
        Assert.Equal(expected, BriefingDeskBuilder.AsSuggestion(reason));
    }

    [Fact]
    public void Project_UpdateOlderThanTheWeeklyWindow_IsNotReady()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: BriefingDeskBuilder.UpdateWindowDays + 1, pdcInDays: 30) }));

        Assert.False(item.IsBriefReady);
    }

    [Fact]
    public void Project_WithUnansweredDirection_AsksForProgressEvenWhenTheUpdateIsFresh()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30);
        var desk = Build(
            projects: new[] { project },
            pendingDirections: new[] { new WorkspaceConferenceDirectionActionVm { Kind = ConferenceItemKind.Project, ItemId = project.Row.ProjectId } });

        var item = SingleItem(desk);
        Assert.False(item.IsBriefReady);
        Assert.True(item.DirectionAwaitingProgress);
        Assert.Equal("Report progress on the direction", item.Checks.Single(check => check.Key == "update").Label);
    }

    [Fact]
    public void Project_WithMissingPdc_OffersThePlanEditorForTheCurrentStage()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: null) }));

        var pdc = item.Checks.Single(check => check.Key == "pdc");
        Assert.Equal(BriefingDeskCheckState.Open, pdc.State);
        Assert.Equal(BriefingDeskRoute.Approval, pdc.Route);
        Assert.Contains("oc=plan&stage=DEVP", pdc.ActionUrl);
        Assert.False(item.IsBriefReady);
    }

    [Fact]
    public void Project_WithMissingPdcAndAPlanWithTheHod_IsDoneAndCountsAsReady()
    {
        var project = Project(daysSinceUpdate: 2, pdcInDays: null) with
        {
            PendingPlanSinceUtc = new DateTimeOffset(2026, 10, 19, 6, 0, 0, TimeSpan.Zero)
        };

        var item = SingleItem(Build(projects: new[] { project }));

        var pdc = item.Checks.Single(check => check.Key == "pdc");
        Assert.Equal(BriefingDeskCheckState.Submitted, pdc.State);
        Assert.Equal("Sent to HoD on 19 Oct 2026", pdc.StateText);
        Assert.Null(pdc.ActionText);
        Assert.True(item.IsBriefReady);
    }

    [Fact]
    public void Project_WithMissingPdcAndPrismsOwnPlanWaiting_AsksNothingAndDoesNotSayThePoSentIt()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 2, pdcInDays: null) with { AutomaticPlan = new(null) } }));

        var pdc = item.Checks.Single(check => check.Key == "pdc");
        Assert.Equal(BriefingDeskCheckState.Submitted, pdc.State);
        Assert.Null(pdc.ActionText);
        Assert.Contains("You can set this date after that decision", pdc.Detail);
        var fact = Assert.Single(item.Facts, fact => fact.Text.Contains("PDC"));
        Assert.Equal(("PDC not set", BriefingDeskTone.Neutral), (fact.Text, fact.Tone));
        Assert.True(item.IsBriefReady);
    }

    [Fact]
    public void AHodWhoLeadsTheProject_CanSetTheDateWhilePrismsPlanWaits()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 2, pdcInDays: null) with { AutomaticPlan = new(null) } }, planDirectSaveRole: true));

        Assert.Equal(BriefingDeskCheckState.Open, item.Checks.Single(check => check.Key == "pdc").State);
    }

    [Theory]
    [InlineData(true, "PRISM proposed")]
    [InlineData(false, "after the HoD decides on PRISM's revised dates")]
    public void Project_WithPassedPdcAndPrismsOwnPlanWaiting_SaysWhatTheHodHas(bool moved, string expected)
    {
        var project = Project(daysSinceUpdate: 2, pdcInDays: -18);
        var pdc = project.Row.CurrentStagePdc!.Value;

        var item = SingleItem(Build(projects: new[] { project with { AutomaticPlan = new(moved ? pdc.AddDays(30) : pdc) } }));

        Assert.Contains(expected, item.Checks.Single(check => check.Key == "pdc").Detail);
        Assert.DoesNotContain(item.Facts, fact => fact.Text.Contains("sent to HoD"));
    }

    [Fact]
    public void Project_WithAPlanWithTheHod_SaysItWasSent_InsteadOfAnAlarm()
    {
        var since = new DateTimeOffset(2026, 10, 19, 6, 0, 0, TimeSpan.Zero);
        var passed = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 2, pdcInDays: -18) with { PendingPlanSinceUtc = since } }));
        var missing = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 2, pdcInDays: null) with { PendingPlanSinceUtc = since } }));

        var passedFact = Assert.Single(passed.Facts, fact => fact.Text.Contains("PDC"));
        Assert.Equal("Revised PDC sent to HoD on 19 Oct 2026", passedFact.Text);
        Assert.Equal(BriefingDeskTone.Neutral, passedFact.Tone);
        Assert.Equal(BriefingDeskCheckState.Done, passed.Checks.Single(check => check.Key == "pdc").State);

        var missingFact = Assert.Single(missing.Facts, fact => fact.Text.Contains("PDC"));
        Assert.Equal("PDC sent to HoD on 19 Oct 2026", missingFact.Text);
        Assert.Equal(BriefingDeskTone.Neutral, missingFact.Tone);
    }

    [Fact]
    public void Project_WithPassedPdc_IsAPlainDateThatNeverBlocksReadiness()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 2, pdcInDays: -18) }));

        // An overdue PDC is no concern on the desk: a neutral date, a done step, no alarm.
        Assert.True(item.IsBriefReady);
        var pdc = item.Checks.Single(check => check.Key == "pdc");
        Assert.Equal(BriefingDeskCheckState.Done, pdc.State);
        Assert.Contains("has passed", pdc.Detail);
        var fact = Assert.Single(item.Facts, fact => fact.Text.Contains("PDC"));
        Assert.Equal("PDC 03 Oct 2026", fact.Text);
        Assert.Equal(BriefingDeskTone.Neutral, fact.Tone);
    }

    [Fact]
    public void Project_MissingActualStart_IsNeverAskedFor()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: 30, startMissing: true) }));

        Assert.True(item.IsBriefReady);
        Assert.DoesNotContain(item.Checks, check => check.Key == "start");
    }

    [Fact]
    public void Project_MissingCompletionDates_AreAnOptionalImprovement()
    {
        var health = new WorkspaceRecordHealthVm
        {
            ProjectId = 1,
            HealthPercent = 70,
            GapDetails = new[]
            {
                Gap("IPA_ACTUAL_COMPLETION", "Historical stage completion dates", "IPA — Actual Completion", 5m, "/Projects/Overview/1?oc=actuals#timeline"),
                Gap("AON_ACTUAL_COMPLETION", "Historical stage completion dates", "AON — Actual Completion", 5m, "/Projects/Overview/1?oc=actuals#timeline")
            }
        };

        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: 30, health: health) }));

        // A gap to fill when convenient: listed first among the improvements, never blocking.
        Assert.True(item.IsBriefReady);
        Assert.DoesNotContain(item.Checks, check => check.Key == "completion");
        var completion = Assert.Single(item.Improvements);
        Assert.Equal("completion", completion.Key);
        Assert.False(completion.IsRequired);
        Assert.Equal(BriefingDeskCheckState.Open, completion.State);
        Assert.Equal("2 stage completion dates missing", completion.Label);
        Assert.Contains("IPA, AON", completion.Detail);
        Assert.Equal("/Projects/Overview/1?oc=actuals#timeline", completion.ActionUrl);
    }

    [Fact]
    public void Project_MissingCompletionDates_WithACorrectionWithTheHod_AreDone()
    {
        var health = CompletionGaps("IPA");
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30, health: health) with
        {
            PendingCorrection = Correction("IPA")
        };

        var item = SingleItem(Build(projects: new[] { project }));

        var completion = item.Improvements.Single(check => check.Key == "completion");
        Assert.Equal(BriefingDeskCheckState.Submitted, completion.State);
        Assert.Equal("Sent to HoD on 20 Oct 2026", completion.StateText);
        Assert.True(item.IsBriefReady);
    }

    [Fact]
    public void Project_OneMissingCompletionDate_IsNamedInTheStep()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: 30, health: CompletionGaps("IPA")) }));

        var completion = item.Improvements.Single(check => check.Key == "completion");
        Assert.Equal("IPA completion date missing", completion.Label);
        Assert.Equal(BriefingDeskCheckState.Open, completion.State);
    }

    [Fact]
    public void Project_ACorrectionForOtherStages_DoesNotAnswerAMissingCompletionDate()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30, health: CompletionGaps("IPA")) with
        {
            // Proposes only DEVP's completion; IPA is still missing.
            PendingCorrection = Correction("DEVP")
        };

        var item = SingleItem(Build(projects: new[] { project }));

        var completion = item.Improvements.Single(check => check.Key == "completion");
        Assert.Equal(BriefingDeskCheckState.Open, completion.State);
        Assert.Equal("IPA completion date missing", completion.Label);
        Assert.Contains("does not include IPA", completion.Detail);
        Assert.True(item.IsBriefReady);
    }

    [Fact]
    public void Project_ACorrectionCoveringSomeStages_ListsOnlyTheRest()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30, health: CompletionGaps("IPA", "AON", "BID")) with
        {
            PendingCorrection = Correction("IPA")
        };

        var completion = SingleItem(Build(projects: new[] { project })).Improvements.Single(check => check.Key == "completion");

        Assert.Equal(BriefingDeskCheckState.Open, completion.State);
        Assert.Equal("2 stage completion dates missing", completion.Label);
        Assert.Contains("AON, BID", completion.Detail);
        Assert.DoesNotContain("IPA", completion.Detail);
    }

    [Fact]
    public void Project_IpaCompletionFromArpp_IsNeverAStep()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30, health: CompletionGaps("IPA", "AON")) with
        {
            IpaCompletionFromArpp = true
        };

        var completion = SingleItem(Build(projects: new[] { project })).Improvements.Single(check => check.Key == "completion");

        // The ARPP record supplies IPA's date and the editor locks it; only AON is asked for.
        Assert.Equal("AON completion date missing", completion.Label);
    }

    [Fact]
    public void Project_IpaCompletionFromArpp_AloneLeavesTheProjectReady()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30, health: CompletionGaps("IPA")) with
        {
            IpaCompletionFromArpp = true
        };

        var item = SingleItem(Build(projects: new[] { project }));

        Assert.DoesNotContain(item.Improvements, check => check.Key == "completion");
        Assert.True(item.IsBriefReady);
    }

    [Fact]
    public void Project_ACorrectionNeedingResubmission_AsksThePoToReviewIt()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30, health: CompletionGaps("IPA")) with
        {
            PendingCorrection = Correction("IPA") with { NeedsResubmission = true }
        };

        var item = SingleItem(Build(projects: new[] { project }));

        var completion = item.Improvements.Single(check => check.Key == "completion");
        Assert.Equal(BriefingDeskCheckState.Open, completion.State);
        Assert.Equal("Review your date correction", completion.Label);
        Assert.Equal("Review", completion.ActionText);
        Assert.Equal("Opens the date editor", completion.RouteHint);
        Assert.True(item.IsBriefReady);
    }

    [Fact]
    public void Project_ACorrectionNeedingResubmission_IsAStepEvenWithNoMissingCompletionDate()
    {
        // For example the PO proposed a different date for a recorded completion, then the
        // HoD published another date directly: no gap, but the correction cannot be approved.
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30) with
        {
            PendingCorrection = Correction("IPA") with { NeedsResubmission = true }
        };

        var item = SingleItem(Build(projects: new[] { project }));

        var review = item.Improvements.Single(check => check.Key == "completion");
        Assert.Equal("Review your date correction", review.Label);
        Assert.Equal(BriefingDeskCheckState.Open, review.State);
        Assert.Equal("/Projects/Overview/1?oc=actuals#timeline", review.ActionUrl);
        Assert.True(item.IsBriefReady);
    }

    [Fact]
    public void Project_ACurrentCorrectionWithNoMissingCompletionDate_AddsNoStep()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30) with { PendingCorrection = Correction("IPA") };

        var item = SingleItem(Build(projects: new[] { project }));

        Assert.DoesNotContain(item.Improvements, check => check.Key == "completion");
        Assert.True(item.IsBriefReady);
    }

    [Fact]
    public void Project_PendingPlanWithAFuturePdc_StaysDoneWithThePdc()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30) with
        {
            PendingPlanSinceUtc = new DateTimeOffset(2026, 10, 19, 6, 0, 0, TimeSpan.Zero)
        };

        var item = SingleItem(Build(projects: new[] { project }));

        var pdc = item.Checks.Single(check => check.Key == "pdc");
        Assert.Equal(BriefingDeskCheckState.Done, pdc.State);
        Assert.Equal("DEVP PDC 20 Nov 2026", pdc.Label);
        Assert.Contains(item.Facts, fact => fact.Text == "PDC 20 Nov 2026" && fact.Tone == BriefingDeskTone.Neutral);
    }

    [Fact]
    public void Project_PassedPdc_RaisesNoRedTag()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 2, pdcInDays: -18) }));

        Assert.DoesNotContain(item.Facts, fact => fact.Text.Contains("overdue", StringComparison.Ordinal));
        Assert.DoesNotContain(item.Facts, fact => fact.Tone == BriefingDeskTone.Danger);
        Assert.All(item.Facts, fact => Assert.Null(fact.Url));
    }

    [Fact]
    public void Project_StageTag_NamesTheStage()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: 30) }));

        Assert.Equal("DEVP · Development · 40 days", item.Facts[0].Text);
        Assert.Equal("DEVP", BriefingDeskBuilder.StageLabel("DEVP", "DEVP"));
        Assert.Equal("DEVP", BriefingDeskBuilder.StageLabel("DEVP", null));
    }

    [Fact]
    public void Project_TagsThatAStepRepeats_AreMarkedCovered()
    {
        var withPdc = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: 30) }));
        var passed = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: -5) }));

        // The PDC and update tags repeat the PDC and update steps; the stage tag has no step.
        Assert.True(withPdc.Facts.Single(fact => fact.Text.StartsWith("PDC", StringComparison.Ordinal)).CoveredByStep);
        Assert.True(withPdc.Facts.Single(fact => fact.Text.StartsWith("Remark", StringComparison.Ordinal)).CoveredByStep);
        Assert.False(withPdc.Facts[0].CoveredByStep);

        // A passed PDC is a plain date with a done step, so the step covers it too.
        Assert.True(passed.Facts.Single(fact => fact.Text.StartsWith("PDC", StringComparison.Ordinal)).CoveredByStep);
    }

    [Fact]
    public void Idea_DocumentCount_ShowsOnlyWhenThereAreDocuments()
    {
        var none = SingleItem(Build(ideas: new[] { new BriefingDeskIdeaInput(Idea(1, needsUpdate: false)) }));
        var some = Idea(2, needsUpdate: false);
        some.DocumentCount = 3;
        var withDocs = SingleItem(Build(ideas: new[] { new BriefingDeskIdeaInput(some) }));

        Assert.DoesNotContain(none.Facts, fact => fact.Text.Contains("document", StringComparison.Ordinal));
        Assert.Contains(withDocs.Facts, fact => fact.Text == "3 documents");
    }

    [Fact]
    public void Task_OverdueDueTag_IsCoveredByTheOverdueStep_UnlessBlocked()
    {
        var overdue = SingleItem(Build(tasks: new[] { TaskInput(ActionTaskStatuses.InProgress, overdueDays: 4, progressDaysAgo: 1) }));
        var blocked = SingleItem(Build(tasks: new[] { TaskInput(ActionTaskStatuses.Blocked, overdueDays: 4, progressDaysAgo: 1) }));

        Assert.True(overdue.Facts.Single(fact => fact.Text.StartsWith("Due", StringComparison.Ordinal)).CoveredByStep);
        Assert.False(blocked.Facts.Single(fact => fact.Text.StartsWith("Due", StringComparison.Ordinal)).CoveredByStep);
    }

    [Fact]
    public void Project_RecordHealth_IsNotAHeaderTag()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: 30) }));

        Assert.DoesNotContain(item.Facts, fact => fact.Text.StartsWith("Records", StringComparison.Ordinal));
        Assert.Equal(100, item.RecordHealthPercent);
    }

    [Fact]
    public void Project_UpdateBox_IsDueOnlyWhenTheUpdateIsOpen()
    {
        var fresh = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 2, pdcInDays: 30) }));
        var stale = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 9, pdcInDays: 30) }));

        Assert.False(fresh.IsUpdateDue);
        Assert.True(stale.IsUpdateDue);
    }

    [Fact]
    public void UpdateBox_IsDueForADirection_AndStaleTaskProgress_ButNotAQuietIdeaOrASubmittedTask()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30);
        var withDirection = SingleItem(Build(
            projects: new[] { project },
            pendingDirections: new[] { new WorkspaceConferenceDirectionActionVm { Kind = ConferenceItemKind.Project, ItemId = project.Row.ProjectId } }));
        Assert.True(withDirection.IsUpdateDue);

        // An idea's note is optional unless a conference direction waits for one.
        var ideas = Build(
                ideas: new[] { new BriefingDeskIdeaInput(Idea(1, needsUpdate: true)), new BriefingDeskIdeaInput(Idea(2, needsUpdate: false)) },
                pendingDirections: new[] { new WorkspaceConferenceDirectionActionVm { Kind = ConferenceItemKind.ProjectIdea, ItemId = 2 } })
            .Sections.Single().Items;
        Assert.False(ideas.Single(item => item.ItemId == 1).IsUpdateDue);
        Assert.True(ideas.Single(item => item.ItemId == 2).IsUpdateDue);

        Assert.True(SingleItem(Build(tasks: new[] { TaskInput(ActionTaskStatuses.InProgress, overdueDays: 0, progressDaysAgo: 12) })).IsUpdateDue);
        Assert.False(SingleItem(Build(tasks: new[] { TaskInput(ActionTaskStatuses.InProgress, overdueDays: 0, progressDaysAgo: 2) })).IsUpdateDue);
        Assert.False(SingleItem(Build(tasks: new[] { TaskInput(ActionTaskStatuses.Submitted, overdueDays: 0, progressDaysAgo: null) })).IsUpdateDue);
    }

    [Fact]
    public void Project_ProcurementGaps_AreARequiredStep_OtherGapsAreImprovements()
    {
        var health = new WorkspaceRecordHealthVm
        {
            ProjectId = 1,
            HealthPercent = 33,
            GapDetails = new[]
            {
                Gap("L1_COST", "Procurement at a glance", "L1 Cost", 4.17m, "/Projects/Overview/1?oc=procurement#procurement"),
                Gap("PNC_COST", "Procurement at a glance", "PNC Cost", 4.17m, "/Projects/Overview/1?oc=procurement#procurement"),
                Gap("DOCS", "Published project documents", "1 additional project document", 5m, "/Projects/1/Documents"),
                Gap("CURRENT_STAGE_PDC", "Current-stage timeline (PDC)", "DEVP — PDC", 9m, "/Projects/Overview/1?oc=actuals#timeline")
            }
        };
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30, health: health);

        var item = SingleItem(Build(projects: new[] { project }));

        // Missing procurement for completed stages blocks readiness; other gaps never do.
        Assert.False(item.IsBriefReady);
        var procurement = item.Checks.Single(check => check.Key == "procurement");
        Assert.True(procurement.IsRequired);
        Assert.Equal(BriefingDeskCheckState.Open, procurement.State);
        Assert.Equal("2 procurement entries missing", procurement.Label);
        Assert.Contains("L1 Cost", procurement.Detail);
        Assert.Equal("Update procurement", procurement.ActionText);
        var improvement = Assert.Single(item.Improvements);
        Assert.Equal("1 additional project document", improvement.Label);
        Assert.Equal(BriefingDeskRoute.Approval, improvement.Route);
        Assert.DoesNotContain(item.Improvements, check => check.Label.Contains("PDC"));
        Assert.All(item.Improvements, check => Assert.False(check.IsRequired));
    }

    [Fact]
    public void Project_MediaGaps_LinkWithTheDeskAsTheReturnAddress()
    {
        var health = new WorkspaceRecordHealthVm
        {
            ProjectId = 1,
            HealthPercent = 50,
            GapDetails = new[]
            {
                Gap("PHOTOS", "Supporting media", "3 additional project photos", 6m, "/Projects/1/Photos"),
                Gap("VIDEO", "Supporting media", "Project video", 4m, "/Projects/1/Videos"),
                Gap("DOCS", "Published project documents", "1 additional project document", 5m, "/Projects/1/Documents")
            }
        };
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30, health: health);

        var item = SingleItem(Build(projects: new[] { project }));

        var returnUrl = Uri.EscapeDataString(WorkspaceRouteHelper.BriefingDeskItem("desk-project-1"));
        Assert.Equal($"/Projects/1/Photos?returnUrl={returnUrl}", item.Improvements.Single(check => check.Label == "3 additional project photos").ActionUrl);
        Assert.Equal($"/Projects/1/Videos?returnUrl={returnUrl}", item.Improvements.Single(check => check.Label == "Project video").ActionUrl);
        Assert.Equal("/Projects/1/Documents", item.Improvements.Single(check => check.Label == "1 additional project document").ActionUrl);
        Assert.All(
            item.Improvements.Where(check => check.ActionUrl.Contains("returnUrl=")),
            check => Assert.Equal(BriefingDeskRoute.Direct, check.Route));
    }

    [Fact]
    public void Project_ProcurementGap_OpensTheDeskPanelWhenTheEditorIsLoaded()
    {
        var health = new WorkspaceRecordHealthVm
        {
            ProjectId = 1,
            HealthPercent = 60,
            GapDetails = new[]
            {
                Gap("L1_COST", "Procurement at a glance", "L1 Cost", 4.17m, "/Projects/Overview/1?oc=procurement#procurement"),
                Gap("DOCS", "Published project documents", "1 additional project document", 5m, "/Projects/1/Documents")
            }
        };
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30, health: health) with
        {
            ProcurementEdit = new ProjectManagement.ViewModels.ProcurementEditVm()
        };

        var item = SingleItem(Build(projects: new[] { project }));

        Assert.Equal("desk-project-1-procurement", item.ProcurementPanelId);
        Assert.Equal("desk-project-1-procurement", item.Checks.Single(check => check.Key == "procurement").PanelId);
        Assert.Null(item.Improvements.Single(check => check.Route == BriefingDeskRoute.Approval).PanelId);
    }

    [Fact]
    public void Project_ProcurementGap_FallsBackToTheLinkWithoutAnEditor()
    {
        var health = new WorkspaceRecordHealthVm
        {
            ProjectId = 1,
            GapDetails = new[] { Gap("L1_COST", "Procurement at a glance", "L1 Cost", 4.17m, "/Projects/Overview/1?oc=procurement#procurement") }
        };

        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: 30, health: health) }));

        Assert.Null(item.ProcurementPanelId);
        var procurement = item.Checks.Single(check => check.Key == "procurement");
        Assert.Null(procurement.PanelId);
        Assert.Contains("oc=procurement", procurement.ActionUrl);
    }

    // SECTION: Current-stage plan form
    [Fact]
    public void Project_MissingPdc_OffersTheShortPlanForm_WhenThePlanIsClean()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: null) with { PlanEditor = Editor() };

        var item = SingleItem(Build(projects: new[] { project }));

        var panel = Assert.IsType<BriefingDeskPlanPanelVm>(item.PlanPanel);
        Assert.Equal("desk-project-1-plan", panel.PanelId);
        Assert.Equal("DEVP", panel.StageCode);
        Assert.Equal("token-1", panel.EditToken);
        Assert.StartsWith("/Workspace?", panel.ReturnUrl);
        Assert.Equal("desk-project-1-plan", item.Checks.Single(check => check.Key == "pdc").PanelId);
        // The panel asks whether the stage is right before taking a PDC for it.
        Assert.Equal("DEVP · Development", panel.StageLabel);
        Assert.Equal("/Projects/Overview/1", panel.ProjectPageUrl);
        Assert.Equal(ProjectManagement.Infrastructure.ProjectTab.Name(1), panel.ProjectTabName);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("pending")]
    [InlineData("locked")]
    [InlineData("blocked")]
    public void Project_ShortPlanForm_IsWithheldWhenOtherChangesWouldRideAlong(string condition)
    {
        var state = condition switch
        {
            "draft" => new PlanEditorStateVm { HasMyDraft = true, EditToken = "t" },
            "pending" => new PlanEditorStateVm { HasPendingSubmission = true, EditToken = "t" },
            "locked" => new PlanEditorStateVm { IsLocked = true, EditToken = "t" },
            _ => new PlanEditorStateVm { CanSubmit = false, EditToken = "t" }
        };
        var project = Project(daysSinceUpdate: 1, pdcInDays: null) with { PlanEditor = Editor(state) };

        var item = SingleItem(Build(projects: new[] { project }));

        Assert.Null(item.PlanPanel);
        var pdc = item.Checks.Single(check => check.Key == "pdc");
        Assert.Null(pdc.PanelId);
        Assert.Contains("oc=plan", pdc.ActionUrl);
    }

    [Fact]
    public void Project_ShortPlanForm_IsWithheldForDirectSaveRoles()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: null) with { PlanEditor = Editor() };

        var desk = BriefingDeskBuilder.Build(new BriefingDeskInput(
            Today,
            new[] { project },
            Array.Empty<BriefingDeskIdeaInput>(),
            Array.Empty<BriefingDeskTaskInput>(),
            Array.Empty<WorkspaceConferenceDirectionActionVm>(),
            null,
            Array.Empty<BriefingDeskWaitingVm>(),
            PlanDirectSaveRole: true));

        var item = SingleItem(desk);
        Assert.Null(item.PlanPanel);
        var pdc = item.Checks.Single(check => check.Key == "pdc");
        Assert.Null(pdc.PanelId);
        Assert.Contains("oc=plan", pdc.ActionUrl);
    }

    [Fact]
    public void Project_PassedPdc_HasNoPlanForm()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: -5) with { PlanEditor = Editor() };

        var item = SingleItem(Build(projects: new[] { project }));

        Assert.Null(item.PlanPanel);
    }

    [Fact]
    public void Project_FuturePdc_HasNoPlanForm()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30) with { PlanEditor = Editor() };

        var item = SingleItem(Build(projects: new[] { project }));

        Assert.Null(item.PlanPanel);
    }

    private static PlanEditorVm Editor(PlanEditorStateVm? state = null)
        => new()
        {
            State = state ?? new PlanEditorStateVm { EditToken = "token-1" },
            Exact = new PlanEditVm
            {
                ProjectId = 1,
                Rows = new()
                {
                    new PlanEditVm.PlanEditRow { Code = "SO", Name = "Supply Order", Status = StageStatus.Completed },
                    new PlanEditVm.PlanEditRow { Code = "DEVP", Name = "Development", Status = StageStatus.InProgress, PlannedStart = new DateOnly(2026, 2, 1) }
                }
            }
        };

    [Fact]
    public void Project_StageStrip_MarksPastCurrentAndFutureStages()
    {
        var item = SingleItem(Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: 30) }));

        Assert.Equal(new[] { "SO", "DEVP", "ATP" }, item.Strip.Select(step => step.Label));
        Assert.Equal(
            new[] { BriefingDeskStepState.Past, BriefingDeskStepState.Current, BriefingDeskStepState.Future },
            item.Strip.Select(step => step.State));
    }

    // SECTION: Ideas
    [Fact]
    public void Idea_NeedsThePoOnlyForAnUnansweredDirection()
    {
        var desk = Build(
            ideas: new[]
            {
                new BriefingDeskIdeaInput(Idea(1, needsUpdate: true)),
                new BriefingDeskIdeaInput(Idea(2, needsUpdate: false))
            },
            pendingDirections: new[] { new WorkspaceConferenceDirectionActionVm { Kind = ConferenceItemKind.ProjectIdea, ItemId = 2 } });

        var section = desk.Sections.Single();
        Assert.Equal(ConferenceItemKind.ProjectIdea, section.Kind);
        // No 15-day rule: an idea quiet for a month asks nothing.
        var quiet = section.Items.Single(item => item.ItemId == 1);
        Assert.True(quiet.IsBriefReady);
        Assert.StartsWith("Optional.", quiet.Checks.Single().Detail, StringComparison.Ordinal);
        // A conference direction must be answered with a note.
        var directed = section.Items.Single(item => item.ItemId == 2);
        Assert.False(directed.IsBriefReady);
        Assert.Equal("Reply to the conference direction", directed.Checks.Single().Label);
        Assert.Equal(2, section.Items.First().ItemId);
    }

    // SECTION: Tasks
    [Fact]
    public void Task_OverdueAndNotBlocked_NeedsSubmitOrBlock()
    {
        var item = SingleItem(Build(tasks: new[] { TaskInput(ActionTaskStatuses.InProgress, overdueDays: 3, progressDaysAgo: 1) }));

        Assert.False(item.IsBriefReady);
        Assert.Equal(BriefingDeskCheckState.Open, item.Checks.Single(check => check.Key == "due").State);
        Assert.True(item.CanSubmitTask);
        Assert.True(item.CanFlagTaskBlocked);
    }

    [Fact]
    public void Task_FlaggedBlockedWithRecentProgress_IsReady()
    {
        var item = SingleItem(Build(tasks: new[] { TaskInput(ActionTaskStatuses.Blocked, overdueDays: 3, progressDaysAgo: 2) }));

        Assert.True(item.IsBriefReady);
        Assert.False(item.CanFlagTaskBlocked);
        Assert.Equal(BriefingDeskStepState.Blocked, item.Strip[1].State);
    }

    [Fact]
    public void Task_Submitted_WaitsOnTheAssignerAndIsReady()
    {
        var item = SingleItem(Build(tasks: new[] { TaskInput(ActionTaskStatuses.Submitted, overdueDays: 0, progressDaysAgo: null) }));

        Assert.True(item.IsBriefReady);
        var closure = Assert.Single(item.Checks);
        Assert.Equal(BriefingDeskCheckState.Submitted, closure.State);
        Assert.Equal("Sent to assigner on 20 Oct 2026", closure.StateText);
        Assert.False(item.CanSubmitTask);
    }

    [Fact]
    public void Task_WithoutRecentProgress_IsNotReady()
    {
        var item = SingleItem(Build(tasks: new[] { TaskInput(ActionTaskStatuses.Assigned, overdueDays: 0, progressDaysAgo: 12) }));

        Assert.False(item.IsBriefReady);
        Assert.Equal(BriefingDeskCheckState.Open, item.Checks.Single(check => check.Key == "update").State);
    }

    // SECTION: Desk composition
    [Fact]
    public void Sections_FollowConferenceOrder_AndEmptySectionsAreOmitted()
    {
        var desk = Build(
            projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: 30) },
            tasks: new[] { TaskInput(ActionTaskStatuses.Assigned, overdueDays: 0, progressDaysAgo: 1) });

        Assert.Equal(new[] { ConferenceItemKind.Project, ConferenceItemKind.ActionTask }, desk.Sections.Select(section => section.Kind));
        Assert.Equal(2, desk.TotalCount);
    }

    [Fact]
    public void ConferenceItem_IsAttachedForTheComdtPreview()
    {
        var project = Project(daysSinceUpdate: 1, pdcInDays: 30);
        var conference = new OfficerConferenceVm
        {
            Sections = new[]
            {
                new OfficerConferenceSectionVm
                {
                    Kind = ConferenceItemKind.Project,
                    Items = new[]
                    {
                        new OfficerConferenceItemVm
                        {
                            Kind = ConferenceItemKind.Project,
                            ItemId = project.Row.ProjectId,
                            CurrentStateName = "Development",
                            LatestDirection = new ConferenceDirectionVm { Body = "Start trials", CreatedAtUtc = new DateTime(2026, 10, 8, 5, 0, 0, DateTimeKind.Utc) }
                        }
                    }
                }
            }
        };

        var item = SingleItem(Build(projects: new[] { project }, conference: conference));

        Assert.NotNull(item.Conference);
        Assert.Equal("Start trials", item.Direction?.Body);
    }

    // SECTION: Recently completed projects
    [Fact]
    public void RecentlyCompletedProjects_AreListedApart_AndNeverCountTowardsReadiness()
    {
        var conference = new OfficerConferenceVm
        {
            Sections = new[]
            {
                new OfficerConferenceSectionVm
                {
                    Kind = ConferenceItemKind.Project,
                    Items = new[]
                    {
                        new OfficerConferenceItemVm { Kind = ConferenceItemKind.Project, ItemId = 1, Title = "Active project" },
                        new OfficerConferenceItemVm
                        {
                            Kind = ConferenceItemKind.Project, ItemId = 40, Title = "VROP Myanmar 2025", IsRecentlyCompleted = true,
                            CurrentContext = "Completed in 2026",
                            LatestDirection = new ConferenceDirectionVm { Body = "Share lessons learnt", CreatedAtUtc = new DateTime(2026, 10, 1, 5, 0, 0, DateTimeKind.Utc) }
                        },
                        new OfficerConferenceItemVm { Kind = ConferenceItemKind.Project, ItemId = 41, Title = "VROP Sri Lanka 2025", IsRecentlyCompleted = true }
                    }
                }
            }
        };

        var desk = Build(projects: new[] { Project(daysSinceUpdate: 1, pdcInDays: 30) }, conference: conference);

        Assert.Equal(1, desk.TotalCount);
        Assert.Equal(2, desk.RecentlyCompleted.Count);
        var withDirection = desk.RecentlyCompleted[0];
        Assert.Equal(40, withDirection.ItemId);
        Assert.False(withDirection.IsBriefReady);
        Assert.Equal("Report progress on the direction", Assert.Single(withDirection.Checks).Label);
        Assert.Contains(withDirection.Facts, fact => fact.Text == "Completed in 2026");
        Assert.True(desk.RecentlyCompleted[1].IsBriefReady);
        Assert.Empty(desk.RecentlyCompleted[1].Checks);
    }

    [Fact]
    public void RecentlyCompletedProject_WithProgressAfterTheDirection_IsSettled()
    {
        var conference = new OfficerConferenceVm
        {
            Sections = new[]
            {
                new OfficerConferenceSectionVm
                {
                    Kind = ConferenceItemKind.Project,
                    Items = new[]
                    {
                        new OfficerConferenceItemVm
                        {
                            Kind = ConferenceItemKind.Project, ItemId = 40, Title = "VROP Myanmar 2025", IsRecentlyCompleted = true,
                            LatestDirection = new ConferenceDirectionVm { Body = "Share lessons learnt" },
                            ProgressEntries = new[] { new ConferenceProgressEntryVm { Label = "Project Officer", Body = "Lessons learnt shared.", ActivityAtUtc = new DateTime(2026, 10, 15, 5, 0, 0, DateTimeKind.Utc) } }
                        }
                    }
                }
            }
        };

        var desk = Build(conference: conference);

        Assert.True(Assert.Single(desk.RecentlyCompleted).IsBriefReady);
        Assert.Empty(desk.Sections);
    }

    [Theory]
    [InlineData("placeholder")]
    [InlineData("mco-only")]
    public void RecentlyCompletedProject_PlaceholderOrMcoEntry_StillAwaitsThePo(string entries)
    {
        var placeholder = new ConferenceProgressEntryVm
        {
            Label = "Project Officer",
            EmptyText = "Progress update awaited. No Project Officer remark has been recorded since the direction was issued."
        };
        var mco = new ConferenceProgressEntryVm { Label = "MCO", Body = "Vendor paperwork filed.", ActivityAtUtc = new DateTime(2026, 10, 15, 5, 0, 0, DateTimeKind.Utc) };
        var conference = new OfficerConferenceVm
        {
            Sections = new[]
            {
                new OfficerConferenceSectionVm
                {
                    Kind = ConferenceItemKind.Project,
                    Items = new[]
                    {
                        new OfficerConferenceItemVm
                        {
                            Kind = ConferenceItemKind.Project, ItemId = 40, Title = "VROP Myanmar 2025", IsRecentlyCompleted = true,
                            LatestDirection = new ConferenceDirectionVm { Body = "Share lessons learnt" },
                            ProgressEntries = entries == "placeholder" ? new[] { placeholder } : new[] { placeholder, mco }
                        }
                    }
                }
            }
        };

        var item = Assert.Single(Build(conference: conference).RecentlyCompleted);

        Assert.False(item.IsBriefReady);
        Assert.True(item.DirectionAwaitingProgress);
        Assert.Equal("Report progress on the direction", Assert.Single(item.Checks).Label);
    }

    // SECTION: Builders
    private static BriefingDeskVm Build(
        IReadOnlyList<BriefingDeskProjectInput>? projects = null,
        IReadOnlyList<BriefingDeskIdeaInput>? ideas = null,
        IReadOnlyList<BriefingDeskTaskInput>? tasks = null,
        IReadOnlyList<WorkspaceConferenceDirectionActionVm>? pendingDirections = null,
        OfficerConferenceVm? conference = null,
        bool planDirectSaveRole = false)
        => BriefingDeskBuilder.Build(new BriefingDeskInput(
            Today,
            projects ?? Array.Empty<BriefingDeskProjectInput>(),
            ideas ?? Array.Empty<BriefingDeskIdeaInput>(),
            tasks ?? Array.Empty<BriefingDeskTaskInput>(),
            pendingDirections ?? Array.Empty<WorkspaceConferenceDirectionActionVm>(),
            conference,
            Array.Empty<BriefingDeskWaitingVm>(),
            planDirectSaveRole));

    private static BriefingDeskItemVm SingleItem(BriefingDeskVm desk)
        => Assert.Single(Assert.Single(desk.Sections).Items);

    // The stage is confirmed with the latest remark unless a test says otherwise (pass
    // stageConfirmedDaysAgo: null for an unconfirmed stage).
    private static BriefingDeskProjectInput Project(
        int? daysSinceUpdate,
        int? pdcInDays,
        WorkspaceRecordHealthVm? health = null,
        bool startMissing = false,
        int? stageConfirmedDaysAgo = int.MinValue)
    {
        var confirmedDays = stageConfirmedDaysAgo == int.MinValue ? daysSinceUpdate : stageConfirmedDaysAgo;
        var row = new WorkspaceProjectMatrixRowVm
        {
            ProjectId = 1,
            ProjectName = "VR Based BFSR",
            CurrentStageCode = "DEVP",
            CurrentStageName = "Development",
            DaysInCurrentStage = 40,
            CurrentStagePdc = pdcInDays is int days ? Today.AddDays(days) : null,
            DaysUntilCurrentStagePdc = pdcInDays,
            DaysSinceLastPoRemark = daysSinceUpdate,
            // Noon IST on that day (06:30 UTC), so the IST date is the intended one.
            CurrentStageConfirmedAtUtc = confirmedDays is int confirmed
                ? Today.AddDays(-confirmed).ToDateTime(new TimeOnly(6, 30), DateTimeKind.Utc)
                : null,
            HasOverdueCurrentStage = pdcInDays is < 0,
            IsCurrentStagePdcMissing = pdcInDays is null,
            IsCurrentStageStartMissing = startMissing,
            RecordHealthPercent = health?.HealthPercent ?? 100,
            RecordHealth = health ?? new WorkspaceRecordHealthVm { ProjectId = 1, HealthPercent = 100 },
            OpenUrl = "/Projects/Overview/1"
        };
        var stages = new[]
        {
            new BriefingDeskStageInput("SO", "Supply Order", StageStatus.Completed, 1),
            new BriefingDeskStageInput("DEVP", "Development", StageStatus.InProgress, 2),
            new BriefingDeskStageInput("ATP", "Acceptance Testing", StageStatus.NotStarted, 3)
        };
        return new BriefingDeskProjectInput(row, stages);
    }

    private static BriefingDeskPendingCorrection Correction(params string[] completionStages)
        => new(
            new DateTimeOffset(2026, 10, 20, 6, 0, 0, TimeSpan.Zero),
            completionStages.ToHashSet(StringComparer.OrdinalIgnoreCase),
            NeedsResubmission: false);

    // Completion-date gaps as ProjectRecordHealthService produces them.
    private static WorkspaceRecordHealthVm CompletionGaps(params string[] stages)
        => new()
        {
            ProjectId = 1,
            HealthPercent = 80,
            GapDetails = stages
                .Select(stage => Gap($"{stage}_ACTUAL_COMPLETION", "Historical stage completion dates", $"{stage} — Actual Completion", 5m, "/Projects/Overview/1?oc=actuals#timeline", stage))
                .ToArray()
        };

    private static WorkspaceRecordGapVm Gap(string code, string component, string label, decimal points, string url, string? stageCode = null)
        => new()
        {
            StageCode = stageCode,
            Code = code,
            Component = component,
            FieldLabel = label,
            Reason = $"{label} is missing.",
            MaximumPoints = points,
            ActionText = "Fix",
            ActionUrl = url
        };

    private static WorkspaceIdeaVm Idea(int id, bool needsUpdate)
        => new()
        {
            IdeaId = id,
            Title = $"Idea {id}",
            Status = "Active",
            NeedsUpdate = needsUpdate,
            LastActivityAtUtc = needsUpdate ? new DateTime(2026, 9, 20, 6, 0, 0, DateTimeKind.Utc) : new DateTime(2026, 10, 18, 6, 0, 0, DateTimeKind.Utc),
            OpenUrl = $"/ProjectIdeas/Details/{id}"
        };

    private static BriefingDeskTaskInput TaskInput(string status, int overdueDays, int? progressDaysAgo)
        => new(
            new WorkspaceTaskVm
            {
                TaskId = 7,
                Title = "Prepare TEC report",
                Status = status,
                Priority = "High",
                DueDate = Today.AddDays(overdueDays > 0 ? -overdueDays : 5),
                IsOverdue = overdueDays > 0,
                DaysOverdue = overdueDays > 0 ? overdueDays : null,
                OpenUrl = "/ActionTasks?taskId=7",
                SubmittedOnUtc = status == ActionTaskStatuses.Submitted ? new DateTime(2026, 10, 20, 6, 0, 0, DateTimeKind.Utc) : null
            },
            progressDaysAgo is int days ? new DateTime(2026, 10, 21, 6, 0, 0, DateTimeKind.Utc).AddDays(-days) : null,
            "AAAAAAAAB9E=");
}
