const fs = require('fs');
const path = require('path');
const assert = require('assert');

const root = path.resolve(__dirname, '../../..');
const read = rel => fs.readFileSync(path.join(root, rel), 'utf8');

function test(name, fn) {
  try {
    fn();
    console.log(`PASS ${name}`);
  } catch (error) {
    console.error(`FAIL ${name}`);
    console.error(error.message);
    process.exitCode = 1;
  }
}

test('activity details uses one shared photo viewer and dedicated assets', () => {
  const view = read('Pages/Activities/Details.cshtml');
  assert.match(view, /activities\/details\.css/);
  assert.match(view, /activity-details\.js/);
  assert.match(view, /data-media-viewer-open="@ActivityMediaViewerItems\.Group"/);
  assert.match(view, /<partial name="_MediaViewer" \/>/);
  assert.doesNotMatch(view, /photo-modal-/);
  assert.doesNotMatch(view, /No photos uploaded\./);
  assert.doesNotMatch(view, /No videos uploaded\./);
  assert.doesNotMatch(view, /No documents uploaded\./);
  assert.doesNotMatch(view, /No other files uploaded\./);
});

test('details media mutations flow through ActivityService', () => {
  const model = read('Pages/Activities/Details.cshtml.cs');
  assert.doesNotMatch(model, /IActivityAttachmentManager/);
  assert.match(model, /_activityService\.AddAttachmentAsync\(/);
  assert.match(model, /_activityService\.RemoveAttachmentAsync\(/);
});

test('attachment mutations persist activity audit metadata with the attachment change', () => {
  const service = read('Services/Activities/ActivityService.cs');
  assert.match(service, /LastModifiedAtUtc\s*=\s*_clock\.UtcNow;[\s\S]*?_attachmentManager\.AddAsync\(/);
  assert.match(service, /LastModifiedAtUtc\s*=\s*_clock\.UtcNow;[\s\S]*?_attachmentManager\.RemoveAsync\(/);
});

test('attachment policy supports more records and larger videos', () => {
  const manager = read('Services/Activities/ActivityAttachmentManager.cs');
  const validator = read('Services/Activities/ActivityAttachmentValidator.cs');
  assert.match(manager, /MaxAttachmentsPerActivity\s*=\s*50/);
  assert.match(validator, /MaxStandardAttachmentSizeBytes\s*=\s*25\s*\*\s*1024\s*\*\s*1024/);
  assert.match(validator, /MaxVideoAttachmentSizeBytes\s*=\s*200\s*\*\s*1024\s*\*\s*1024/);
  const client = read('wwwroot/js/pages/activity-details.js');
  assert.match(validator, /MaxUploadBatchSizeBytes\s*=\s*200\s*\*\s*1024\s*\*\s*1024/);
  assert.match(client, /dataset\.batchMax/);
  assert.match(client, /Together these files exceed/);
});

test('new activity date is enforced conditionally and duplicate title is not blocked', () => {
  const validator = read('Services/Activities/ActivityInputValidator.cs');
  const editModel = read('Pages/Activities/Edit.cshtml.cs');
  assert.match(validator, /existing is null/);
  assert.match(validator, /Event date is required/);
  assert.match(editModel, /ValidateEventDate\(existing\)/);
  assert.match(editModel, /existingActivity is null \|\| existingActivity\.ScheduledStartUtc\.HasValue/);
  assert.doesNotMatch(validator, /ExistsByTypeAndTitleAsync/);
  assert.doesNotMatch(validator, /already exists for the selected type/);
});

test('hard duplicate title index is removed by model and migration', () => {
  const db = read('Data/ApplicationDbContext.cs');
  const migration = read('Migrations/20261216230000_AllowDuplicateActivityTitles.cs');
  assert.doesNotMatch(db, /UX_Activities_ActivityTypeId_Title/);
  assert.match(migration, /DropIndex/);
  assert.match(migration, /UX_Activities_ActivityTypeId_Title/);
});

test('activity authorization is centralised and stale edits carry row version', () => {
  const policy = read('Services/Activities/ActivityAuthorizationPolicy.cs');
  const service = read('Services/Activities/ActivityService.cs');
  const edit = read('Pages/Activities/Edit.cshtml');
  const editModel = read('Pages/Activities/Edit.cshtml.cs');
  assert.match(policy, /CanManage/);
  assert.match(policy, /CanRequestDelete/);
  assert.match(service, /ActivityAuthorizationPolicy/);
  assert.match(edit, /Input\.RowVersion/);
  assert.match(editModel, /ExpectedRowVersion/);
});

test('pending delete state is rendered instead of a second delete request', () => {
  const view = read('Pages/Activities/Details.cshtml');
  assert.match(view, /Deletion pending/);
  assert.match(view, /Model\.HasPendingDelete/);
});

test('file lifecycle protects database consistency on add and delete', () => {
  const manager = read('Services/Activities/ActivityAttachmentManager.cs');
  assert.match(manager, /Failed to roll back activity attachment file/);
  assert.match(manager, /orphaned activity attachment file/);
});


test('activities remain standalone institutional records without project or industry linkage', () => {
  const files = [
    read('Services/Activities/IActivityService.cs'),
    read('Services/Activities/ActivityService.cs'),
    read('Pages/Activities/Edit.cshtml.cs'),
    read('Pages/Activities/Details.cshtml.cs')
  ].join('\n');
  assert.doesNotMatch(files, /ActivityProject|ProjectId|IndustryPartnerId|IndustryPartner/);
});


test('activity photos use media-library derivatives with protected-source fallback', () => {
  const detailsModel = read('Pages/Activities/Details.cshtml.cs');
  const indexModel = read('Pages/Activities/Index.cshtml.cs');
  assert.match(detailsModel, /BuildMediaUrl\(asset\.Id, "thumb"/);
  assert.match(detailsModel, /BuildMediaUrl\(asset\.Id, "preview"/);
  assert.match(detailsModel, /\?\? photo\.InlineUrl/);
  assert.match(indexModel, /variant = "thumb"/);
  assert.match(indexModel, /CreateInlineUrl\(media\.StorageKey/);
});

test('concurrency conflict does not silently advance the stale edit token', () => {
  const editModel = read('Pages/Activities/Edit.cshtml.cs');
  assert.doesNotMatch(editModel, /catch \(ActivityConcurrencyException[\s\S]*?Input\.RowVersion\s*=\s*Convert\.ToBase64String\(latest\.RowVersion/);
  assert.match(editModel, /Reload the latest version before saving|Reload the page and try again/);
});

test('activity form shares the visit form look and saves on Enter', () => {
  const edit = read('Pages/Activities/Edit.cshtml');
  const editModel = read('Pages/Activities/Edit.cshtml.cs');
  assert.match(edit, /visits-editor\.css/);
  assert.match(edit, /class="visit-editor-split/);
  assert.doesNotMatch(edit, /card-header/);
  // The first submit button in the page is the one Enter presses.
  assert.ok(edit.indexOf('value="save"') < edit.indexOf('value="save-add-another"'));
  assert.match(editModel, /ActivityPhotoAssetLookup\.LoadAsync/);
});

test('activities list has one name, labelled buttons and a card that opens as a whole', () => {
  const index = read('Pages/Activities/Index.cshtml');
  const card = read('Pages/Activities/_ActivityCard.cshtml');
  const css = read('wwwroot/css/activities/index.css');
  assert.match(index, /<h1>Activities<\/h1>/);
  assert.doesNotMatch(index + card, /Institutional Activities|PROJECT OFFICE|No supporting records/);
  assert.match(card, />Open<\/a>/);
  assert.match(card, /<i class="bi bi-pencil" aria-hidden="true"><\/i> Edit/);
  // The title link covers the card; the buttons stay above it.
  assert.match(css, /\.activity-card__title a::after\s*\{[^}]*inset: 0/);
  assert.match(css, /\.activity-card__actions \{\s*position: relative;\s*z-index: 2;/);
  // The phone rule that hid the word "Open" and left an empty box is gone.
  assert.doesNotMatch(css, /color: transparent/);
});

test('activities list is in the shape of the Visits register', () => {
  const index = read('Pages/Activities/Index.cshtml');
  const card = read('Pages/Activities/_ActivityCard.cshtml');
  const css = read('wwwroot/css/activities/index.css');
  const script = read('wwwroot/js/pages/activities-index.js');
  assert.doesNotMatch(index + card, /supporting records/i);
  // The same width, header, filter row, chips, result line and pager as Visits.
  assert.match(index, /visits-register\.css/);
  for (const page of [index, read('Areas/ProjectOfficeReports/Pages/Visits/Index.cshtml')]) {
    assert.match(page, /ViewData\["UseFullWidth"\] = true;/);
    assert.match(page, /<header class="pm-top">/);
  }
  assert.match(index, /class="pm-top-page visit-register activities-page"/);
  assert.match(index, /class="visit-filter visit-filter--activities"/);
  assert.match(index, /class="visit-pagination"/);
  // Every filter is on show with its own label and one Apply; nothing hides in a panel or pins.
  for (const label of ['Search', 'Activity type', 'From', 'To', 'Photos and files']) {
    assert.match(index, new RegExp(`<label asp-for="\\w+">${label}</label>`));
  }
  assert.doesNotMatch(index + css + script, /more-filters|activities-workbench/);
  assert.doesNotMatch(css, /--pm-header-height/);
  // Each filter that is set shows as a chip that removes only itself.
  for (const key of ['ActivityTypeId', 'FromDate', 'ToDate', 'MediaFilter', 'UpToNow', 'Search']) {
    assert.match(index, new RegExp(`asp-all-route-data='Without\\("${key}"\\)'`));
  }
  // Two empty states: nothing matches, and nothing recorded yet.
  assert.match(index, /No activities match these filters/);
  assert.match(index, /No activities recorded yet/);
  assert.match(index, /Add the first activity/);
  // The table view on a phone shows the cards.
  assert.match(index, /activities-table-card activities-only-wide/);
  assert.match(index, /activities-timeline activities-only-phone/);
  assert.match(css, /@media \(max-width: 767\.98px\) \{[\s\S]*\.activities-only-wide \{\s*display: none;/);
  // Previews on a card are pictures, not links to the file.
  assert.doesNotMatch(card, /DownloadUrl/);
});

test('activities cards read at 12px or more, carry one type tag and one stop per activity', () => {
  const index = read('Pages/Activities/Index.cshtml');
  const card = read('Pages/Activities/_ActivityCard.cshtml');
  const css = read('wwwroot/css/activities/index.css').split('/* BEGIN GENERATED')[0];
  const register = read('wwwroot/css/project-office-reports/visits-register.css');
  // Nothing on the list is set smaller than 12px (0.75rem).
  const small = [...css.matchAll(/font-size:\s*(0?\.\d+)rem/g)].map((m) => Number(m[1])).filter((size) => size < 0.75);
  assert.deepEqual(small, []);
  // The type tag is the activity page's, on one line.
  assert.match(css, /\.activity-card__type,\s*\.activities-type-badge \{[^}]*background: var\(--pm-primary-soft\);[^}]*white-space: nowrap;/);
  // A type name may be 120 characters: the tag is cut with an ellipsis, not left to push the card wide.
  assert.match(css, /\.activity-card__type,\s*\.activities-type-badge \{[^}]*max-width: 100%;[^}]*text-overflow: ellipsis;/);
  // Open repeats the title link, so it is not a second stop for the keyboard or a screen reader.
  for (const source of [card, index]) {
    assert.match(source, /tabindex="-1" aria-hidden="true">Open<\/a>/);
  }
  // The current page number is readable in Dark as well as Light.
  assert.match(register, /\.visit-pagination__page\.is-current \{[^}]*color: var\(--pm-card\);/);
  // Phones: 44px controls on the list and the forms.
  assert.match(register, /\.visit-register \.btn,[\s\S]*?min-height: 2\.75rem;/);
  assert.match(read('wwwroot/css/project-office-reports/visits-editor.css'), /\.visit-editor-page \.btn,[\s\S]*?min-height: 2\.75rem;/);
});

test('activity form and page share one file chooser, show a busy state and return to the activity', () => {
  const edit = read('Pages/Activities/Edit.cshtml');
  const editCs = read('Pages/Activities/Edit.cshtml.cs');
  const details = read('Pages/Activities/Details.cshtml');
  const picker = read('Pages/Activities/_ActivityFilePicker.cshtml');
  const script = read('wwwroot/js/pages/activity-details.js');
  const visitNew = read('Areas/ProjectOfficeReports/Pages/Visits/New.cshtml');
  assert.match(edit, /<partial name="_ActivityFilePicker"/);
  assert.match(details, /<partial name="_ActivityFilePicker"/);
  // One Tab stop: the hidden input is out of the Tab order.
  assert.match(picker, /tabindex="-1"/);
  assert.match(edit, /data-activity-busy-form/);
  assert.match(details, /data-activity-busy-form/);
  assert.match(script, /if \(event\.defaultPrevented\) return;/);
  // A save returns to the activity, and so does a delete request made from it.
  assert.match(editCs, /return RedirectToPage\("\.\/Details", new \{ id = activity\.Id \}\);/);
  assert.match(details, /asp-route-fromActivity="true"/);
  assert.match(editCs, /Photos and files/);
  assert.doesNotMatch(editCs, /Media \/ Documents/);
  // Record a visit: Enter records the visit, as on the activity form.
  assert.ok(visitNew.indexOf('value="save"') < visitNew.indexOf('value="save-add-another"'));
  assert.match(visitNew, /visit-editor__submit--main-first/);
});
