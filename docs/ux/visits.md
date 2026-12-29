# Visits to SDD

The Visits module records the dignitaries, courses and delegations hosted by the Simulator
Development Division: when they came, who they were, how many, what was discussed, and the
photos. Everyone signed in can read it; Admin, HoD and Project Office record and edit visits
(`ProjectOfficeReportsPolicies.ManageVisits`); only Admin manages visit types.

## Where it lives

| Concern | Code |
| --- | --- |
| Queries, create/update/delete, remarks preview, list thumbnail | `Areas/ProjectOfficeReports/Application/VisitService.cs` |
| Photos (upload, cover, derivatives, serving) | `VisitPhotoService.cs`, `Pages/Visits/ViewPhoto.cshtml.cs` |
| Excel and PDF exports | `VisitExportService.cs`, `Utilities/Reporting/Visit*Builder.cs` |
| Register (the module's main page) | `Pages/Visits/Index.cshtml(.cs)`; `/Visits/All` redirects here with its filters |
| Record page, forms | `Pages/Visits/Details`, `New`, `Edit`; fields `_VisitFields` + `VisitFormInput`, photo chooser `_PhotoPicker`, gallery `_PhotosPartial` |
| Photo viewer | The shared `Pages/Shared/_MediaViewer.cshtml` (`wwwroot/js/widgets/media-viewer.js`), as on Photos and project pages; items from `VisitMediaViewerItems` |
| Styles | `wwwroot/css/project-office-reports/visits-register.css` (register, type tags), `visits-details.css` (record, gallery), `visits-editor.css` (forms); site tokens only |
| Script | `wwwroot/js/pages/project-office-reports/visits.js` (charts, row clicks, cover fallback, upload checks) |

## The register (`/ProjectOfficeReports/Visits`)

1. **Header** (the shared page top, [page-tops.md](page-tops.md)): title, one sentence with the
   visits and visitors of the last 12 months (today included), and the actions: **Visit types**
   (Admin), **Export** (a menu: Excel workbook or PDF report with photos, both for the visits
   matching the current filters, and the menu says which), **Record visit** (managers). The
   sentence always covers the **whole register**, whatever the filters. There are no figure cards:
   the list below shows the latest visit and how many are on record.
2. **Filters** on one line: search, type and date (a button that opens From and To). Type applies
   at once, the dates with **Apply**. Search matches the visitor, the remarks and the type
   name. Inactive types stay in the type list, marked "(inactive)", because older visits carry them.
   Each active filter is a chip that removes just that filter; **Clear all** removes them all.
3. **Register**: the count and visitors for the filters, sort (newest, oldest, largest group,
   visitor A–Z, type) and rows per page (25, 50, 100). In date order the rows are grouped under
   month headings that show the month's totals across every matching visit, not only this page.
   - A row shows the date block (day, month and year, weekday), the cover photo (or the first photo
     when no cover is chosen) with the photo count (a visit without one keeps only the space, so the
     names line up), the visitor, the opening of the remarks, the
     type and the number of visitors. The remarks preview drops the visitor's name when the remarks
     start with it, since the name is on the line above.
   - The visitor name is the link to the visit; a click anywhere else on the row opens it too
     (Ctrl/Cmd-click opens a new tab). Managers get **Edit**.
   - Each type has a colour slot (1–6, by type name) used by both its tag and the type chart.
   - On phones each visit is a card: date block and visitor, the photo across the card, then type,
     visitors and Edit. Nothing scrolls sideways.
4. **Trends** follow the filters and say so: visits (bars) and visitors (line, straight segments)
   for the last 12 calendar months, and the mix of types for the last 12 months or all time. Chart
   colours come from the `--pm-chart-*` tokens and redraw when the theme changes; downloads keep
   the card background.

## The record page (`/Visits/Details/{id}`)

- Breadcrumb back to the register, then a plain header: the type tag (same colour as on the
  register), the visitor as the title, the date, the number of visitors and photos, and **Edit
  visit** / **Delete** for managers. Delete asks first and removes the photos too.
- The cover photo (or the first photo when none is chosen) shown large; it opens the photo viewer
  at that photo. **All N photos** jumps to the gallery.
- **Remarks** as typed, paragraphs and line breaks kept.
- **Photos**: the gallery. Managers get a link
  to the photo manager on the edit page.
- Beside them (below on narrow screens): **The visit** (date, type, visitors, photos; a type no
  longer used for new visits says so) and **Record**: who recorded it and when, and who last
  edited it and when, in IST. An edit within two minutes of recording does not count as an edit.
- A missing visit shows "Visit not found" with a way back, under a 404 status.
- A photo or cover whose file cannot be served shows a quiet "unavailable" placeholder.

## Record a visit and Edit visit

- Both forms render the same fields from `VisitFormInput` through `_VisitFields.cshtml`, in the
  same order: date, type and number of visitors on one row, then the visitor and the remarks
  (with a character counter against the 2,000 limit). Record starts from today's date in IST.
- Photos use `_PhotoPicker.cshtml`: previews of each chosen photo, its size, and a check against
  the limits (count, size per photo, total) that stops the form being sent while the selection
  breaks them. The server checks the same limits again.
- **Record visit** opens the new visit's record page; **Record and add another** returns to an
  empty form. Saving an edit returns to the record page. A rejected edit keeps what was typed.
- On Edit, the photo manager (`#visit-photo-manager`) uploads more photos and sets the cover or
  deletes a photo; each returns to the photo manager. Photos save on upload, separately from the
  details form. Captions are set per upload batch; there is no per-photo caption editor yet.
- The footer with the buttons stays in view on long forms, except on phones.
- From 992px wide the forms use two columns (`.visit-editor-split`): the fields on the left and
  the photos beside them, so the save bar never covers the photo area. On Record the save bar
  is its own strip under both columns. Narrower screens stack the two cards.
- The Activities add and edit form (`Pages/Activities/Edit.cshtml`) uses the same styles
  (`visits-editor.css`), so the two forms look alike: one card of fields, "Photos and files"
  beside it, a quiet Cancel link and the main button on the right. On Edit it shows small
  copies of up to four photos already attached and a link to the activity page, where files
  are removed (only photos that already have a small copy in the photo library are shown).
- On both Record a visit and the Activities form the main button is first in the page, so Enter
  in a field saves, not "… and add another"; it is shown on the right, so Tab reaches it before
  the button to its left.
- Saving an activity opens its page, as recording a visit does; **Save and add another** returns
  to an empty form. A delete request made from the activity page stays on that page.
- Both Activities forms (the edit form and **Add photos and files** on the activity page) use one
  file chooser, `Pages/Activities/_ActivityFilePicker.cshtml`: the drop zone is the only Tab
  stop, files of a kind that cannot be added are left out and named, and the zone turns red only
  when nothing could be kept. While a save or upload is on its way the pressed button reads
  "Saving…" or "Adding…" and the buttons are locked (`data-activity-busy-form`).

## The activity page shares the record page's shape

`Pages/Activities/Details.cshtml` uses the record page's styles (`visits-details.css`): the same
header (type, title, full date, location, counts, **Edit activity**), panels on the left and
**The activity** and **Record** on the right. What an activity adds is in
`wwwroot/css/activities/details.css`: the upload panel behind **Add photos and files**, photo
tiles with download and remove on the photo (no file names), videos, and documents listed with
their names. Photos open in the shared viewer (`_MediaViewer`, group `activity-photos`), the
same one a visit uses. **Record** is shown only to those who can manage the activity, as the
old "Admin details" card was.

## The Activities list

`/Activities` is laid out as this register is and uses its styles (`visits-register.css`) for
everything the two share; only the cards and the table are its own
(`wwwroot/css/activities/index.css`).

- **Same frame.** The same width and page top as Visits, and the buttons
  in the same order with the main one, **Add activity**, on the right. One name, "Activities",
  also in the Decision Centre.
- **Filters.** One row without a box, each with its label: Search, Activity type, From, To, Photos and files,
  and one **Apply**. Nothing hides behind "More filters" and nothing is pinned. Each filter that
  is set shows below as a chip that removes only itself, with **Clear all**. A link from the
  Command desk that leaves out activities later today shows as an "Up to now" chip.
- **Result line.** The count and how many have photos or files, then **Sort** (applies at once)
  and the cards or table switch.
- **Cards.** Grouped by month with the month's count. **Open** and **Edit** carry their words,
  and the whole card opens the activity (the title link covers the card and only the buttons sit
  above it; the small previews are pictures, not links to the files). The brief stops at a
  readable width.
- **Empty states.** "No activities match these filters" with **Clear filters**, or, when nothing
  has been recorded at all, "No activities recorded yet" with **Add the first activity** for
  those who may add one.
- **Pages.** The register's pager: Previous, page numbers, "Page 2 of 7", Next. The page number
  travels as `PageNumber`, as on Visits (as `Page` it clashed with the name Razor gives the
  page itself, and the links stayed on page one). A page number past the end opens the last
  page that exists.
- **Phones.** The filters stack (From and To side by side), the date is one line above the
  title, and Open and Edit are two full buttons at the foot of the card. The table view shows
  the cards. It does so below 992 px, the width the five-column table needs; narrower than that
  the table scrolled sideways and hid Open and Edit.
- The wording is "photos and files" throughout.
- **Reading size and tags.** Nothing on a card or in the table is smaller than 12 px. The type
  tag is the one the activity page shows (soft blue, one line).
- **One stop per activity.** **Open** goes where the title goes, so it is for the eye and the
  pointer only (`tabindex="-1"`, hidden from screen readers); the keyboard meets the title link
  and **Edit**, as on Visits.
- **Shared with Visits.** The current page number takes the card colour for its text, so it
  reads in Dark as well as Light. On phones the buttons, fields, chips and page numbers of both
  registers and both forms are 44 px high.

On the activity page a photo whose file cannot be served shows the same quiet "Photo unavailable"
tile as a visit's gallery.

On the activity page a photo whose file cannot be served shows the same quiet "Photo unavailable"
tile as a visit's gallery.

A visit without a photo shows a quiet grey tile in the register.

## Visit types (`/VisitTypes`, Admin)

- Reached from the register header (**Visit types**, Admin only) and the menu.
- A table of types with their tag colour, description, number of visits (a link to the register
  filtered to that type) and status: **In use** or **Not offered for new visits**.
- **Stop offering** / **Offer again** switches whether officers can choose the type for a new visit;
  existing visits keep it and it stays in the register filters. **Delete** appears only for a type no
  visit uses, and asks first. Renaming a type changes it on every visit that uses it.

## Viewing photos

Visit photos open in the shared full-screen viewer used by Photos and the project pages, from the
record page (gallery and cover) and from Edit's photo manager:

- Previous and next (buttons, arrow keys, swipe), with "3 of 10".
- Zoom from 50% to 300% (buttons, + and − keys, double-click; 0 resets).
- **Open in a new tab**: the original file. **Download**: the original as `visit-2026-06-15-1a2b3c4d.jpg`
  (visit date and photo), served by `ViewPhoto?download=true`.
- The title is the photo's caption, or "Cover photo" / "Photo N". The line above it gives the visit
  and its date, and when the photo was added (IST).
- The open photo is kept in the address (`#media=photo-…`), so a link opens that photo. Closing
  restores the address the page had.
- Focus stays in the viewer while it is open and returns to the thumbnail; Esc closes it.

## Messages

Server messages use the shared layout toasts: `TempData["ToastSuccess"]` and `TempData["ToastError"]`.
Do not add a page-level toast pipeline. Browser-side checks (too many or too large photos) call
`showToast` in `visits.js`, which renders the same `app-toast` markup.

A failed export returns to the register with the filters kept and the reason as an error message.
