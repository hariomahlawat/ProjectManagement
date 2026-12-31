# Build and test PRISM ERP

This document records the repository's current build and validation path.

## Prerequisites

- .NET 8 SDK
- Node.js 22 (matches current GitHub Actions)
- npm
- PostgreSQL 16 for migration integration tests

## Offline production versus connected build

Production PRISM runs on an offline LAN. Development/CI restore commands below may require access to NuGet/npm registries, but deployed application behavior must not require those registries or other public Internet services.

For release readiness, distinguish two questions:

1. **Can the source be restored/built in the approved build environment?**
2. **Can the published application start and execute its required features with public Internet access unavailable?**

The second question is a production requirement. Where practical, release validation should include an offline-runtime smoke test using only the LAN/local dependencies that will exist at the deployment site.

## Restore

From the repository root:

```bash
npm ci
dotnet restore
```

The main .NET project intentionally depends on the Notebook frontend toolchain. `ProjectManagement.csproj` validates that required Node dependencies are present and may rebuild committed Notebook assets during `dotnet build` or publish.

## Standard validation

Run:

```bash
npm test
npm run check:notebook-assets
dotnet build
dotnet test
```

For view guardrails on a Unix-compatible shell:

```bash
npm run lint:views
```

`tools/check-views.sh` requires `bash` and ripgrep (`rg`) built with PCRE2. Because the Content-Security-Policy `script-src` has no `'unsafe-inline'`, it rejects inline `<script>` blocks, inline `on*` event handler attributes and `javascript:` URLs, matching across lines. It also rejects `<style>` elements, which `style-src-elem` blocks outside Development and a few routes. Script tags with `src` or `asp-src-include`, and data blocks (`application/json`, `application/ld+json`, `text/template`, `text/x-template`, `text/html`), are allowed. It exits 1 on a violation and 2 when it cannot run (missing path, ripgrep missing, without PCRE2, or failing), so a broken check never passes silently. Not checked: `style` attributes (allowed by `style-src-attr 'unsafe-inline'`), unquoted handler values, and markup inside comments. Its fixture tests run in the Lint Views workflow and as part of `npm test`; they are skipped, not failed, where bash or a PCRE2 ripgrep is unavailable (for example plain Windows).

`npm test` also runs the theme-coverage ratchet (`tools/theme-coverage.test.js`): it fails when a stylesheet gains literal colours, or literals that no dark-theme rule repaints, beyond `tools/theme-coverage-baseline.json`. Use the site tokens instead; after converting a page, run `node tools/theme-coverage.js --write` to lower the baseline (it refuses to raise one without `--allow-increase`). See [the dark theme doc](ux/dark-theme-palette.md).

`npm test` also runs the dead-declaration ratchet (`tools/css-dead-declarations.test.js`). A dead declaration is one that a later rule with the same selector, in the same or an unconditional `@media`, `@supports` or `@container` context, always overrides; they accumulate when a fix is layered on top instead of edited in place. A later value that an older browser may reject (`dvh`/`svh`/`lvh` and container units, `color-mix()`, `oklch()` and similar; the list is `RECENT_VALUE` in the tool) does not count as an override, because the earlier declaration is that browser's fallback, which matters on an offline LAN where browsers can be several versions old. The test fails when any stylesheet under `wwwroot/css` has more than `tools/css-dead-declarations-baseline.json` allows, or when the tool cannot read a stylesheet. The baseline is empty since November 2026, so every stylesheet must have none; edit the earlier rule instead of overriding it. The tool reads those three conditions (nested ones combine) and skips `@keyframes`, `@page` and `@font-face`; any other at-rule, or a stray brace, makes it stop with an error rather than report a file it cannot reason about as clean. `node tools/css-dead-declarations.js <file.css>` lists a file's dead declarations; `--fix` removes them and merges same-selector rules only where no rule in between sets a related property, so the cascade result cannot change. After a cleanup, `node tools/css-dead-declarations.js --all --write` lowers the baseline (it refuses to raise one without `--allow-increase`).

`npm test` also checks the `color-mix()` fallbacks (`tools/color-mix-fallbacks.test.js`). Edge and Chrome before version 111, which offline LAN machines may still run, do not support `color-mix()`: a value that combines it with `var()` resets when the page is drawn, so a background turns transparent, a border disappears and the Dark theme's mixed tokens go blank. `node tools/color-mix-fallbacks.js --write` writes a generated `@supports not (color-mix)` block at the end of every stylesheet under `wwwroot/css` that mixes colours. For each `color-mix()` (in `srgb` or `oklab`) it works out the colour for Light and Dark from the `:root` tokens of Bootstrap, `site.css` and the stylesheet, plus component tokens (such as `--cw-glass-hi`) wherever their value for that theme is certain. Mixed `:root` tokens get their computed colour, and every other rule repeats its value with each mix replaced by a generated token (`--pm-cm-N` in `site.css`, `--cm-<stylesheet>-N` elsewhere) defined for both themes. A mix whose colour depends on the element (a hue set per tile, a token redefined for a preview) cannot be worked out, so it falls back to its dominant colour as written: `var(--hue) 14%` into `transparent` becomes `transparent`, and `var(--hue) 78%` into `var(--line)` becomes `var(--hue)`. `node tools/color-mix-fallbacks.js --verbose` lists those. Browsers with `color-mix()` skip the blocks. The generated `:root` tokens are exempt from the theme-coverage count because they define both themes. After changing a `color-mix()`, or a token one uses, run the `--write` command and commit the result; the test fails while any block is out of date. `landing.css`, `auth-login.css` and `public-shell.css` keep their hand-written fallbacks instead (see [public pages](ux/public-pages.md)).

`:has()` (Edge and Chrome 105+) has the same problem on older browsers, which drop every rule that uses it. `wwwroot/js/core/has-fallback.test.js` checks two things. First, no stylesheet mixes `:has()` with other selectors in one list, because an older browser would drop the whole rule, ordinary selectors included; put the `:has()` selectors in a rule of their own. Second, the `:has()` rules that carry meaning have a twin under `html.pm-no-has`, driven by state classes (`pm-has-*`) that `wwwroot/js/core/has-fallback.js` keeps up to date. The script is loaded by the layout and runs only where `CSS.supports('selector(:has(*))')` is false. The twins cover which design card is chosen when its radio is hidden, keyboard focus on hidden inputs, the page not scrolling behind the open briefing-deck viewer, the media viewer's thumbnail strip, the photo timeline scrubber and the to-do strike-through. Other `:has()` rules are refinements an older browser can do without. To add a twin, add an entry to `RULES` in the script and a `.pm-no-has` rule after the `:has()` rule; the test fails if either is missing.

## Collage Studio browser tests

Collage Studio is also tested in a real browser with Playwright (a development dependency only; nothing in production uses it):

```bash
npx playwright install chromium
npm run test:browser
```

The tests build the page from the real `Pages/Tools/Collage/Index.cshtml` (`tests/browser/collage-page.js`), serve it with PRISM's own files from `wwwroot` (`tests/browser/serve.js`), and need no database or sign-in. The page builder understands only the Razor the page uses today and fails on anything else, so the test page cannot drift from the real one. The **Collage Studio browser tests** workflow runs them on every pull request; installing Chromium needs the Internet, so on an offline machine run them where a browser can be installed, or rely on CI.

The test page sends PRISM's **production security headers** and answers like the **collage API**, both read from `tests/browser/fixtures`. The .NET test `ProjectManagement.Tests/Tools/CollageBrowserFixtureTests.cs` takes the headers from a signed-in `200` answer of `/Tools/Collage` on the real host under Production settings, and the answers from the real API handlers, with one crest uploaded through the real sticker service. It also writes that crest's stored picture (`crest.png`, compared by its pixels) and the headers it is served with, which `serve.js` uses for `/api/collage/stickers/{id}/image`. The test fails when a fixture no longer matches. After a deliberate change to the headers or an answer, write the fixtures again and commit them:

```bash
PRISM_UPDATE_BROWSER_FIXTURES=1 dotnet test ProjectManagement.Tests --filter "FullyQualifiedName~CollageBrowserFixture"
```

Every browser test uses `tests/browser/test.js`, which fails the test when the page breaks the Content Security Policy. It sees a violation two ways: the page's `securitypolicyviolation` events (an init script passes each to the test at once, with the directive, the blocked address and the script line) and the browser's console message. A test can allow one, with its reason (`cspAllow`: patterns matched against the console text and against the event's `<directive> <blocked>` line); `collage.csp.spec.js` checks the check itself. On CI a test that passes only on its retry fails the run (`failOnFlakyTests`).

A test that replaces an answer with `page.route()` answers through `fulfillLikePrism` in `tests/browser/helpers.js`, so the answer carries the same production headers; `collage.session.spec.js` fails if a spec calls `route.fulfill` directly. That spec also covers a session that ends mid-edit (an `/api/collage` or picture answer of 401, or a redirect to the sign-in page, which the test server serves at `/Identity/Account/Login`) and a PRISM failure (500): the editor shows a plain message and keeps the collage.

The test server listens on port 7399, or on `COLLAGE_TEST_PORT` when it is set, and each port has its own results folder (`test-results/collage-<port>`, for traces and screenshots of failed tests). To run two test runs at once, for example from two worktrees, give each its own port:

```bash
COLLAGE_TEST_PORT=7481 npm run test:browser
```

### Other pages in the same run

`npm run test:browser` also runs the Chat tests (`chat.spec.js`), the Document Repository wide-screen test (`library.wide.spec.js`), the IPR register's list at each width (`ipr.spec.js`) and the Calendar tests (`calendar.spec.js`, `calendar.phone.spec.js`). They use the same server, the same security-policy check and the same workflow.

The Calendar tests build their page from the real `Pages/Calendar/Index.cshtml`, as someone who may edit events sees it (`tests/browser/calendar-page.js`); like the Collage builder, it fails on Razor it does not know. The event API is answered by the test from a small list that create, edit, delete and restore change, and the clock is fixed at Monday 28 December 2026. FullCalendar adds its own `<style>` block, which PRISM allows on `/Calendar` and nowhere else, so that page alone is sent with inline style blocks allowed; `CollageBrowserFixtureTests` checks that this is the only difference from PRISM's `/Calendar`. They cover what the JSDOM tests cannot: that the list behind "+2" can be read and the link covers no event, titles cut on whole lines, where focus and the scroll position are after a panel closes (opened by mouse and by keyboard), the Month shading, no text under 12px, long links in the details panel, the delete message with Undo, and on a phone the list opening at today, the chosen day carried to Week and Day, and the editor's tap sizes.

## Notebook assets

Notebook source inputs include JavaScript under `wwwroot/js`, the Notebook build tooling and the npm manifests. Committed outputs include the Notebook bundle, source map and manifest under `wwwroot/dist`.

Useful commands:

```bash
npm run build:notebook
npm run build:notebook:prod
npm run check:notebook-assets
```

Do not hand-edit generated Notebook outputs to make a check pass. Change the source/build inputs and regenerate.

The build reads sources with LF line endings, so a Windows checkout (CRLF working files) produces the same source map as CI. `check:notebook-assets` runs the build with Node directly and prints an error if a step cannot start, rather than exiting silently.

## Database migration validation

The repository contains a dedicated PostgreSQL migration workflow at `.github/workflows/database-migrations.yml`.

It currently:

1. starts PostgreSQL 16,
2. restores Node and .NET dependencies,
3. builds Release,
4. validates immutable migration metadata,
5. runs PostgreSQL migration integration tests.

The workflow uses:

```text
PRISM_RUN_POSTGRES_MIGRATION_TESTS=true
PRISM_TEST_POSTGRES_CONNECTION=...
```

For migration changes, reproduce the workflow locally where possible and ensure both the application migration lineage and Media Library migration lineage remain valid.

## Local demo data

`tools/dev-data/` holds SQL scripts that add clearly labelled demo records to a **local development database**, for checking pages that are empty without recent activity. Never run them against production or a shared database.

- `command-desk-demo-seed.sql` adds what the Command desk's "What moved forward" counts: two projects (stages completed, one project completed, ToT, proliferation), IPRs filed and granted, an FFC delivery and installation, visits, a training and activities, plus three closed tasks. Every name starts with `Demo · ` (IPR numbers with `DEMO-`). All dates count back from the day the script runs, so the records fall within the last 30 days. It needs the user names of an existing Project Officer and HoD, and does nothing if the demo projects already exist.
- `command-desk-demo-remove.sql` deletes only those records (and their child rows).

```bash
psql -v ON_ERROR_STOP=1 -v po_user=<po-user-name> -v hod_user=<hod-user-name> -d <dev-database> -f tools/dev-data/command-desk-demo-seed.sql
psql -v ON_ERROR_STOP=1 -d <dev-database> -f tools/dev-data/command-desk-demo-remove.sql
```

To bring the dates up to date, run the remove script and then the seed script. The demo projects get new ids each time.

- `molti-sre-demo-seed.sql` adds twelve MOLTI projects and SRE projects named `Demo · …` (docs/ux/molti-sre-projects.md): cases at different stages with dated stages and costs, most assigned to Project Officers by user name (`ankur`, `arpan`, `chinmay`, `nishant`, `claude_review_po`; a name the database does not have leaves the project unassigned), two with no officer, one dropped, two delivered. They are created as the first active HoD (else Admin). Safe to run twice: a title that already exists in its module is skipped.
- `molti-sre-demo-remove.sql` deletes every MOLTI or SRE project whose title starts with `Demo · `, with its stages, years, remarks and attachment records.

```bash
psql -v ON_ERROR_STOP=1 -d <dev-database> -f tools/dev-data/molti-sre-demo-seed.sql
psql -v ON_ERROR_STOP=1 -d <dev-database> -f tools/dev-data/molti-sre-demo-remove.sql
```

- `returned-plans-demo-seed.sql` adds eight projects named `Demo · Return N · …`, each with a timeline plan the HoD returned, shaped as `PlanApprovalService` leaves the rows: returned with nothing to fix, correction draft discarded, resubmitted then withdrawn, project handed to another PO, project completed, the older return shape, and two that were resubmitted (pending, and approved). It needs a Project Officer, a HoD and a second Project Officer (`-v other_po_user=…`). `returned-plans-demo-remove.sql` deletes only those projects. Because their names also start with `Demo · `, the Command desk remove script deletes them too, and the Command desk seed script does nothing while they exist.

- `photos-bulk-demo-seed.sql` builds a large photo library for scroll and speed checks of the Photos page: 6,000 catalogue rows by default (`-v items=20000` for another size), titled `Demo bulk …`, spread over 30 months with quiet days, ordinary days of 1 to 5 pictures and a few days of 40 or more, shown under the existing projects, about 3 in 100 of them videos, with mixed tile shapes. It copies the project photos and videos the Photos page already shows, so no image files are added and thumbnails still load; the copies sit under their own catalogue source (key `demo-bulk`) so the catalogue synchroniser leaves them alone. **It only runs in a throwaway database whose name starts with `prism_review_`** and stops anywhere else. Safe to run twice: it rebuilds the set. `photos-bulk-demo-remove.sql` deletes that source and its rows, under the same name check.

```bash
psql -v ON_ERROR_STOP=1 -d prism_review_<name> -f tools/dev-data/photos-bulk-demo-seed.sql
psql -v ON_ERROR_STOP=1 -d prism_review_<name> -f tools/dev-data/photos-bulk-demo-remove.sql
```

## CI note

`.github/workflows/notebook.yml` provides the broadest normal build/test path currently committed. The repository does not yet have one single workflow that expresses every required validation for every change type; use the affected-area tests plus the checks above.

Both .NET workflows write a `global.json` for the job that selects the .NET 8 SDK (`8.0.100`, `rollForward: latestFeature`) and fail if another SDK is chosen. GitHub runner images also carry newer SDKs and, without a `global.json`, `dotnet` builds with the newest one installed; when image `20261111` added .NET SDK 11, its Razor compiler failed on a nested interpolated string in `Pages/Analytics/Index.cshtml` (since rewritten) and builds passed or failed depending on the image a job landed on. The file is not committed, so a local build still uses the newest SDK on that machine. Moving to a newer SDK is a deliberate change: fix what it rejects first, then change the pin.

## Test parallelism

`ProjectManagement.Tests/xunit.runner.json` sets xUnit's `parallelAlgorithm` to `conservative`. Keep it that way.

xUnit runs tests on `maxParallelThreads` worker threads, which defaults to the processor count, so 2 on a GitHub runner. Before October 2026 the suite used xUnit 2.4, which has only the "aggressive" algorithm. Whenever a test awaited, that algorithm started another test class on the freed thread, so hundreds of tests were in flight at once. Every awaiting test's continuation then queued for one of those 2 threads, behind other tests' synchronous work: `WebApplicationFactory` booting a host inside `CreateClient()`, `Process.WaitForExit` in the publish-script tests, and EF model building. `WebApplicationFactory` tests waited in that queue for over 100 seconds, so `HttpClient` gave up with "The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing". The stack ended in `ResponseBodyReaderStream.ReadAsync`, because the TestServer response pipe resumes on xUnit's synchronization context. The .NET thread pool sat idle the whole time. Async tests that do not use a host were slowed too, typically 40–110 seconds each, but nothing timed them out. About 13% of `notebook` runs failed this way.

The conservative algorithm starts only as many tests as there are worker threads, so a test that is awaiting no longer competes with an unbounded queue. Do not raise `HttpClient.Timeout`, add retries or disable parallelization to work around a slow in-process host test. Look for synchronous blocking on the xUnit thread instead.

`longRunningTestSeconds` (60) with `diagnosticMessages` makes xUnit name any test still running after a minute in the test output, which is the first thing to check if such timeouts come back. `dotnet test --blame-hang` does not help here: vstest restarts its hang timer whenever any test starts or finishes, so it never fires while thousands of other tests keep completing.

## Before merging a change

At minimum, record:

- commands executed,
- whether the application built,
- tests run and their result,
- migration validation when schema is affected,
- frontend asset validation when Notebook inputs are affected,
- any checks that could not be executed and why.

Do not substitute an old `VALIDATION*.txt`, phase validation file or patch-bundle report for validation of the current commit.
