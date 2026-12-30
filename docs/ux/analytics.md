# Projects → Analytics

The Analytics page (`Pages/Analytics/Index.cshtml`) shows the project portfolio in five modes:
Ongoing, Completed, CoE, Insights and ARPP. Redesigned on 2026-10-25 to the same ink-and-white rules as
the [Dashboard](app-shell-and-dashboard.md): numbers first, colour only where it means something,
one chart style defined once.

The HoD and the Comdt reach it from **Project analytics** under Command oversight in My Workspace
(it replaced the workspace's own Project portfolio chart on 27 Oct 2026; see
[App shell](app-shell-and-dashboard.md#my-workspace-page-headers)). Every signed-in user can open
the page; only the ARPP mode checks a further policy.

## Where it lives

| Concern | Code |
| --- | --- |
| Page, title, sentence, tabs | `Pages/Analytics/Index.cshtml`, `Services/Analytics/AnalyticsSentence.cs`, `wwwroot/css/components/page-top.css` |
| Mode partials | `Pages/Analytics/Partials/_OngoingAnalytics.cshtml`, `_CompletedAnalytics.cshtml`, `_CoeAnalytics.cshtml`, `_ProjectManagementInsights.cshtml`, `_ArppAnalytics.cshtml` (with `_ArppGroupRow`, `_ArppYearFilter`); `_BoardRows.cshtml` is the shared drill-down list |
| Ongoing, Completed and CoE aggregation | `Services/Analytics/PortfolioAnalyticsService.cs` (`ProjectManagement.Tests/CoeAnalyticsTests.cs`); the page passes the IST "as of" day in |
| Insights aggregation | `Services/Analytics/ProjectAnalyticsService.cs` (`ProjectManagement.Tests/ProjectAnalyticsServiceStageTimeTests.cs`) |
| ARPP rules | `Services/Analytics/ArppAnalyticsService.cs` (`ProjectManagement.Tests/ArppAnalyticsServiceTests.cs`) |
| Progress bands (Pre-AoN, AoN to SO, Under development, Completed), shared with the briefing decks' stage-wise distribution | `Services/Analytics/ProjectProgressBands.cs` |
| AR/VR proliferation and training (CoE mode) | `Services/Analytics/ArVrImpactAnalyticsService.cs` (`ProjectManagement.Tests/ArVrImpactAnalyticsServiceTests.cs`), over the proliferation tracker's approved aggregates and the training tracker's reach and training-year rules |
| Median and stage order shared by the three services | `Services/Analytics/AnalyticsAggregation.cs` |
| Styles | `wwwroot/css/analytics.css` (tokens only) |
| Chart style, legend chips, value labels, click-through | `wwwroot/js/charts/pm-chart-defaults.js` |
| Chart data wiring and PNG export | `wwwroot/js/analytics-projects.js` |
| Chart colour tokens | `wwwroot/css/site.css` (`--pm-chart-*`, Light and Dark blocks) |
| CoE slides download | `Services/Analytics/Presentation/CoeSlides.cs` (data, from the page's view models) and `CoeSlideComposer.cs` (drawing), on the shared canvas `Services/Presentation/PptxSlideCanvas.cs` that the FFC deck also uses, in the Analytics slide frame `AnalyticsSlideFrame.cs` shared with the ARPP slides; speaker notes `CoeSlideNotes.cs` (costs read by `CoeSlideCostReader`) (`ProjectManagement.Tests/Analytics/CoeSlidesTests.cs`) |

## Page structure

- **Top** (since 29 Dec 2026, [page tops](page-tops.md)): the title, one sentence that says what the mode
  shows (`AnalyticsSentence`, built from the mode's own figures, so it cannot disagree with the page;
  `ProjectManagement.Tests/AnalyticsSentenceTests.cs`), the "As of" date (IST), and **Download slides**
  on the CoE and ARPP modes. It replaced a row of figure cards on every mode.
- **Modes**: the shared rounded tabs with the counts of Ongoing, Completed and CoE (ARPP only for
  users with the ViewArpp policy). On a phone the open tab is scrolled into view. The content takes the
  full width; there is no side rail.
- **What each mode opens with**:
  - Ongoing: the sentence leads with the projects that have been in their current stage for more than
    180 days; that part is a link that opens the list of exactly those projects on the page (by stage,
    longest first, each with its days). The four phases, Pre-AoN (FS to AoN), Procurement (Bid to SO),
    Development (Devp) and Post-development (ATP to ToT), stand **above the chart, each over its own
    stages**, with their project count and how many are past 180 days; a phase opens its rows in the
    stage board. The phase follows the project's current stage (the stage after the last completed one);
    a project with no stage at all is Pre-AoN. The one mapping is `Models/Stages/StagePhases.cs`.
    Everything follows the parent-category filter (selecting every category is no filter; the sentence
    then says "n of the N"); only the tab's count stays the portfolio total. Days in stage are measured
    against the IST "as of" day.
  - Completed: the sentence gives the total, the first year and the best year (and how many projects
    have no completion year, when any). The figures by period stand **above the chart, each over its own
    years**: everything before the last two five-year bands, those two with their average a year, and the
    current year so far (`AnalyticsSteps.Completed`, from the same bands as the 5-year average view). A
    figure opens its years' rows. The list shows the current year and the latest band; earlier years are
    folded behind one line, which a click on an older bar or figure opens. By category, the rows below
    the ring are its key; technical categories are one list of bars, each opening its projects.
    The median time to complete was removed: only projects with an exact completion date and stage dates
    could count, which was 2 of 158 in the data checked, too few to call typical.
    The "Projects completed per year" card has a **Per year | 5-year average** switch (remembered
    per browser). The 5-year average view shows the current year on its own, then five-year bands
    counting back from the year before it (in 2026: 2021–2025, 2016–2020, … back to the band holding
    the first completion); the bands move forward with the current year. Each band bar is its
    average a year, stacked by parent category, always divided by five (an empty year or an empty
    band counts as zero); the current-year bar is hatched and reads "so far". A dashed line marks
    the latest full band's average. The bands are built once on the server
    (`PortfolioAnalyticsService.BuildYearBands`, `CompletedYearBandVm`) and the rows below switch
    to one row per band. Completions dated after the current year are left out of the bands.
  - CoE (AR/VR): cancelled projects are neither shown nor counted, here, on the tab's count and on the
    Dashboard card; only the slides' speaker notes name them. The sentence gives the projects and their
    sub-categories. **CoE projects by sub-category** gives ongoing and completed (with this year's) as
    figures that are also the key to the bars below them, one row per sub-category, largest first, the
    projects with no sub-category last; a row opens its projects. Beside it, **What AR/VR projects have
    delivered** (`_CoeDelivered`) gives the totals of the two yearly cards at the foot of the page: a
    total goes to its card, this year's figure opens its row. They stand there only, not in both places.
    The stage chart carries the steps Before AoN, AoN to supply order, Development and After development
    (`AnalyticsSteps.Coe`), with its list beside it from 1200px. Below, "AR/VR projects started before the CoE
    nomination" lists by name the AR/VR projects (technical category) that are not in a CoE
    category, in three always-present groups: those started before the formal CoE (AR/VR)
    nomination, and the AR/VR projects under DCD as fresh projects and as repeat builds (the
    project's repeat-build flag). Under that, two cards for every AR/VR project (in or out of a CoE
    category): **AR/VR proliferation** (units delivered per calendar year, stacked SDD / ABW 515,
    approved records only, counted by the tracker's year-preference rule; receiving units from the
    granular ledger) and **AR/VR training** (people trained per training year, April to March,
    stacked officers / JCOs / other ranks; each course counted once in the totals and listed under
    each project it is linked to). A bar opens that year's row of projects. Each card is built and
    drawn only for a user its tracker's own view policy admits (ViewProliferationTracker,
    ViewTrainingTracker), checked server-side on the page. Each group lists completed projects first, oldest completion first, then ongoing with
    their current stage. These are not part of the CoE counts.
    A project filed straight under a CoE parent category (a CoE category whose own parent is not
    one) reads "<parent> (no sub-category)", and is not counted as a
    sub-category.
  - ARPP: the sentence gives the listed projects, their IPA and how many were delisted (and, for a past
    year, the date the figures stand for). The steps above the chart are Before AoN, AoN to supply order
    (the Supply Order stage included: being at it is not yet an order), Development and Completed, the last
    two with their order values. **After Development there is one bar, Completed: it counts the completed
    projects and those in a post-development stage (ATP, Payment, ToT), and cancelled projects are not
    shown anywhere on the tab** (owner, 29 Dec 2026). In the list below, a project still in a
    post-development stage names that stage. The slides, the Dashboard card and the
    briefing decks' stage-wise slides count the same way (owner, 30 Dec 2026), by the one rule in
    `ProjectProgressBands`. Each
    step counts the rows it opens, and all four say the same as the slides: a project whose order date is
    recorded while it is still at an earlier stage stands under Development, and its line names that stage.
    On a past date a project the records leave between stages counts as completed only when all of them are
    after Development; "Development or ATP" is not known.
  - The steps are built in `Services/Analytics/AnalyticsSteps.cs` and drawn by `_ChartSteps.cshtml`; the
    script places them from the chart's own layout. When a bar's slot is under 74px (50px on CoE, 30px for the years; small laptops,
    tablets, phones) they sit in a plain row, or two rows on a phone. A downloaded picture shows the same
    steps as brackets under the axis, with the same figures: a category switched off leaves both, and the
    picture's last line names what was left out. Its bar names are shortened or set smaller to stay apart.
  - Insights: the sentence gives the typical stage, the median of the stage medians, and how many times
    as long the slowest one takes (and says so when it rests on one or two projects). Above the chart
    stand the three slowest stages, whose bars are darker, and the typical stage, the dashed line. They
    follow the Median / Mean switch (the typical stage and its line belong to the median only) and stand
    down when the chart is split by category or cost band.
- **Cards**: white (graphite in Dark) sheets with a hairline edge and `--pm-shadow-card`. Every
  card has the same header (title, one-line meta, actions on the right) and the Download button in
  the same place. Filters are one chip style (`analytics-filter`), whether a popover (Ongoing parent
  categories) or a select (Insights category).
- **Drill-downs**: the year, stage and sub-category boards are expandable rows
  (`<details class="analytics-drill__row">`): name, a proportional bar, category counts, the total,
  then the project list with links to each project's overview. No horizontal strips of tall cards.
  A CoE project row shows its current stage only while it is ongoing; completed
  projects are identified by their lifecycle alone.
- **Insights** has one stage cycle-time chart with two toggles (Median / Mean; All projects / By
  parent category / By cost band) and the category filter, with "Every
  stage, slowest first" beside it from 1200px: each stage with its projects and days, following the
  Median / Mean switch. A stage at two times the typical stage or more is in the status red. Days are
  rounded in one place (`StageHotspotRankVm.WholeDays`, a half goes up, as in the chart). The old Ongoing "Average time spent in each stage" chart is folded into this view. By parent
  category draws one series per root category (DCD, CoE, Other R&D, in the chart's category
  colours; "Uncategorized" in grey when it exists). The cost bands split at ₹2 crore, with a project
  costing exactly ₹2 crore in the lower band. Every finished stage counts in the All projects and
  By parent category views and in the ranked list; a project with no cost figure yet falls in
  neither cost band. The category filter means the category and everything under it.
- **Stage start dates** (every mode): stages run back to back, so a stage whose start was never
  recorded is measured from the day after its required predecessors finished, and any wait between
  stages counts as that stage's delay. The rule is `StageStartInference` in
  `Services/Stages/StageStartInference.cs` (`ProjectManagement.Tests/Stages/StageStartInferenceTests.cs`),
  the same one the project timeline uses for its "Inferred from preceding completion" start; it
  reads the project's own workflow graph, so parallel branches (TEC and BM before COB) take the
  later completion and a skipped stage is looked past. A completed stage never starts after its
  own completion (a same-day handoff is one day), a stage whose predecessor has no date is left
  out, and an ARPP-managed IPA keeps its start as recorded. It feeds the Insights cycle times and
  ranking and the Ongoing days in stage. The inferred start is never stored. The Insights footnote says
  how many of the measured stages used one.
- **Downloaded charts** (the Download button on every chart card): a 1920 × 1080 PNG drawn by
  `exportChartAsPngFullHd` in `wwwroot/js/analytics-projects.js`. It uses the chart's own value
  labels (`pmValueLabels`, so the same number format and fit rules as the page) at twice their
  screen size, with bars 1.6 times as thick and the steps of Ongoing and ARPP under the stage axis grown
  to match. A label that does not fit is left out rather than spilling: a segment value too wide
  for its bar, the inside label of a one-segment stack (the total already says it), and the
  smaller of two side-by-side values that would collide. A doughnut adds each slice's value on
  the ring where it fits and in the legend. The caption under the chart is the card's title and
  meta without its "click a bar…" hint, then the mode, the card's toggles and its filters (or the
  mode's, for ARPP's financial year) and the time. Series switched off with a legend chip stay
  off. The export takes the current theme's colours.

- **ARPP** (fifth mode, added 2026-10-25): the projects listed in one financial year's published
  ARPP (the latest published row per project, as the ARPP library's current position) joined to
  where each project stands today (for a past year: where it stood on 31 March, the last day of that
  year, worked out by `ProjectPositionAsOfService`, with a Today switch beside the year). A Financial year chip picks the year; the page opens on the
  current financial year when it has a published ARPP, else on the latest published year with a
  note. Cards: where the projects stand (the listed projects by stage, stacked by parent category like the Ongoing
  chart, with a legend that names only the categories present in that year's ARPP, in their own sort
  order; the Completed / stage / Not known rows carry the same category chips and list their
  projects under each),
  with one sentence under the chart (past AoN, and the supply-order amounts
  beside the listed IPA, no percentage), then three cards of short lists: sanctioning authority (CFA)
  and listing, IPA cost and fund, DFPDS schedule and project category. A row carries its count on the
  bar and its IPA value, and opens its projects; all lists share one scale, and only the stage chart
  can be downloaded (owner, 30 Dec 2026). No PDC figures: they are development tracking (Command
  desk, officer conference). The rules (year choice, cost bands, standing by lifecycle, milestone
  eligibility: past AoN is the AoN stage marked Completed, with or without its date, or Skipped, and a workflow without an AoN stage is past
  AoN once its stage is beyond Pre-AoN; a supply order counts as placed for a project still in
  work, on a supply-order date or a stage beyond Supply Order, not on a resolved amount alone;
  completed projects are not in that count and carry their own supply-order value, shown on the
  Completed card and beside the ongoing value) live in
  `Services/Analytics/ArppAnalyticsService.cs` over `IArppLibraryService.GetCurrentPositionAsync` and
  `IArppFyProjectUpdateService.BuildAsync`; the page only binds the year.

### ARPP review (6 Nov 2026): plan

A review of the ARPP mode with dummy data covering every case (dev database: FY 2026-27 published,
39 listed projects; scripts outside the repo). The money adds up: every grouping (CFA, category,
cost band, fund, DFPDS schedule, parent category) sums to the listed IPA, an addendum's revised IPA
replaces the original and a delisted project drops out. The codes (CL, CF, CFA, DFPDS schedules,
stage codes) are the organisation's own and stay as they are. The owner's decisions:

- **Past AoN is the AoN stage marked Completed**, with or without a date. Today the milestone needs
  the completion date, so a project whose AoN is Completed without one (three in the dev data) is
  missing from "Past AoN" while the cards count it as past AoN by stage. One rule for both; the
  drill-down says "date not recorded".
- **Cards** (slides only now): Listed · Completed · Under development · AoN to SO stage · **Pre-AoN stage**. "AoN to
  SO stage" counts only projects with AoN completed and no supply order; Pre-AoN is FS, IPA, SoW and
  the AoN stage itself (AoN not yet granted). Cancelled projects stay out of the cards (the standing
  list leaves them out too since 29 Dec 2026). A listed project cannot be archived while active, so archived projects need no
  card.
- **Supply-order value**: PNC/L1 is the order value once the supply order is placed (no change).
  The amounts stay ("₹2.66 Cr ongoing · ₹1.42 Cr completed, of IPA ₹203.85 Cr listed"); the
  percentage bar goes.
- **No PDC on this page.** "PDC due" and "PDC overdue" are development tracking, already on the
  Command desk and the officer conference view; the ARPP page is listing → AoN → supply order →
  completed.
- **A past year shows the position on 31 March**, the last day of that financial year, with a
  **Today** switch to where those projects stand now. The current year is as of today (no switch).
  The position on 31 March is worked out, never stored:
  - a stage is finished by 31 March when its completion date is on or before it;
  - a Completed stage with no date ended the day before the next stage started (stages run back to
    back, the rule `StageStartInference` already applies forwards), and is finished by 31 March when
    a later stage had started or finished by then;
  - the stage change log (`StageChangeLogs`, kept since 27 Nov 2025) settles the rest: a stage
    recorded In progress on a date means the stages after it were not finished on that date, and a
    change recorded on or before 31 March happened by then;
  - the project's own workflow graph decides "next" and "later" (parallel TEC and BM, skipped stages
    looked past), as `StageStartInference` does;
  - when the exact stage is still open but every candidate sits in one card ("SoW or AoN"), the
    project counts in that card and the list says "SoW or AoN (dates not recorded)";
  - what cannot be placed, and a project completed or cancelled with only a year (legacy data),
    goes in a "Not known on 31 Mar" group, never guessed into a card.

PRs:

1. **Cards and rules.** Done (this change). Past AoN by stage status; the Pre-AoN card; "AoN to SO" narrowed to AoN
   completed without a supply order; PDC rows and the percentage bar removed; "1 published row"
   singular. Tests in `ArppAnalyticsServiceTests`.
2. **Position on a date.** Done (this change): `StageStateAsOfResolver` (pure rule) and
   `ProjectPositionAsOfService` in `Services/Stages`, tests in `StageStateAsOfResolverTests`. A past
   year's cards, standing list, chart and milestones count the position on 31 March; a project the
   records cannot place in one stage is listed under "Not known on 31 Mar" (with its range, such as
   "SOW Vetting or Acceptance of Necessity (dates not recorded)") and still counts in its card when
   every candidate stage sits in one; one whose card cannot be told is counted on the Listed card
   ("N not known on 31 Mar"). Supply-order values are today's (a placed order's PNC/L1 value does
   not change). One resolver for "where was this project on date D"
   (`Services/Stages`, with its own tests: dated stages, the next-stage start, the change log,
   parallel branches, skipped stages, the one-card range and Not known). The ARPP mode uses it for
   a past year's 31 March; nothing else changes.
3. **Today switch** for a past year. Done (this change): beside the Financial year chip, "On 31 Mar 2026 |
   Today" (links, `?view=today`, so a link opens the same view; the year chip keeps the Today view). The
   current year has no switch.

### ARPP progress slides (6 Nov 2026)

The **Download slides** button in the page header (ARPP mode only, as the CoE mode's; moved out of the
chart card on 7 Nov 2026 because the slides cover the whole mode, not the chart) downloads the ARPP as two slides, or three when a
column runs long (`OnGetArppSlidesAsync`, the same ViewArpp check as the mode; the year and the 31 March
/ Today view of the page). `ArppProgressSlideComposer` (`Services/Analytics/Presentation`, tests in
`ArppProgressSlideComposerTests`) draws them on the shared canvas (`PptxSlideCanvas`) in the Analytics
slide frame (`AnalyticsSlideFrame`, shared with the CoE slides so both decks from this page look alike:
margins, palette, the crest left and SDD insignia right over a navy rule, heading bars, stat cards and
"Generated by PRISM ERP on <date>" in every footer), on the Briefing Studio template, with no handling
marking:

- **Slide 1:** the five headline cards (`ArppHeadlines`, slides only since 29 Dec 2026; each named as
  its column on slide 2) and the stage chart stacked by parent category, its legend naming only
  the categories present. The chart is banded as the cards group projects (owner, 7 Nov 2026): Pre-AoN,
  AoN to SO and Under development, each band holding the stages its projects stand at, then one Completed
  bar that includes the post-development stages (owner, 30 Dec 2026), with the group's count at its foot, so each band adds up to its card. Projects in no group (no stage recorded, not known)
  come after the bands. Empty stages are left out on the slide.
- **Slide 2:** every listed project in four columns (Pre-AoN, AoN to SO, Under development, Completed),
  full names wrapped, a category dot (legend in the header), the stage tag before the supply order, the
  PDC at Development (red when overdue; no stage tag in that column), and the completion month and year, or
  the stage of a project still in acceptance, payment or transfer of technology.
  Furthest along first. A column that does not fit continues on a further slide.
- **Not known:** when any project's position cannot be told, a further slide lists them (counted; the
  slide 2 subtitle points to it).

Cancelled projects are counted nowhere on the slides (owner, 7 Nov 2026): the Listed card and subtitles
use `ArppAnalyticsVm.ListedExcludingCancelled`, and the presenter's notes of slide 2 name the cancelled
projects for information. The footer carries only "Generated by PRISM ERP on <date>" and the slide number.

Built to be edited by hand (owner, 7 Nov 2026): each card, column heading and column of projects is one
shape, and each project is one paragraph (a bullet in the category colour, the tag at a right tab stop,
the PDC after a line break), so Enter adds a project and PowerPoint reflows the column. The stage chart on
slide 1 is still drawn as shapes.

The slides count nothing themselves: the project lines (`ArppAnalyticsVm.ProjectLines`) come from the
same standings as the cards.

## Staying on the page

Nobody has to leave Analytics to see which projects a figure is made of. Every chart has
expandable rows beneath it (`details[data-drill-key]`): a bar click opens and scrolls to its row
(`drillAction` in `analytics-projects.js`), and the rows list the project names with links to
each project's overview. Ongoing stages, completed years and five-year bands, completed categories and technical
categories, CoE stages (an "Unassigned" bar included) and sub-categories, and every ARPP grouping
all have rows.

## Chart rules (every Chart.js canvas in PRISM)

`applyPmChartDefaults(Chart)` in `pm-chart-defaults.js` sets the look once, from tokens. Analytics
(`analytics-projects.js`) and the Proliferation Summary charts
(`pages/project-office-reports/proliferation-summary-charts.js`, loaded as an ES module) both use it;
a new chart page should import it the same way rather than setting `Chart.defaults` or colour literals.

- Mulish 12px axis text in `--pm-chart-text`; horizontal grid only (`--pm-chart-grid-soft`), no
  vertical grid, no chart border, no built-in legend or title.
- Bars: radius 6, `maxBarThickness` 44, values printed on the bars by the `pmValueLabels` plugin
  (stack total above, segment value inside when it fits, doughnut total in the hole). Every count on
  these pages is under 30, so labels replace a dense grid.
- Tooltips styled like PRISM cards (`--pm-chart-tooltip-*`), 300ms eased animation (0 under
  `prefers-reduced-motion`).
- Legends are HTML chips above the chart (`renderLegend`), with the series total; clicking a chip
  toggles the series.
- Bar clicks: `enableBarClick(chart, resolve)` runs an action (open the row on the page) or opens a
  URL. Do not call `chart.update()` right after creating a chart; it freezes the first animation
  mid-frame.
- A theme switch (user menu → Theme) re-reads the tokens and redraws every chart (`watchTheme`).
- Every stage chart draws the same axis: all workflow stages in `StageCodes.All` order (from
  `data-stages` on `#analytics-root`), with the same short labels, then any ad hoc stage found in
  the data. Zero stages are shown, not hidden.

## Colour vocabulary

All chart colours are tokens in `site.css` with Dark lifts; nothing in JS or CSS is a literal.

| Meaning | Token | Light |
| --- | --- | --- |
| DCD Projects | `--pm-chart-cat-dcd` | blue |
| CoE | `--pm-chart-cat-coe` | green |
| Other R&D Projects | `--pm-chart-cat-other` | amber |
| Unassigned / other | `--pm-chart-cat-neutral` | grey |
| Ongoing / Completed / Cancelled | `--pm-chart-ongoing` / `-completed` / `-cancelled` | blue / green / grey |
| Single series, drill-down bars | `--pm-chart-primary` | blue |
| Second tint of a comparison (cost bands, mean vs median) | `--pm-chart-primary-soft` | lighter blue |
| Slow stage (≥ 2× typical stage) | `--pm-chart-hotspot` | red |

Categories are resolved by name (`categoryColor`), so the doughnut, the stacked charts and the
drill-down dots always agree. A comparison is one hue in two tints, never two unrelated hues.
Green, amber and red otherwise stay reserved for status.

## Checks

- `npm test` runs `tools/theme-coverage.js` (no new colour literals) and
  `wwwroot/js/projects/portfolio-stage-consistency.test.js` (token-based category colours, shared
  axis headroom).
- Checked live on 2026-10-25 at 1920, 1400 and 375px in Light and Dark as an HoD user: no
  horizontal page scroll on phones, headline figures two-up, charts reflow.

## CoE slides

`?handler=CoeSlides` on the CoE mode downloads a two-slide widescreen PowerPoint (more, when a list needs continuation slides), built on the server
from a bundled template (no network access). Both slides are drawn from the same view models as the
page (`CoeAnalyticsVm`, `ArVrImpactVm`); nothing is recomputed for the slides. The look follows the
ARPP slide style: a white page, the formation crest (left) and SDD insignia (right) either side of the
title over a navy rule, tinted column headings, and "Generated by PRISM ERP on <date>" with the page
number in the footer. Built to be edited by hand (owner, 7 Nov 2026): each card, heading and list column
is one shape (`PptxSlideCanvas.AddTextBox`), and each project one paragraph with its bullet, the tag at a
right tab stop and the PDC after a line break, so PowerPoint does the wrapping and rows never overlap.

1. **CoE (AR/VR) roadmap**: one column per CoE category (real sub-categories by name,
   then "(no sub-category)"), each listing its projects: ongoing first, furthest workflow stage
   first, then completed. Every name is shown in full, wrapping where needed; the stage's short label
   (the stage chart's axis label, `StageCodes.ShortLabelOf`) or "Completed" sits at the right tab stop
   after the name. A project in Development shows its PDC (the current stage's planned due date, as on
   the project header) on the line under its name, in red with "overdue" once it has passed. One type
   size serves the whole slide: the largest at which the longest column fits. Cancelled projects are
   on no slide; the presenter's notes name them.
2. **AR/VR completed projects, proliferation and user training**: three stat cards (AR/VR projects completed, in the CoE and outside it;
   people trained and courses; units proliferated and receiving units), then every completed AR/VR
   project by name with its completion year, newest first, in balanced columns
   (`CoeAnalyticsVm.ArVrCompleted`: the CoE, before the CoE nomination, DCD fresh, DCD repeat
   builds). The training and proliferation cards appear only for a user their tracker's view policy
   admits, the same check as the page cards; when neither is admitted, the presenter's notes say why
   the cards are missing.

Slide 1 holds at most four category columns (about 3 in each); more categories are spread evenly over
slides ("(continued)"; 5 make 3 + 2). When a list will not fit even at 7.5 pt (row heights count every wrapped line of the name and of the
PDC), it carries on to continuation slides at 10 pt, titled "(continued)": slide 1's columns keep
their headings and totals, and the completed list fills four columns a page with the cards on the
first page only. Nothing is drawn past the slide edge.

Speaker notes (on each part's first slide; `CoeSlideNotes.cs`):

- Slide 1 (then the cancelled projects, which the slides leave out): every project on the slide, column by column, with its latest cost from
  `ProjectCostResolver` (the Project Overview's figure and rule: PNC, then L1; then the recorded cost
  for a completed project, otherwise AoN, then IPA), its source in brackets, and the total of the
  costs shown.
- Slide 2: every completed AR/VR project, in the slide's order, with its units proliferated (all
  years, the same approved tracker rows as the card: `ArVrImpactVm.ProliferationByProject`, SDD and
  515 ABW shown when both delivered) and its indicative proliferation cost (the project's recorded
  proliferation cost); then any other AR/VR project with proliferation recorded, and the total. A
  caller the proliferation tracker's policy does not admit gets the costs only.

Money is written as on the Project Overview (`₹2.4 Cr`, `₹45 lakh`). The notes writer
(`Services/Presentation/PptxSpeakerNotes.cs`) is shared with Briefing Studio.
