# Top bar, Dashboard and workspace headers

What a signed-in user sees first: the top bar on every page, and the Dashboard header they land on
after signing in. The aim is that the step from the [sign-in page](public-pages.md) to the app does
not feel like a drop in quality.

## Where it lives

| Concern | Code |
| --- | --- |
| Top bar markup | `Pages/Shared/_Layout.cshtml` (`pm-topbar`), `Pages/Shared/_LoginPartial.cshtml` (user menu) |
| Top bar styles | `wwwroot/css/navigation-shell.css` |
| Dashboard header | `Pages/Dashboard/Index.cshtml` (`db-header`), `IndexModel.Greeting` / `GreetingFor` |
| Dashboard styles | `wwwroot/css/pages/dashboard.css` |

## Top bar

Polished 2026-10-25 so the step from the sign-in page into the app is not a drop in quality:

- **One header, two tiers.** The top bar (52px) and the module sub-nav (46px) share one surface,
  a light frost of the card colour (`color-mix` at 94%, `blur(14px) saturate(1.4)`), with a single
  hairline between them and a soft shadow only where the sub-nav meets the scrolled page. The
  heights are fixed because other pages offset their sticky elements by them. Reduce Transparency
  and browsers without `backdrop-filter` get the solid card colour.
- **The prism signature.** A 2px rule along the top edge of the top bar runs the six spectrum hues
  (`--pm-spec-1..6`) in refraction order. It is the only spectrum in the shell; the Dashboard title
  keeps its own rule.
- **One active language.** Top tabs are 13px (`--pm-text-secondary`, active `--pm-text-strong`)
  with a short primary underline that grows in; nothing is filled. Sub-nav items are 12.5px pills,
  the active one a soft primary tint (`--pm-primary-soft` / `--pm-primary-strong`) with no border
  or bar. The module action (Create project) is the one filled button, in `--pm-primary`.
- **Brand lockup.** "PRISM ERP" uses the public pages' two-weight wordmark (`PRISM` strong,
  `ERP` muted) with the crest at 28px; the sub-nav's hidden alignment spacer repeats it.
- `wwwroot/css/navigation-shell.css` uses site tokens only for the shell, so Dark needs no remap
  beyond the filled button (dark text on the lifted blue); `node tools/theme-coverage.js` keeps it so.
- The module tabs (Dashboard, My Workspace, Calendar, Notebook, Photos, Projects, FFC, Documents)
  must fit without clipping on desktop widths. Room is made in this order:
  - **1600px and wider:** search box, avatar and the signed-in name (at most 10rem, then "…").
  - **Below 1600px:** the name gives way to the avatar. The user menu opens with "Signed in as
    *name*".
  - **Below 1400px:** the search box narrows and drops its Ctrl K hint.
  - **Below 1280px:** the search box becomes its icon (opens the search page).
  - **768–1199px (tablets):** if the tabs still do not fit, they scroll sideways and the right edge
    fades, so the last tab reads as "more this way". Every tab is also in **MENU**.
  - **Below 768px:** the tabs are hidden; **MENU** carries them.
- Checked at 1200, 1280, 1366, 1440 and 1600px with a long user name: no tab is clipped.

## Dashboard header

- One line: the page title ("Dashboard"), the IST date beside it, and what is coming up on the
  right. There is no greeting, eyebrow, subtitle or "Loaded …" stamp; the load
  time is the title's tooltip. `IndexModel.Greeting` / `GreetingFor` still exist for other callers
  and tests but the page no longer shows them.
- A 3px spectrum rule under the title (`--pm-spec-1..6`, the sign-in prism's six hues) is the only
  place the whole rainbow appears in the page content (the top bar's edge rule is the shell's).

- **Coming up** (`db-coming`, `Services/Dashboard/DashboardComingUp.cs`, added 2026-12-28): the next
  seven days in the free space beside the title, so the cards below start at the same height with it
  or without it. With nothing coming, nothing is drawn.
  - Events with their repeats, birthdays and anniversaries (unless the viewer hides them in the
    Calendar) and days the office is closed. The events come from the query My Workspace uses.
  - Each is two lines: when ("Today, 15:00", "Wed 30 Dec, all day"; under way, until
    when: "Now, until 18:00", "Until Wed 30 Dec"; today and tomorrow in the link
    colour) and the title, with the Calendar's colour for the category as a bar. A long title is cut;
    the tooltip has it whole, with the place.
  - Four from 1500px, three below that; "N more" opens the Calendar, on a phone as a list of these
    seven days. Below 1024px there is no room beside the title, so they go under it, where no date is
    cut; on phones the next two, one below the other.
  - An item opens the Calendar on that event (`/Calendar?date=yyyy-MM-dd&event=<occurrence id>`).

## Dashboard colour rules (2026-10-25)

Ink and white with a few small jewels, so the page does not read as a downgrade after the public
pages, and never as a barber pole:

- The page is neutral (`--pm-main-bg`); cards are white (graphite in Dark) with a visible hairline
  edge and a soft shadow (`--pm-shadow-card`). Card titles and headline figures use
  `--pm-text-strong`; captions use `--pm-text-muted` (5:1 or better) at 12px or above.
- Each card owns **one** hue from the spectrum tokens (`db-hue-4` cyan, `db-hue-5` blue, `db-hue-6`
  violet; `--db-hue` inside the card). It appears only on the card's icon and its sparkline or lead
  bar (meters, the lifecycle bar, a 3px rule on the primary tile). No tinted fills behind text, and
  never two hues inside one card. Sparklines read `--db-hue` and `--db-surface` from the stylesheet
  (`wwwroot/js/pages/dashboard.js`), so Dark gets the lifted hues automatically.
- Green, amber and red mean good, waiting and failed (the change arrows, the document-processing
  card, the map's planned units) and are not used as decoration.
- `wwwroot/css/pages/dashboard.css` uses site tokens only; `node tools/theme-coverage.js` keeps it so.

## Type sizes

- Dashboard text is at least 12px (`.75rem`); small uppercase labels at least 11px (`.6875rem`);
  what used to be 11–12.5px is now 13px (`.8125rem`). The same floor applies to the FFC map widget
  (`wwwroot/css/widgets/ffc-simulator-map.css`). Keep new Dashboard text at or above these floors.
- My Workspace uses the same floors: the workspace rail, Officer workload and
  the other command views (`wwwroot/css/command-workspace.css`) and Conference review
  (`wwwroot/css/officer-conference.css`).

## Conference review by screen width

Each conference row (the officer's own review and the command Conference review) has three
columns: the item, the conference direction and the progress after it
(`wwwroot/css/officer-conference.css`). The grid reads `--oc-grid-columns`, and the breakpoints
change that variable. Setting `grid-template-columns` in a media query does not work there, because
the later `.oc-item` rule wins at every width; until 10 Nov 2026 that left the rows three fixed
columns wide on tablets and phones.

- **1280px and wider:** three columns with minimum widths (260 / 285 / 380px).
- **Below 1280px:** the three columns shrink in proportion instead of overflowing beside the rail.
- **1100px and below:** two columns (item, direction), progress on its own row below.
- **760px and below:** one column; item, direction and progress stack.
- The header takes two rows at 1260px and below (its three parts need about 1252px).

Checked at 16 widths from 1440px to 390px on both views: no horizontal scroll, and the layout at
1280px and above is unchanged.

## My Workspace rail

The rail (`Pages/Workspace/_CommandWorkspaceRail.cshtml`, "Workspace rail" section of
`wwwroot/css/command-workspace.css`) is one sheet of glass in the public pages' style: the frost,
gleam, directional rim and lens of `landing.css`, scoped here as `--cw-glass-*` tokens because
`landing.css` is not loaded in the app. An aurora of the prism hues drifts behind the identity
block for the frost to catch (`.cw-local-rail__aurora`; it stops under Reduce Motion, and Reduce
Transparency makes the rail solid). Only the rail blurs; its items are tinted solids.

- Identity: the PRISM mark as a glyph (one beam in, five rays out, coloured from the hue tokens)
  on a frosted tile, then the role chips PO and Command. The one-line role label used to truncate.
- Lens switch: a frosted pill whose lit pane slides to Personal or Command.
- One hue per group, from `--cw-hue-*`: My work blue, Command oversight violet, System adoption
  cyan, My resources amber. The group label carries a hued dot; the active item has a tinted fill,
  a glowing left rule, its icon on a hued tile and its count badge in the hue. Collapsed, the hues
  stay on the icons and the rule.
- Light and Dark both come from the token blocks at the top of the file (lifted hues and smoked
  glass in Dark); the rail has no separate dark rules.

## My Workspace page headers

Every command view opens with the same header: a small "Command oversight" / "Project monitoring"
label, a large title and one line on what the view shows (`cw-page-header` for Officer workload,
matching Conference review and Briefing decks; the Command desk has its own).

**Project analytics** in the Command oversight group opens the Analytics page (Ongoing tab). It
replaced Project portfolio on 27 Oct 2026, which drew a second, thinner copy of the same stage
chart; `/Workspace?mode=command&view=portfolio` now redirects there, carrying any chosen parent
categories (`ParentCategoryIds` → `ongoingStageParentCategoryIds`). The stage-wise project list
is the Projects register's Active tab (choose a stage in its pipeline).
