# Transfer of Technology pages

Transfer of Technology (ToT) records, for each completed project, whether its technology has been
transferred to production: status, start and completion dates (year, month or day), MET and the
first production model. This document describes the page and how it was redesigned into one page
that serves the HoD, the Comdt and Project Office (all ten PRs merged by 5 Nov 2026). The data rules (approval,
history, who may submit) are in [data-domain.md](../data-domain.md#transfer-of-technology-tracker-modelsprojecttotcs).

## Where it lives

| Concern | Code |
| --- | --- |
| Summary address | `Areas/ProjectOfficeReports/Pages/Tot/Summary.cshtml(.cs)`: redirects to the ToT page (the overview is its top section, `ProjectTotOverview`) |
| Tracker page | `Areas/ProjectOfficeReports/Pages/Tot/Index.cshtml(.cs)` (rows open the shared drawer; handlers `TotDetails`, `Tot`, `TotDecide`, `TotRemark`); partial `_TotFiltersModal` |
| Project page card and drawer | `Pages/Shared/Components/ProjectTotCommandCard`, `Pages/Projects/_ProjectTotDrawer.cshtml`, `Pages/Projects/Overview.Tot.cs` (`TotDetails`, `Tot`, `TotRemark` handlers) |
| Shared drawer | `Areas/ProjectOfficeReports/Application/ProjectTotDrawerService.cs` (details, save, decide, remark; the host page passes `ProjectTotDrawerAccess`), `ViewModels/ProjectTotDrawerViewModel.cs` |
| Reads and writes | `ProjectTotTrackerReadService` (rows, history), `ProjectTotService` (save, submit, decide), `ProjectTotPresentation` (labels, card, date entry), `ProjectTotExportService` + `ProjectTotExcelWorkbookBuilder` |
| Scripts and styles | `wwwroot/js/projects/overview-tot.js`, `wwwroot/js/pages/project-office-reports/tot.js`, `tot-chart.js`; `wwwroot/css/tot.css`, `wwwroot/css/pages/project-tot-drawer.css` |
| Links in | Projects menu and dashboard signal (`OpsSignalsService`) link the ToT page; Command desk completion drill-down (tracker with `CompletedFrom`/`CompletedTo`); Approvals → Pending (ToT requests) |

Anyone signed in may view; Admin, HoD, Project Office (and Alternate) submit for any project and a
Project Officer for projects they lead; Admin and HoD approve and save directly.

## What the review found (Nov 2026)

Reviewed on the local data (139 projects) at 1536 px and on a phone.

- The module reads as three tools: a Summary, a tracker and the project drawer, with four names
  for itself and three verbs for one action.
- The tracker is laid out as a work queue but holds mostly empty data: a start date on 1 project
  of 139, a MET date on none, a request on one. Half its columns are dashes and every row says
  "No request".
- The HoD approves without seeing what changes: the proposed values are in a separate pop-up that
  repeats the request state six times, never sets current against proposed, and does not show a
  rejection's reason.
- Nothing puts first what needs doing; nothing sorts; each row click reloads the page; on a phone
  the table becomes one unlabeled column and the details start about 1000 px down.
- Small text (10 px headers, chips and labels); three date styles; duplicate filter buttons; the
  search box disappears when a search finds nothing.
- The real backlog is old: 53 projects have not started ToT, 10 of them completed more than ten
  years ago.

Fixed already: Summary total counted Not-required projects; the yearly chart skipped empty years;
dates saved before precision was tracked showed blank (#2883).

## Approved redesign

Mockup: Design canvas "ToT redesign mockup" (5 Nov 2026): the HoD page, the drawer's decision,
the phone view, and the Comdt and Project Office versions.

- **One page**, "Transfer of Technology", in place of Summary plus tracker: Position, a
  role-specific top section, then the Register. `/ProjectOfficeReports/Tot/Summary` keeps working
  and opens the page.
- **Position**: counts that filter the register (Need ToT, Completed with %, In progress, Not
  started; Not required counted apart), a completed / not-started bar, and the per-year chart.
- **The top section follows the reader's role** (who opens it: HoD and Comdt to check, Project
  Office to maintain):
  - HoD and Admin: *Waiting for your decision*, each request showing its change
    ("In progress → Completed, Oct 2026"), submitter and age; then *Not started, over five years*.
  - Comdt (and any viewer who cannot submit): *Recently completed* and *Not started, over five
    years* (read-only). Nothing to act on.
  - Project Office: *Not started, over five years*, each with Update (record a start, propose Not
    required, or propose **Not known**), and *Sent for approval* with "Waiting for HoD since …".
- **Optional details are never prompted for** (owner decision, 5 Nov 2026): record whatever is
  known. A year-only date, no start date, no MET and no production model are normal, not gaps,
  and some do not apply to every project. Start date and MET stay as optional fields.
- **First production model** (owner decision, 31 Dec 2026): "Yes" may stand without a date, and
  the date may be later than ToT completion. It still cannot be in the future or before ToT began.
- **ToT remarks** (owner decision, 31 Dec 2026): external remarks are the HoD's to make, so Project
  Office and Main Office are not offered *Add remark*. The HoD (and Admin) choose Internal or
  External, Internal first; a project's lead officer adds Internal ones. Only external remarks
  appear in the Excel export.
- **Not known** (owner decision, 5 Nov 2026): a fifth status for a project where nobody knows
  whether ToT happened, typically one completed long ago. It is a real answer: it leaves the
  long-waiting list, counts as applicable but not completed, and shows as its own count and filter.
  Like any status it goes to the HoD for approval when Project Office proposes it.
- **Long waiting** means *Not started* with the project completed more than five years ago (23 in
  the local data).
- **Register**: inline search, status buttons with counts instead of the filter pop-up, columns
  that appear only when some listed project has data, a Note column ("3 years after completion",
  "Waiting 21 years", "Year only"), sorting. Readable sizes (13 px minimum).
- **One drawer** (the project page's) opens from a register row too, replacing the tracker's
  detail panel and both pop-ups. It shows the current position, history, and for a pending
  request a Now → Proposed table of only the changed fields with Approve / Reject (approvers) or
  "Waiting for HoD since …" (submitter). Its buttons follow the same rules as today.
- **Phone**: two counts, a "waiting for your decision" bar, search, scrolling status buttons, one
  card per project.
- **No withdraw** (owner decision, 5 Nov 2026): a request sent by mistake is rejected by the HoD
  with a reason, which keeps the history honest.
- Business facts are resolved once (`ProjectTotRegisterFacts`, PR 2) and reused by the page, the
  drawer, the export and later the Command desk.

### Delivery plan

Complete: every PR below is merged (#2884–#2903). Small PRs, each shippable on its own, no database migration. Existing addresses and parameters
keep working: `/Tot`, `/Tot/Summary`, `SelectedProjectId`, the filter parameters,
`CompletedFrom`/`CompletedTo` from the Command desk, `/Projects/Tot/Edit/{id}` and the drawer's
`?tot=open|edit`.

| # | PR | Scope | Status |
| --- | --- | --- | --- |
| 1 | Words, dates, sizes | One name ("Transfer of Technology") and one verb per action; one date style everywhere, MET and manufacture dates included; breadcrumbs that agree; one Filters entry; the search box stays when nothing matches; no "No request" on every row; 13 px minimum. | Merged (#2884) |
| 2 | Register facts | `ProjectTotRegisterFacts` per project: status, dates at precision, project completion year, years waiting, long-waiting flag, the pending request as a list of changed fields, the latest decision; plus the Position counts. Tests. No UI change. | Merged (#2885) |
| 3 | Not known: read everywhere | `ProjectTotStatus.NotKnown` (stored as text "NotKnown"; the column is text, max 32, no check constraint, so no migration). Every reader handles it: labels, Position counts, filters, export, the Summary and chart, Command desk and completed-portfolio counts, Approvals → Pending, applicability rules. Nothing offers it yet, and `ProjectTotService` refuses it (`ProjectTotPresentation.IsRecordable`: only `StatusOptions` may be saved), so no row can hold it. | Merged (#2887) |
| 4 | Not known: can be recorded | The form and the register's status buttons offer Not known. Ships only after PR 3 is deployed everywhere, because code before PR 3 cannot read the value. The drawer's status list now comes from `StatusOptions` too. | Merged (#2888) |
| 5 | Drawer: decide in place | The drawer shows a pending request as Now → Proposed (changed fields only, rejection reason, history) with Approve / Reject for approvers through `ProjectTotService.DecideRequestAsync` (version token and reason rules unchanged), and "Waiting for HoD approval" with the sender and time for others; the drawer also shows the ToT history. Project page only (`OnPostTotDecideAsync`; Now → Proposed from `ProjectTotRegisterFactsBuilder.BuildPendingChange`). | Merged (#2891) |
| 6a | Shared drawer | `ProjectTotDrawerService` does the drawer's work (details, save, decide, remark) for any hosting page, which passes its own access rule (`ProjectTotDrawerAccess`); the project page's handlers are thin calls. The drawer partial takes `ProjectTotDrawerViewModel` and the script talks to `data-tot-endpoint`, so another page can host it. No visible change. | Merged (#2892) |
| 6b | Register opens the drawer | Register rows open the shared drawer in place with the register's access rules (Project Office and HoD/Admin for any project, a PO for projects they lead); the detail panel and the request and submit pop-ups go (the filter pop-up stays until PR 9). Approvals → Pending keeps working. The shared form fields that only the submit pop-up used are removed, so the drawer's form is the only ToT form. | Merged (#2893) |
| 7 | One page | The register opens with the overview: the sentence (`ProjectTotOverview.Narrative`), counts that filter the register (Need ToT, Completed with %, In progress, Not started with how many are over five years, Not known when any), the completed / not-started bar, Not required named apart, and the per-year chart (`?handler=Yearly`). `/Tot/Summary` redirects to the page; the menu and the dashboard signal link to it. Counts come from PR 2's facts over every project, whatever the register's filters. | Merged (#2896) |
| 8 | Role top section | Between the overview and the chart, from PR 2's facts (`IndexModel.RoleView`): HoD and Admin get *Waiting for your decision* (oldest first, each with its change, sender and time) and *Not started, over five years*; Project Office and Project Officers get the five-year list and *Waiting for the HoD* (every request waiting: the register knows the sender's name, not their account); the Comdt and other viewers get *Recently completed* and the five-year list. Items open the drawer; "See all" filters the register (`LongWaiting=true`). The Command desk already links the page. | Merged (#2898) |
| 9 | Register table | `_TotRegister` partial: status buttons with counts (All, Need ToT, Completed, In progress, Not started, Not known when any, Waiting for decision, Not required; counted over the other filters, search included); every filter in use as a removable chip with Clear all; a table with sortable Project, ToT status, ToT completed and Project completed columns, Started / MET / Request only when some listed project has data, and a Note ("3 years after completion", "Waiting 21 years", "Waiting for a decision"). Live search refreshes the partial in place (`?handler=Register`, `tot-register.js`). The filter pop-up keeps only the rarer filters (latest request Approved / Rejected, MET completed) as *More filters*. Export already carries every filter. The search and More filters / Export dialogs follow the live search; Waiting for decision never combines with a latest-request filter. | Merged (#2900) |
| 10 | Phone and clean-up | Below 576 px: two counts (Completed, Not started; the sentence gives the rest), no per-year chart (a year axis that narrow cannot be read), a full-width search, one scrolling row of status buttons, and a card per project built from the same table cells (`data-label`; empty values drop out; the sortable headers become a "sort by" row). The old tracker, detail panel, summary page and workspace styles are removed: `tot.css` keeps only what the page uses, and `site.css` no longer has any `.tot-` rules (its old `.tot-table` rules were leaking into the new table). | Merged (#2903) |

**Since 29 Dec 2026** the overview has the shared page top ([page-tops.md](page-tops.md)) in place of the
five counts of step 7: the sentence gives the share that has finished, and one bar shows completed,
in progress, not started (over five years, up to five years, no completion year recorded) and not known. Its labels open those
projects in the register and leave out a part with nothing in it. Phones show the same labels.

**30 Dec 2026.** Every link or form that changes the list opens the page at the register
(`#tot-register`). Export shows only to those who may export (everyone who may submit). A Project
Officer's top section lists only the projects they lead, all of them, since they can act on no other;
the figures and the register still cover every project. Closing the drawer takes `SelectedProjectId`
out of the address. A project with no ToT record is called Not started in the drawer and on the
project page too.

- **Two editors.** The drawer's form carries the version of the values it was filled from
  (`ProjectTotService.VersionOf`, a hash of the recorded values). A save or submission over newer
  values is refused with a message. Every ToT write locks the project's row first. A form opened
  before this check existed carries no version and is accepted, so an upgrade breaks no open page.
- **Notices** (`ProjectTotNotices`): a submission tells every active HoD account; the decision tells
  the sender, with the reason when rejected. Both open the project's drawer, and are written in
  the same transaction as the change.

**The list first** (owner decision, 30 Dec 2026; replaces the bar, the role top section and the
five-year list above).

- The page opens on the list. Its tabs (*Projects*, *Completed per year*) and search share one row,
  the status buttons follow, and nothing stands above them but the title, one sentence and, only
  when an update waits, one line: the HoD's own to decide, or for Project Office and Project
  Officers (their own projects, named one by one) what waits for the HoD.
- It opens on **recently completed projects** (`IndexModel.IsRecentView`): completed this year or in
  the two years before (`ProjectTotRegisterFactsBuilder.RecentYears`), Not required left out, those
  still to finish first. Calendar years, because most projects carry only a completion year. A
  project with no completion year recorded is not in this view; when any needs ToT, one
  quiet line under the list says how many and opens them (`Show=noyear`). Older
  projects may simply have no ToT data, so nothing asks for them; *All* lists them.
- A search or filter covers every project, unless the recent button is chosen with it
  (`Show=recent`). `Show=all` is every project and `Show=years` the chart tab. The export follows
  the view on screen: the same projects, in name order. Taking off the last filter leads to *All*. The old `LongWaiting` parameter is ignored.
- A year on the chart opens its projects. Phones show the years as a list of links; elsewhere the
  same list comes forward when the keyboard reaches it.
- The drawer closes with Esc (unsaved edits still ask first) and returns the keyboard to the row; it
  states the status once. The Export dialog closes as the download starts.

### Register facts (`Areas/ProjectOfficeReports/Application/ProjectTotRegisterFacts.cs`)

`ProjectTotRegisterFactsBuilder` resolves the rows of `ProjectTotTrackerReadService`, with today in
IST (`ProjectTotRegisterFactsService.GetAsync(filter)` does both for other callers):

| Fact | Rule |
| --- | --- |
| `Status`, `StatusLabel` | The ToT status; a project with no ToT record is Not started |
| `ProjectCompletedYear` | The project's completion date's year, else its recorded completion year |
| `YearsSinceProjectCompleted` | Today's year minus that year, in calendar years |
| `IsRecent` | The project completed this year or in the two calendar years before it (`RecentYears`), and ToT is not Not required |
| `Started`, `Completed` | ToT dates at their precision ("2004", "Nov 2025", "15 Oct 2026") |
| `YearsFromProjectToTot` | For Completed: ToT completion year minus the project's completion year |
| `Pending` | A request waiting for the HoD: proposed status, submitter, time, and only the fields it changes (status, started, completed, MET details and date, first production model and date), now against proposed |
| `LastDecision` | The latest approved or rejected request: who and when. Its reason is in the ToT history (`ProjectTotTrackerReadService.GetHistoryAsync`) |
| `Position` | Need ToT (all but Not required), Completed, In progress, Not started, Not known, Not required, Waiting for decision, Recent and how many of those are completed |

### The same figures elsewhere

- A completed project with no ToT record reads as Not started here, in *All projects* and in the export.
- A completion known only to the month counts by the month's last day. One known only to the year
  falls inside a date filter only when the whole year does
  (`ProjectTotApplicabilityPolicy.CompletedFromPredicate`), so a year is never read as 31 December. The Command desk uses the same rule; the Dashboard's monthly line leaves years out.
- A pending request waits on the Approvals page only while its project can have ToT. It is kept while
  the project is archived, in Trash or active again; opened directly, it says why it cannot be approved.
- Progress review shows the external ToT remarks of completed projects.

### Notices

A submitted update tells every active HoD; a decision tells its sender and marks the HoDs' notices
for that project read, whoever decided and on whichever page (`ProjectTotNotices`).

### Deployment and rollback

Presentation and read-model changes on existing data; no migration, configuration or new
dependency. Each PR rolls back by reverting it, with one exception: once PR 4 is live and a
project holds Not known, reverting PR 3 would leave code that cannot read that row. Before
reverting PR 3, set those projects back to Not started (and note why in a ToT remark). Reverting
PR 4 alone is always safe: PR 3 still reads the value.
