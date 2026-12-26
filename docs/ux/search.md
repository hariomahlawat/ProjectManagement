# Search: page and search box

How the Search page (`/Common/Search`) and the top-bar search box behave. Ranking,
indexing and the engines are described in [Search and OCR architecture](../search-and-ocr-architecture.md);
this page covers what the user sees.

## Search box (top bar and Search page)

One module, `wwwroot/js/navigation/search-combobox.js`, drives every search box. The top bar
uses it through `navigation/global-search.js` (loaded by `site.js`); the Search page through
`pages/search.js`. Both mark their input with `data-search-combobox`.

- **Accessible combobox.** The input has `role="combobox"`, `aria-controls` points at a
  listbox with a stable id (`<input id>-listbox`), and the highlighted row is announced with
  `aria-activedescendant`. Every row, including **See all results**, is a `role="option"`
  reachable with the arrow keys. A polite live region announces how many suggestions there are.
- **States.** Loading, no quick matches and suggestions unavailable each show their own row.
  A failed request never reads as "no matches"; Enter still runs the full search. When the
  sign-in has expired the box and the Filters panel say so; Enter, or **Sign in**, goes through
  the sign-in page and back to the search.
- **Escape** closes the suggestions and never clears the text (browsers clear `type="search"`
  on Escape by default). An empty submit is ignored.
- **Suggestion links** are followed only when they stay on this site's origin.
- **Highlighting** wraps the first match, preferring the start of a word, in `<mark>`. All
  text is set with `textContent`; nothing from the server is parsed as HTML.
- **Project covers.** A project result whose project has a cover photo shows it on the right,
  72 × 54 px (56 × 42 on phones), the small "xs" preview the dashboard uses, as web search
  shows a page's picture: text stays first, and results without a cover stay text-only (no
  placeholder). Covers are looked up for the page's projects when the page is built, not
  stored in the index, so a new cover shows at once. The image loads lazily, is decorative
  (empty alt; the title names the project) and opens the project but is not a tab stop. A
  cover that fails to load removes itself and the card goes back to text only. Other record
  types show no picture.
- **Recent searches.** The last six searches that ran and found something are kept in this
  browser only (the results page remembers them, not the search box; `localStorage`,
  key `prism.search.recent`), shown when the box is empty and on the landing and zero-result
  pages, with a **Clear recent searches** row. Blocked storage is ignored silently. Opening a
  suggested record is not a search, so it adds nothing to the list.
- **One highlighted row.** The row under the pointer becomes the active row, so the pointer
  and the arrow keys never highlight two rows. Focus leaving the search box without a click
  (a screen reader, a script) closes the list.
- **Shortcuts.** Ctrl+K (⌘K on Apple devices; the hint follows the platform) and `/` outside a
  text field focus the visible search box. Where the top-bar box is hidden (narrow screens),
  Ctrl+K opens the Search page.
- **Ways in.** The top-bar box on every page (a magnifier on phones), Ctrl+K or `/`, and
  "Search", the first item under Main in Menu. Menu is the only way to the empty Search page
  on desktop, as an empty top-bar search is held back.

## Landing page

The empty Search page has the search box, one line on how to search (name, acronym, case
number, file number or a word in the title) and the reader's recent searches. It shows no
fixed example searches, because they may not match what this reader can see.

## Results page

- **Category tabs.** The **All** count counts each project once, with its ToT, IPR and other
  linked records folded under it, so the category counts can add up to more; the All tab's
  tooltip says so. The selected tab always shows, at 0 when a filter leaves it empty.
- **Headings and landmarks.** One `<main>` (the layout's). A visually hidden `h1`
  ("Search results for …"), each result title is an `h2`. The tab title reads
  `“query” – 512 results – Search`. The result count is a `role="status"`; the active
  category tab has `aria-current="page"`.
- **Failure states** (from `SearchGatewayResponse`):
  - `IsUnavailable`: no engine could run. A red `role="alert"` banner with **Try again**;
    no result list and never "No results".
  - `IsDegraded`: Search V2 should have served but the bounded Legacy engine answered.
    An amber banner (`role="status"`) says results may be incomplete and names the filters
    that were not applied (project, status, file type, stage, date), only those that were set.
  - Legacy as the configured engine (V2 not rolled out to the user) with such filters in
    the URL: an amber banner names them. The Legacy engine does apply Source, so a Source
    filter keeps its chip in every mode.
- **Result card.** No type icon: the per-source icons were not ones people recognised, and the
  details row already names the source in bold (and says PDF for PDFs). Title (link), subtitle,
  three-line snippet (two on phones, where
  cards are tighter), and a details row:
  source, parent project (from the indexed match fields), status (left out when the subtitle
  already says it, as on project cards), date, file type, and where
  the match was found when it was not the title, in plain words ("Found in the project brief
  and the description", "Found in a related term"). Separators come from CSS, so a missing field
  never leaves a stray dot. Query latency is shown only to users who can open the admin
  Search diagnostics (`AdminPolicies.SecurityView`) or in Development.
- **More results.** "Showing 1–20 of 512 results". **Show more results** appends the next
  page in place, updates the range and moves focus to the first new result; a second tap
  while it loads is ignored; without
  JavaScript (or if the request fails) it opens the next page, which shows its own range and
  a **First results** link. If the index was rebuilt, or a record matching the search was
  added, removed or changed since the previous page (`StaleCursor`), the
  engine restarts from the first result and the page says so in a blue `role="status"` notice;
  **Show more** opens that page instead of appending results the reader has already seen.
  Back from a result (or a refresh) loads the added pages again, up to ten, and returns to the
  same place; only the number of pages and the position are kept, in that history entry.
- **Too short.** A search with fewer than two letters or digits runs no engine and says
  "Type at least two letters or digits" instead of "No results".
- **Photos.** On the first page of All, a row of up to eight photos after the third result, with
  **See all**; and a **Photos** tab with a grid of 40 at a time. A photo is found by the name of
  the project, visit, activity or event it belongs to, its title and captions, its albums, and
  the people tagged in it. Only tags a reviewer confirmed count, by the Photos page's rules, and
  a name needs its whole words. The tile then says **Tagged: …**, and **All photos of …** opens
  the Photos page for that person. With People switched off, tags are not used. One photo of each record comes first, then a second of each. The picture
  opens in the shared viewer, the name opens its record. Photos follow the Photos page's
  visibility rule and are read live, not from the index. The project and date filters apply;
  with a source, status, file type or stage filter there are none, as a photo has no such value.
  **Show more photos** continues after the last photo shown and leaves out ones added since the
  first page. If photos cannot be searched, All says so with **Try again** and shows the records;
  with the photo library switched off there is no row or tab, and an old link says so.
- **Words.** `-word` leaves out records with the word; `tank OR drone` finds either; words in
  quotation marks must appear together, in that order (word endings may differ). PostgreSQL keeps
  word positions for about the first 16,000 words of a text, so a phrase deeper in a very long
  document is not found in quotation marks; the zero-results page offers the search without them.
- **Did you mean** shows above the results when nothing matched the words themselves, or when
  only one or two records did: a scanned document can hold the same mistake.
- **Zero results.** Offers the did-you-mean search (filters kept), **Remove all filters**,
  **Search all categories**, recent searches and search tips.
- **Filters panel.** Anchored under the Filters button; header and Apply/Clear stay visible
  while the list scrolls (height capped to the space below the button). On phones it is a
  bottom sheet. Detailed facets load on first open with a skeleton, a **Retry** on failure,
  and an `AbortController`. Clicking outside or on the Filters button with unapplied changes
  keeps the panel open and says "Changes not applied yet"; Escape or the close button discards
  them and returns focus to the button. On phones the sheet is a modal dialog
  (`role="dialog"`, `aria-modal`) and the rest of the page is `inert` while it is open.
  Every applied filter has its tick box, at 0 and first in its list when it matches nothing.
  Date presets: last 30 days, last 12 months, this year. Dates are IST days, in the filter and
  on the cards.
  Active filter chips all read "Dimension: value"; a project chip is named from the facets or,
  when the project is not among them (for example with no results), from the project record.
- **Wide screens** (from 1200px). The results use the page; text keeps to about 120 characters a
  line. The **Filters** button opens the same panel as a column on the left, beside the results
  and never over them. It starts closed; the choice is kept in the browser
  (`prism.search.filters`), and `search-filters-early.js` applies it before the page is drawn, so
  the results do not jump. The counts load only while the column is open (one `handler=Facets`
  request for each search). Source, Project, Status and File type are open in it; a long list
  shows six choices and those chosen, then **Show all**. Several choices can be ticked together:
  **Apply** appears while a change waits. A click elsewhere or Escape leaves the column open; its
  close button hides it.
- **Category tabs** scroll sideways on narrow screens; the right edge fades while more tabs
  are hidden, and the chosen tab is scrolled into view.
- **Touch targets** on phones are at least 44px: chips, date presets, filter options, the
  Filters button and the clear and close buttons.
- **Print** prints the result list only, with each result's address.

## Styling

`wwwroot/css/pages/search.css` uses site tokens only (no literal colours), so Light and Dark
share every rule; the search-box popup lives in `navigation-shell.css` (`.pm-search-popup`,
`.pm-search-option`). Highlights use a translucent `--pm-warning` tint; metadata is at least
12px in `--pm-text-secondary`.

## Not done here

- **Sort by newest.** The engine orders by relevance only; a sort option needs a server-side
  change in `SearchEngine` and is left to the search-engine work.
