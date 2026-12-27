# Offline Deployment and Production Readiness for Windows Server 2022 (IIS)

These notes capture the production hardening and offline deployment standard for **ProjectManagement** when running on **Windows Server 2022** in an air-gapped or LAN-only environment using a **self-contained .NET 8 publish**. Follow this guide to avoid post-deployment surprises and to keep updates routine and safe.

## A. Production readiness checklist

### A1. Configuration hygiene

- Maintain three appsettings files:
  - `appsettings.json` (base)
  - `appsettings.Development.json` (no secrets)
  - `appsettings.Production.json` (offline server values)
- Production values must override all server-specific settings: database host, storage paths, OCR paths, external URLs, upload limits, scheduled intervals, and search/OCR tuning.
- No hard-coded environment values: connection strings, file paths, and feature flags must come from configuration binding (`IOptions<>` or `builder.Configuration`).
- Keep hierarchical key naming intact so overrides via environment variables (double underscore) remain possible.
- Ensure production defaults cover:
  - `ConnectionStrings:DefaultConnection`
  - Document repository root path (outside site root)
  - OCR worker settings, temp paths, and queue sizes
  - Search settings (language, ranking weights)
  - Upload size limits and allowed extensions
  - Hosted service intervals

### A2. IIS hosting requirements

- Even with a self-contained publish, IIS requires **ASP.NET Core Module v2 (ANCM)** provided by the **.NET 8 Hosting Bundle** to process `<aspNetCore>` in `web.config`.
- The published `web.config` comes from the one in the repository root. Do not write one by hand.
  These settings are needed; when the server keeps its own `web.config`, check that it has them all:

  | Setting | Value | Without it |
  |---|---|---|
  | `aspNetCore` `hostingModel` | `inprocess` | Another mode adds a two-minute limit on every request |
  | `aspNetCore` `startupTimeLimit` | `3600` | IIS stops a long database update after 120 seconds (500.37) |
  | `aspNetCore` `shutdownTimeLimit` | `45` | IIS allows 10 seconds; background work may need 30, plus time to close down |
  | `requestLimits` `maxAllowedContentLength` | `268435456` | Uploads over about 28 MB fail |
  | `requestLimits` `maxQueryString` | `8192` | Long addresses fail with 404.15: chat catch-up after a lost connection, Review people for many selected photos |

- **WebDAV Publishing must not be installed.** It answers `PUT` and `DELETE` itself with 405, so saving
  and deleting in Calendar, Notebook, Remarks and other modules fails. Check with
  `Get-WindowsFeature Web-DAV-Publishing`; if it is installed and nothing else on the server uses it,
  remove it with `Uninstall-WindowsFeature Web-DAV-Publishing` and restart the server if asked.
- Do **not** add a `<modules>` section to `web.config`, not even to remove WebDAV. Windows Server locks
  that section unless the ASP.NET role feature is installed, and every page then fails with 500.19.
- `ProjectManagement.Tests/WebConfigContractTests.cs` checks these values in the repository, and that
  the upload limit stays above what the application accepts.
- Ensure `processPath` exactly matches the executable name.
- If the Hosting Bundle was installed before IIS, re-run or repair the installer after IIS is enabled.

### A3. Database and migrations discipline

> **Open decision K-13.** The application always applies pending EF Core migrations at startup (`Database:ApplyMigrationsOnStartup` is ignored), and `production-readiness.md` relies on that. This section requires reviewed SQL first. Both work with the current code; owners must choose one. See the [K-13 decision record](../phase-d-release-runbook.md#b-k-13-migration-execution-decision-record). This guidance stays unchanged until they decide.

- Do **not** auto-apply migrations in production. Apply reviewed SQL scripts instead.
- Deliver with each release:
  - `migration.sql` generated via `dotnet ef migrations script -i -o migration.sql`.
  - A short migration impact note summarizing schema changes and any data-destructive operations.
- Avoid drops/renames without data-copy strategy and explicit approval.

### A4. File storage separation

- Keep all persistent files outside the site root, e.g.:
  - `D:\PMData\Uploads`
  - `D:\PMData\Documents`
  - `D:\PMData\OcrCache`
  - `D:\PMData\Logs`
- Point appsettings to these external paths so IIS site folder contains only binaries and static assets.
- Refactor any module still writing inside the site root.

### A5. Logging and diagnostics

- Use offline-friendly logging to disk; ensure external log folder is writable by the IIS app pool identity.
- Keep stdout logging disabled by default; document how to toggle it quickly for troubleshooting.
- Provide a `/health` endpoint (planned; **not implemented** as of `5ee16e9f`) that checks:
  - Database connectivity
  - OCR tool availability
  - Storage path access
  - Search/index readiness

### A6. External dependency audit

- For air-gapped servers, every runtime dependency must be pre-installed or shipped with the app. List and validate:
  - Tesseract OCR runtime and language packs (exact folder path)
  - PDF/OCR helpers (e.g., ocrmypdf, poppler, ghostscript) if used
  - Poppler `pdftoppm` for Document Repository covers (optional: without it the library shows type-coloured covers). Put it on `PATH` or set `DocRepo:PdfToPpmPath`; test with `pdftoppm -v`.
  - The PDF viewer (pdf.js 4.10.38) ships inside the app under `wwwroot\lib\pdfjs-dist`; nothing to install.
  - Native libraries for image/video
  - NuGet packages with outbound calls
- Produce a dependency map with version, installer location, and a test command.

#### Compendium PDF runtime contract

- The Compendium is fully offline. Its pagination and final compositor both use the six DM Sans
  faces under `wwwroot\fonts\publications\dm-sans`; no web-font or CDN fallback is permitted.
- The release must include the self-contained win-x64 runtime, SkiaSharp native library, QuestPDF,
  PdfPig and the publication fonts. Validate the exact deployed folder before attaching it to IIS:

  ```powershell
  .\ProjectManagement.exe --compendium-offline-self-test
  ```

- A successful command returns one JSON line with `"status":"ok"`. It does not start the web
  host, connect to PostgreSQL, or use the network.
- Set `PRISM_PUBLICATION_FONTS_DIR` only when publication fonts are deliberately stored outside the
  site. The value points to the offline publication-font root containing `dm-sans`.
- Set `PRISM_COMPENDIUM_DIAGNOSTICS_DIR` to a durable writable folder such as
  `D:\PMData\Logs\Compendium`. Grant Modify permission to the application-pool identity. Failed PDF
  requests append a JSONL record correlated by the same reference shown to the publisher.

### A7. Security and LAN-only posture

- Remove or guard any code path that reaches public URLs, update feeds, telemetry, analytics, or CDN assets.
- Serve all static assets locally (no CDN).
- Confirm production authentication/roles do not rely on external identity providers.

## B. Release package contents (per update)

Include a versioned folder containing:

1. `/publish/` self-contained output (`win-x64`, `net8.0`)
2. `migration.sql` (if schema changed)
3. `ReleaseNotes.md` with version, date, functional changes, config key deltas, migration impact summary, and rollback notes
4. `DeploymentChecklist.md` referencing the deployment steps below

## C. Offline deployment guide (Windows Server 2022 + IIS)

### C1. One-time server preparation

1. Install IIS role/features: `Install-WindowsFeature Web-Server, Web-WebSockets, Web-AppInit, Web-Mgmt-Console`. WebSockets carry the live chat and notification updates. Do not add WebDAV Publishing (see [A2](#a2-iis-hosting-requirements)).
2. Install the **.NET 8 Hosting Bundle** offline, then restart IIS (required for ANCM v2).
3. Install PostgreSQL offline on a LAN host, configuring `listen_addresses` and `pg_hba.conf` for the subnet.
4. Create external data folders: `D:\PMData\Uploads`, `D:\PMData\Documents`, `D:\PMData\OcrCache`, `D:\PMData\Logs` with NTFS permissions: `IIS_IUSRS` read/write on data folders, read/execute on site root.

### C2. Publish command (dev machine)

```powershell
dotnet publish .\ProjectManagement.csproj -c Release -r win-x64 --self-contained true /p:PublishSingleFile=false /p:PublishTrimmed=false -o .\publish
```

The repository publish script performs the same self-contained publish plus font, native-runtime
and Compendium PDF self-test validation:

```powershell
.\ops\publish\create-publish-folder.ps1
```

Before publishing, the script checks that `Migrations/immutable-migration-ids.txt` is non-empty,
has no duplicate IDs, is in ascending order and lists exactly the `[Migration("...")]` IDs declared
under `Migrations/`, so its last entry is the newest migration. It also stops if two migration
source files declare the same ID. After publishing, it checks that the
published copy of the manifest is identical to the source manifest. If either check fails, it stops
with an error. The check reads the repository, so adding a migration through
`tools/Add-PrismMigration.ps1` needs no script change.

### C3. IIS site setup

1. Copy publish folder to `D:\Sites\ProjectManagement\current`.
2. Create App Pool `ProjectManagementPool` with **No Managed Code**, Integrated pipeline.
3. Create Site `ProjectManagement` pointing to `D:\Sites\ProjectManagement\current`; bind `https` on port 443 with a certificate the client computers trust. People cannot sign in over plain `http`: the sign-in cookie is sent only over `https`.
4. Open firewall inbound TCP port 443 for Domain/Private profiles.
5. Set IIS environment variable: `ASPNETCORE_ENVIRONMENT = Production`.

### C4. First deployment flow

1. Run `ProjectManagement.exe --compendium-offline-self-test` from the final deployed directory.
2. Verify database connectivity.
3. Apply `migration.sql` if present using `psql -h <db-ip> -U pm_user -d ProjectManagement -f migration.sql`.
4. Browse locally: `https://localhost/`.
5. Browse from LAN: `https://<server-name>/`.
6. Confirm startup health. No `/health` endpoint is implemented (verified at `5ee16e9f`). Instead, confirm the startup log reports "Database deployment boundary completed successfully" with no critical entries, and re-run `ops/database/production-migration-inventory.sql`. See the [Phase D release runbook](../phase-d-release-runbook.md#c-coordinated-d-2--d-3-release-runbook-proposed-until-k-12-and-k-13-are-resolved).
7. Generate a Compendium Preview PDF, verify its page count, then test the reviewed final download.

## D. Offline update and rollback SOP

### D1. Update steps

1. Take a database backup.
2. Place `app_offline.htm` into `current` for graceful stop. Background work may take up to 45 seconds to finish, and the program files stay locked until then; wait before copying, or stop the app pool.
3. Apply `migration.sql` (after review) if included.
4. Replace `current` binaries with new publish output. Keep the server's own `web.config` and `appsettings*.json`, and carry over the changes the release notes name. Compare the server's `web.config` with the table in [A2](#a2-iis-hosting-requirements) and add what is missing.
5. Remove `app_offline.htm`.
6. Smoke test: homepage, login/roles, document upload + OCR status, global search for known doc, and the startup-log and inventory checks (there is no `/health` endpoint).

### D2. Rollback steps

1. Place `app_offline.htm` to stop the app.
2. Restore previous publish folder (kept under `releases\previous`).
3. Remove `app_offline.htm`.
4. If rollback crosses a migration boundary, restore DB backup or run reverse migration plan.

## E. Ownership and immediate actions

1. Configuration audit: ensure all server-dependent values live in `appsettings.Production.json`.
2. Persistent storage audit: confirm no module writes inside the IIS site root.
3. Dependency map: produce full offline dependency list for OCR and document processing.
4. Migration discipline: enforce scripted migrations and impact notes.
5. Health endpoint: implement and document.
6. Deployment docs: keep this SOP under `/docs/deployment/offline-ws2022.md`.
