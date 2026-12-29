# PRISM ERP documentation

Use this index to navigate current engineering guidance. Historical package notes and patch-delivery instructions have been removed from the repository root; Git history remains the archive for those materials.

## Start here

| Document | Purpose |
| --- | --- |
| [../AGENTS.md](../AGENTS.md) | Rules and guardrails for Codex and other code agents. |
| [Current state](current-state.md) | Code-derived map of the present application and major domains. |
| [Engineering invariants](engineering-invariants.md) | Correctness, security, workflow, persistence and architecture constraints. |
| [Build and test](build-and-test.md) | Current restore/build/test commands and migration validation. |
| [Migration policy](engineering/migrations.md) | Immutable EF migration lineage, creation and deployment rules. |
| [Production readiness](deployment/production-readiness.md) | Current production startup/deployment contract. |
| [Production checklist](deployment/production-checklist.md) | Operator checklist for offline/LAN deployment. |
| [Offline WS2022 deployment](deployment/offline-ws2022.md) | Air-gapped Windows Server deployment guidance. |
| [Publication fonts](deployment/publication-fonts.md) | Preparing and validating publication fonts for offline deployment. |
| [Media Library external folders](media-library/external-folders.md) | LAN/NAS filesystem source architecture and failure behavior. |
| [Media Library operator guide](media-library/operator-guide.md) | Adding and operating optional LAN/NAS media sources. |
| [Housekeeping policy](housekeeping.md) | Rules for keeping durable guidance separate from delivery residue. |
| [Housekeeping inventory](housekeeping-inventory.md) | Record of the repository-root cleanup and retained exceptions. |

## Detailed references

The following documents contain useful subsystem detail. Some predate the current documentation reset, so validate material claims against current code before making architectural changes.

| Guide | Scope |
| --- | --- |
| [Architecture and configuration](architecture.md) | Earlier high-level wiring, request pipeline, authorization and startup description. |
| [Data and domain](data-domain.md) | Earlier entity/domain overview. |
| [Infrastructure and services](infrastructure-services.md) | Cross-cutting helpers, workers and service abstractions. |
| [Razor Pages catalogue](razor-pages.md) | UI/page inventory and role checks. |
| [Dark theme palette](ux/dark-theme-palette.md) | Neutral-graphite dark theme: palette, principles, the opt-in Light/Dark/System switch, what is covered and how to convert a page. |
| [Theme coverage](ux/theme-coverage.md) | Generated per-stylesheet count of literal colours and dark-theme gaps, grouped into conversion waves; enforced by `npm test`. |
| [Search page and search box](ux/search.md) | What users see: the accessible search box, recent searches, shortcuts, failure banners, result cards, filters and paging. |
| [Search: review fixes](ux/search-review-fixes.md) | The review of 15 Nov 2026 (UX 7, code 7.5): index rows that do not follow their project, lost index updates, query limits, page fixes, and the 11-PR fix plan. |
| [Search: second review fixes](ux/search-review-2-fixes.md) | The second review of 15 Nov 2026 (UX 7.5, code 7.5): a stage rule of its own, project edits that rewrite every document, near-miss noise, and the 8-PR fix plan. |
| [Search: third review fixes](ux/search-review-3-fixes.md) | The third review of 15 Nov 2026 (UX 8, code 8): a lost update across processes, document results that do not show why they matched, usage counts, and the 6-PR fix plan. |
| [Search: fourth review fixes](ux/search-review-4-fixes.md) | The fourth review of 15 Nov 2026 (UX 8, code 8): excerpt anchoring, the minus operator, phone excerpts, and the 5-PR fix plan. |
| [Search: fifth review fixes](ux/search-review-5-fixes.md) | The fifth review of 16 Nov 2026 (code 8): Search in the Menu, "unavailable" not "no results", stale rows across processes, IT/MOLTI/SRE projects in search, and the 6-PR fix plan. |
| [Search: sixth review fixes](ux/search-review-6-fixes.md) | The sixth review of 16 Nov 2026 (UX 8, code 8): basic-engine source names and the minus, related-chip counts, officer renames, suggestion order, and the 5-PR fix plan. |
| [Search: seventh review fixes](ux/search-review-7-fixes.md) | The seventh review of 26 Dec 2026 (UX 8, code 8): dropped filters, Back after Show more, did-you-mean on one match, photos, and the 2-PR fix plan. |
| [Configuration reference](configuration-reference.md) | Configuration keys and environment overrides. |
| [Chat](chat.md) | Person-to-person chat: buddy list, docked windows, API/hub contract, privacy position and configuration. |
| [Chat Files area (proposal)](chat-files-design.md) | Proposed Drive-style view over chat attachments: screens, endpoints, access rule, owner decisions. Not built. |
| [Projects module](projects-module.md) | Project workspace behavior and lifecycle narrative. |
| [Projects repository](ux/projects-register.md) | The `/Projects` list today (tabs, live search, filters, view choice) and the approved register redesign with its PR plan. |
| [Administration](ux/admin-module.md) | The Administration redesign: findable pages and settings (search, every-page index), a task-based Home and sidebar, plain wording, and the PR plan. |
| [Transfer of Technology](ux/tot.md) | The one ToT page (overview and register) and the shared project drawer, the review findings, and the redesign's PR plan. |
| [Project Officer briefing desk](ux/project-officer-briefing-desk.md) | PO landing page: brief-ready rules, inline posts and the services they reuse. |
| [Command desk](ux/command-desk.md) | HoD/Comdt desk: what moved forward, what waits on the viewer, what is lagging and which registers have gone quiet. |
| [Training tracker](ux/training.md) | The training register (filters, sort, month groups, phone cards), type colours, the Officers / JCOs / ORs split and the theme-aware trend chart. |
| [Visits to SDD](ux/visits.md) | The Visits register, record page and editor: what each shows, which figures follow the filters, messages and styles. |
| [Projects → Analytics](ux/analytics.md) | The four analytics modes: header, headline figures, expandable drill-downs, the one chart style (`pm-chart-defaults.js`) and the chart colour tokens. |
| [Document Repository pages](ux/document-repository.md) | The library, reader, upload and edit, manage and admin pages: layout, filters with counts, reading pane, dialogs. |
| [IPR Register](ux/ipr-register.md) | The IPR workspace: four-figure summary, instant-filter register with Group by, record panel, and the remaining redesign steps. |
| [Public pages](ux/public-pages.md) | Signed-out landing and sign-in pages: the prism concept, where the copy comes from, tokens and the signed-out theme switch. |
| [My account](ux/account-page.md) | The signed-in user's own page and Change password: layout, what each row does, files. |
| [Confirmation dialogs](ux/confirm-dialogs.md) | The one glass confirmation dialog (`PrismConfirm`): options, wording rules, behaviour and the plan for converting the remaining browser `confirm()` calls. |
| [Toasts](ux/toasts.md) | The one glass toast (`PrismToast`): server and script use, behaviour, wording rules and the conversion plan. |
| [The top of a module page](ux/page-tops.md) | The shared title, one-sentence summary, actions and tabs, and the rule for which figures may stand at the top. |
| [Top bar, Dashboard and workspace headers](ux/app-shell-and-dashboard.md) | What a signed-in user sees first: top-bar fit rules by width, the Dashboard greeting header, workspace page headers and minimum type sizes. |
| [Photos library](ux/photos-library.md) | The `/Photos` library: review findings of 11 Nov 2026, the approved design (continuous timeline, viewer, selecting, albums, people) and the 12-step build plan. |
| [Photos library: review fixes](ux/photos-library-review-fixes.md) | The review of 12 Nov 2026 after the redesign shipped (usability 7.5, code 7), its findings and the 10-step fix plan. |
| [People review and identity pages](ux/people-review.md) | `/Photos/People/Review` and a person's identity page: findings of 12 Nov 2026 against real faces, the approved design (three plain queues, one name field, Undo) and the 10-step build plan. |
| [Navigation drawer (Menu)](ux/navigation-drawer.md) | The Menu drawer: its fixed sections, what belongs in it (areas, not settings or actions), behaviour, compatibility and the reachability rule. |
| [Project Office Reports](ProjectOfficeReports_Directions.md) | Visits, Social Media, Proliferation, ToT, IPR and related reports. |
| [Timeline pipeline](timeline.md) | Canonical timeline rules, implemented plan revision behavior and remaining target semantics. |
| [Timeline implementation roadmap](timeline-proposal-roadmap.md) | Completed B/C milestones, historical gaps and open D/E boundaries. |
| [Phase D handoff](phase-d-handoff.md) | Code-grounded starting points, invariants, research checklist and implementation acceptance gates for approved Actual correction/backfill. |
| [Phase D implementation plan](phase-d-implementation-plan.md) | Approved design, release sequence, test matrix, acceptance criteria and implementation status for Actual correction/backfill (D-1 to D-3 merged). |
| [Phase D release runbook](phase-d-release-runbook.md) | Coordinated D-2 + D-3 release: topology and writer inventory (K-12), migration-execution decision record (K-13), runbook, staging acceptance and recovery, rollback, blocker register and go/no-go. |
| [Phase D release readiness](phase-d-release-readiness.md) | D-3e acceptance evidence, release-blocker register (#2683, K-12, K-13), UX observations and remaining steps before the coordinated D-2 + D-3 release. |
| [PDF Tools](pdf-tools.md) | Standalone in-browser PDF editor at `/Tools/Pdf`: privacy contract (nothing uploaded), offline assets, tools and limits. Plan for a Reduce size tool in [ux/pdf-tools-reduce-size.md](ux/pdf-tools-reduce-size.md); review fix plan in [ux/pdf-tools-review-fixes.md](ux/pdf-tools-review-fixes.md). |
| [Photo Tools](photo-tools.md) | Standalone photo tool at `/Tools/Photo`: privacy contract (in the browser; only Remove background and Passport photo ask the server, which stores nothing), how the target size is reached, limits. Build plan in [ux/photo-tools.md](ux/photo-tools.md); review fixes in [ux/photo-tools-review-fixes.md](ux/photo-tools-review-fixes.md); passport photo done for you in [ux/photo-tools-passport-done-for-you.md](ux/photo-tools-passport-done-for-you.md); second review fixes in [ux/photo-tools-review-2-fixes.md](ux/photo-tools-review-2-fixes.md). |
| [Photo Tools: Remove background](photo-tools-background-removal.md) | The server side of Remove background: the BRIA RMBG model, installing and turning it on, settings, load limits, privacy and troubleshooting. Review fixes in [ux/photo-tools-remove-background-fixes.md](ux/photo-tools-remove-background-fixes.md). |
| [Collage Studio](collage-studio.md) | Collage maker at `/Tools/Collage`: privacy contract (in the browser only, nothing sent or stored in PRISM; drafts in the browser), what ships for offline use and its licences, keys, phones, limits. Build plan and approved mockup in [ux/collage-studio.md](ux/collage-studio.md) (complete). |
| [Collage Studio: unit stickers and PRISM Photos (plan)](ux/collage-studio-library-and-unit-stickers.md) | Plan, 15 Nov 2026 (complete): Crests and logos uploaded by an administrator as stickers (Administration › Crests and logos), and From PRISM Photos in the collage. |
| [Collage Studio: review fixes (plan)](ux/collage-review-fixes.md) | Cold review 15 Nov 2026 (UX 7.5, code 7.5) and the 14-PR plan to reach at least 9 (built): drafts never lose photos, one change path, keyboard, phones, first use, browser tests and the editor split. |
| [Collage Studio: second review fixes (plan)](ux/collage-review-2-fixes.md) | Fresh review 16 Nov 2026 (UX 7.5, editor 7.5, server 8) and the 14-PR plan to reach 9 (built): draft and photo safety, one change path, phone canvas, keeping the user's choices, Preview equals Save, server tests and audit, production-like test page, editor split part 3. |
| [Collage Studio: third review fixes (plan)](ux/collage-review-3-fixes.md) | Fresh review 16 Nov 2026 (UX 7, editor 7.5, server and tests 8) and the 15-PR plan to reach 9 (built): lock everywhere, messages that never cover the page, neat placing, clearer settings, a simpler Save, phones, Dark and keyboard, a memory budget, an editor state store, editor tests, server fixes, a test page from the real page. |
| [Collage Studio: fourth review fixes (plan)](ux/collage-review-4-fixes.md) | Fresh review 16 Nov 2026 (UX 7.5, editor 7.5, server and tests 8.5) and the 15-PR plan to reach 9: a kept locked photo no longer empties a layout, toasts clear of the toolbar, casual prints on the page, phones, hidden items, editor bugs, named model operations, text measured outside the model, grouped parts, server snapshot and path base, harness edges. |
| [Collage Studio: fifth review fixes (plan)](ux/collage-review-5-fixes.md) | Fresh review 16 Nov 2026 (UX 7.5, editor 7.5, server and tests 8.5) and the 16-PR plan to reach 9: swap photos by dragging, layouts that turn with the page, no piled photos, toasts and casual frames, words off the seams, one way to change the collage, each part handed only what it calls, PRISM Photos dialog tests, no fixed waits. |
| [Collage Studio: fast and easy for new users (plan)](ux/collage-usability-plan.md) | Usability review 19 Nov 2026 (card 7.5, quick collage 6.5) and the 8-PR plan to reach 8.5 without removing anything: a start page with three choices (cards first), add photos first with layouts that fit, photos kept in order, one place to type a card's words, help that fits the page, and a shorter photo panel. PRs 2–7 merged 19 Nov; first-time check after them: invitation 8, collage 7; round 2 planned with the owner's decisions (empty date, WhatsApp or print size, A4 print sheets, no Layouts on cards). |
| [Chat: review and improvement plan](ux/chat-improvements.md) | Review 27 Dec 2026 (UX 7.5, code 8) and the plan: first the weak spots (typed text lost on a page change, offline flicker, tips, recent conversations, the Messages page, record links, speed), then new features that wait for the owner (discuss a record, make a task, catch up, saved messages and more). |
| [Collage Studio: invitation cards and posters (plan)](ux/invitations-posters.md) | Plan, 18 Nov 2026 (built 18–19 Nov; see its Status): ready-made military-style invitation cards (every size in common use, pocket and folded cards, front and back, print sheets, one card per guest) and posters, filled from a details form and fully editable. Cards open with the SDD logo; posters ask for a logo. Mockup: [mockups/invitations-posters.html](ux/mockups/invitations-posters.html). |
| [Document Repository](document-repository.md) | Who can read repository documents (active, deactivated, copied in from other modules), what is audited, upload and change rules. |
| [Search and OCR architecture](search-and-ocr-architecture.md) | Search/OCR implementation notes. |
| [Search V2 ranking](search-v2-ranking.md) | Normalisation, retrieval tiers, clustering, keyset paging, autocomplete/did-you-mean and how to measure relevance. |
| [Extending the platform](extending.md) | Older extension patterns and conventions. |
| [Action Tracker development note](action-tracker-development-note.md) | Action Tracker implementation detail. |
| [User guide](user-guide/README.md) | Operator-facing guidance. |
| [Manual tests](manual-tests/README.md) | Repeatable manual QA scripts. |
| [Compendium cover-slot tests](manual-tests/compendium-cover-slots.md) | Manual acceptance scenarios for publication cover-slot stability. |

## Operational assets

Durable operator scripts and queries live outside the repository root:

- `ops/database/production-migration-inventory.sql`
- `ops/database/production-startup-diagnostic.sql`
- `tools/Add-PrismMigration.ps1`
- `tools/Verify-SearchV2.ps1`
- `tools/Install-PrismPublicationFonts.ps1`
- `tools/Test-PrismPublicationFonts.ps1`

## Documentation maintenance rules

When changing behavior:

1. update a durable document only when it describes the affected behavior;
2. state important authorization, concurrency, transactional and audit invariants;
3. document configuration keys that operators must provide or understand;
4. prefer references to stable symbols/paths over fragile line-number citations;
5. do not create a new root-level phase README, patch-application guide or validation transcript as long-term documentation;
6. when documentation conflicts with current executable code, fix the documentation unless the code itself is the defect.

Historical cleanup is tracked by the policy in [housekeeping.md](housekeeping.md).
