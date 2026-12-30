# The top of a module page

Agreed on 29 Dec 2026 after the owner found the rows of figure cards on Visits, Transfer of
Technology, IPR and Proliferation looked like a template. Tried against the old pages with real
local data before it was built.

## The rule

A figure stays at the top only if it **helps a decision** and is **not already on the page**. A
count that a filter button, a list heading or a chart shows is not repeated above it.

One exception, chosen by the owner: the **granted total on the IPR page**, because a grant is an
achievement. It is one figure with its emblem at the end of the tabs line, not a card, and it opens
exactly those records. The emblem (`wwwroot/img/ipr/granted-emblem.svg`) is PRISM's own drawing, not
an official mark.

## The parts (`wwwroot/css/components/page-top.css`)

| Part | Use |
| --- | --- |
| `pm-top-page` | The page body. The shell sets the width (`ViewData["UseFullWidth"] = true`), so every module page starts on the same line. |
| `pm-top`, `pm-top__text`, `pm-top__say` | The title, then one plain sentence. No small capitals above the title, no icon. |
| `pm-top-alert` | The part of the sentence that needs action: a link that opens exactly the records it counts. Left out when the count is zero. |
| `pm-top__actions` | The buttons, main one last. On phones the main button takes the room the others leave. |
| `pm-module-tabs` | Rounded glass tabs for the pages or views of one module: a tinted bar with the open tab raised (owner, 30 Dec 2026). |
| `pm-split`, `pm-split-key` | One bar for the parts of a whole, and a label with its number for each part. The numbers are in the labels, so the bar is hidden from screen readers. |

Do not add a row of figure cards. Where the parts of a whole matter, draw one bar with its labels,
as Proliferation and Transfer of Technology do.

## Pages

| Page | What the top says |
| --- | --- |
| IPR | The filings pending for more than three years, linked to the Action list; the granted total with its emblem beside the tabs. |
| Proliferation | How many projects and years; under it the total, split between SDD and 515 ABW, beside the search for one project (first on phones). Records to check are one line with one link. Its other pages use the same top and tabs. |
| Transfer of Technology | The share of the projects that need it that have finished; one bar under it: completed, in progress, not started (over and up to five years, and any with no completion year recorded), not known. Every label but the last two parts of "not started" opens those projects. |
| Visits (and Visit types) | The visits and visitors of the last 12 months; the filters on one line below. |
| Activities | What the list holds; it follows Visits, so the two stay alike. |
| Analytics | One sentence for each of its five modes; the figures that belong to a chart sit on that chart. |
