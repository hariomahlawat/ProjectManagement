# IPR Register

The IPR Register lists the patents and copyrights filed for SDD projects. Everyone signed in can
read it (`Ipr.View`); Admin, HoD and Project Office roles edit it (`Ipr.Edit`). Which records count
is decided in one place, `Application/Ipr/IprStatusPolicy.cs` (see `docs/data-domain.md`): Filed
and Granted are the positive count, Rejected and Withdrawn are closed history.

## Where it lives

| Concern | Code |
| --- | --- |
| Page | `Areas/ProjectOfficeReports/Pages/Ipr/Index.cshtml(.cs)` and its partial classes (`Index.Loading.cs`, `Index.SelectLists.cs`, `Index.RecordCommands.cs`, `Index.AttachmentCommands.cs`) |
| Register rows | `IIprReadService.ListRegisterAsync` (every record, all statuses, register order) projected to `IprRecordRowViewModel` |
| Editor | `_RecordFormPartial.cshtml` in the editor panel (`mode=edit&id=…`, `mode=create`); one form saves the record and an optional evidence PDF (`Index.RecordCommands.cs`, `CompleteSaveAsync`) |
| Styles | `wwwroot/css/site-ipr.css`; the "Register workspace" section uses tokens only |
| Scripts | `wwwroot/js/project-office-reports/ipr/register-view.js` (register filters, grouping, record panel); `index.js` (editor, project picker, density). Insights charts are plain HTML and CSS, no chart library |

## Layout

1. **Header** (the shared page top, [page-tops.md](page-tops.md)): title, one sentence, **Patent or
   copyright?** (guidance), **Export** (follows the register's current filters), **Add IPR record**
   (editors). The sentence adds how many filings have been pending for more than three years, for
   the whole register, and links to them on the Action list. There are no figure cards: the filed,
   pending, granted and closed counts are on the filter buttons, and the rates are in Insights.
2. **Views**: **Register**, **Action list** (`?tab=followup`, with the count of filings needing
   action) and **Insights** (`?tab=analytics`). At the end of this line stand an emblem and
   the granted total, split into patents and copyrights, for the whole register; it opens those
   records and is left out while nothing is granted. The old Projects tab is gone: `?tab=project` opens the register
   grouped by project.

## The register (`/ProjectOfficeReports/Ipr`)

- Every record loads at once; there is no paging. Filters apply instantly in the browser:
  search (title, filing number, project; every word must appear, in any order), **All / Patents / Copyrights**, **Filed / Pending /
  Granted / Closed** (each with its count), **Missing evidence**, **Not linked to a project**,
  **Filed in** (year) and **Group by** (project, status or filing year). A project or pending-age
  filter arriving from a link shows as a removable chip.
- With no status chosen the list shows Filed and Granted records. Closed records appear only under
  **Closed**; a link to a closed record selects its status so it is visible.
- The browser does not re-derive the counting rule: each row carries `data-counted` and
  `data-closed` from `IprStatusPolicy`.
- The URL keeps the server's parameter names (`query`, `types`, `statuses`, `year`, `dateBasis`,
  `linkage`, `evidence`, `pendingAge`, `projectId`, `group`, `sort`, `selectedRecordId`), so reloads,
  shared links and Export agree with what is on screen. `pendingAge` bands (under 1 year, 1–3,
  3–5, over 5 years since filing) are defined once in `IprQueryFilter.PendingAgeRange` and handed
  to the browser. Old `pageNumber` / `pageSize` links still open the page; the values are ignored.
- The **Register** and **Insights** tabs carry these filters, so both show the same scope; the
  **Action list** tab always opens whole, as its badge counts the whole register. Search text and
  Group by stay with the Register. There is no separate
  filter drawer: to change the scope, return to the Register (the scope bar's **Change in
  Register** link keeps it).
- Columns: record (title and filing number), project, category, status (with the pending age),
  filed, granted, PDF. Each heading except PDF sorts the list; a second click turns the order
  around (`sort=title`, `sort=-granted`; filed, newest first, is the default and needs no value).
  Records without the value stay at the end; with Group by, the order holds inside each group.
  The Excel file has the same records in the same order, without the groups.
- **Smaller windows**: the PDF button always stays in view. Below 1280px the Category column goes
  (the status says patent or copyright); below 992px the dates move under the title and beside the
  status, and a **Sort by** list takes over from the missing headings.
- **Open PDF** opens the file in a new tab without opening the record; with several files it is a
  small menu of their names and dates.
- **Phones**: Export and the guidance wait behind a **…** button beside **Add IPR record**; the
  filters open from one **Filters** button that says how many are on; each record is a card with its
  number, filing date, project, status (with the grant date) and PDF button. The line above the
  cards names the order; **Sort by** is among the filters.
- **Record panel**: choosing a row opens it over the page (Escape or the backdrop closes it):
  the PDFs first, then facts, filed-to-outcome progress and notes. **Edit** and **Add evidence** open the
  editor in the same place. **Record grant** (pending records; **Record registration** for a
  copyright) asks only for the date and, if at hand, the certificate PDF: it changes the outcome
  and nothing else, and refuses a record that already has one. A record without a filing date goes
  to the editor instead, as both dates are needed. Rejected and withdrawn go through
  Edit. A PDF opens in its own tab; if the
  file cannot be read, that tab says so and leads back to the record.

## On the project page

A project with filed or granted records shows a **Patents and copyrights** card above Documents
(`Pages/Projects/_ProjectIprCard.cshtml`): each record's title, category and position, a link to
the record, and the same **Open PDF** button as the register (`Pages/Shared/_IprPdfButton.cshtml`).
Without such records there is no card; rejected and withdrawn ones stay in the register only.

## The editor

- **Add IPR record** and **Edit** open the editor where the record panel opens, as a wider panel
  over the page (no separate drawer). Escape, the backdrop, **Cancel** or the close button leave
  it; with unsaved changes it asks first. Closing an edit returns to that record's panel.
- One form, one **Save**: record details, status and dates, project, notes and an optional
  **Evidence** PDF, also when creating a record. The record saves first, then the PDF is attached.
  If the PDF is rejected (not a PDF, too large) the record stays saved and the editor reopens on
  it with the reason, so nobody re-creates a duplicate.
- When a save is refused the editor returns with what was typed, and leaving it asks first. The
  browser cannot keep a chosen file, so the form says to choose the PDF again.
- Existing PDFs are listed in the Evidence section; each has its own remove button.
- Each uploaded PDF is also copied into the document repository (source `IPR`). Removing the PDF
  or deleting the record keeps that copy: the repository is an archive (decided 2026-10-25).
- After a save the register opens with the saved record's panel and a confirmation.
- Adding, changing or deleting a record, and attaching or removing a PDF, each leave an entry in the
  audit log (`Ipr.*`): who, when, the filing number and title, and what changed. The entry is best
  effort: if it cannot be written, the save still stands and the failure is logged.

## The Action list (`?tab=followup`)

- Each filing that needs action appears once, under its most urgent issue, in this order:
  **Long-pending filings** (pending more than 3 years), **Details to correct** (missing filing
  number or date, or a granted record without its date), **Not linked to a project**, **Missing
  evidence**. Its other issues show as tags.
- Issue filter (**All issues**, **Long pending**, **Details to correct**, **Not linked**,
  **Missing evidence**) with the number of filings carrying each issue; a filtered view lists
  every filing with that issue.
- Each row: title (opens the record's panel on the register), category and project, the issue
  tags, how long it has been pending (or its filing date) and one fix for editors: **Record
  outcome**, **Fix details**, **Assign project** or **Upload PDF**. The fix opens the editor at
  the right field; after saving, the Action list reloads so the next item is one click away.
  Viewers get **Open** instead.
- A link can still scope the list with the Register's filters (shown as removable chips above the view).

## Insights (`?tab=analytics`)

- Four figures for the current scope: **Grant rate**, **Median time to grant**, **Median pending
  age** and **Evidence coverage**.
- **Outcome by filing year**: filings made each year, split granted / still pending, with the
  grant rate. **Filings and grants by year**: filings in the filing year, grants in the year they
  came through. **Pending by age**: the four pending-age bands. **Patents and copyrights**: filed,
  granted, pending and rate per category.
- Every bar, band, figure and table count opens the register filtered to those filings (for
  example a grant bar opens `year=2022&dateBasis=Protected`), keeping the current scope.
- Scoped by the Register's filters (removable chips; search text does not apply).

## Redesign steps

The redesign landed in small PRs; nothing further is planned. The summary strip of step 1 was
removed on 29 Dec 2026 with the shared page top.

1. ~~Register workspace: summary strip, instant filters, Group by, record panel.~~ (done)
2. ~~Edit inside the record panel with one Save; attach the evidence PDF while creating a record.~~ (done)
3. ~~**Action list** replaces Follow-up: each filing once, under its most urgent issue, with a direct
   fix (assign project, upload evidence, record outcome).~~ (done)
4. ~~**Insights** replaces Analytics; every chart filters the register.~~ (done)
5. ~~Follow-up log (last followed up / next follow-up) for long-pending filings.~~ Dropped
   (2026-10-25): not needed; the Action list's long-pending group covers old filings.
6. ~~Clean-up: retire the Filters drawer (the view tabs carry the Register filters), the unused
   styles left in `site-ipr.css`, the unused scripts and the paging parameters.~~ (done)
