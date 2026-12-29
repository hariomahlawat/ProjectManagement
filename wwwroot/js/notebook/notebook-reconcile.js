import { NotebookApiError } from './notebook-api.js';
import { NotebookCardHtmlError } from './notebook-errors.js';

// SECTION: Notebook mutation response validation
export function requireMutationItem(response, message = 'The notebook response did not contain an updated item.') {
  if (!response?.item) {
    throw new NotebookApiError(message, { code: 'notebook_invalid_mutation_response' });
  }
  return response.item;
}

// SECTION: Local stale-card concurrency repair
export function updateCardConcurrencyState(card, item) {
  if (!card || !item) return;
  card.dataset.version = item.version;
  card.dataset.isPinned = String(item.isPinned).toLowerCase();
  card.dataset.status = item.status;
}

// SECTION: Reconciliation diagnostics
function logReconciliationFailure(item, stage, error) {
  console.error('Notebook card reconciliation failed', { itemId: item?.id, stage, error });
}

// SECTION: Shared post-mutation board reconciliation
export async function reconcileMutation({
  response,
  board,
  view = 'home',
  getCardHtml,
  applyCounts,
  preservePosition = true,
  prepend = false,
  showGlobalError,
  existingCard = null,
  command = 'unknown',
  renderFailureMessage = 'The note was updated, but its card could not be rendered. Reload the page.',
  reconcileFailureMessage = 'The note was updated, but the board could not refresh. Reload the page.'
}) {
  const item = requireMutationItem(response);
  applyCounts?.(response.counts);
  updateCardConcurrencyState(existingCard || board?.findCard?.(item.id), item);

  // SECTION: Server-rendered card acquisition
  let html = response.cardHtml;
  if (!html) {
    console.warn('Notebook mutation response did not contain card HTML.', { itemId: item.id, command });
    try {
      html = await getCardHtml(item.id, view);
    } catch (error) {
      logReconciliationFailure(item, 'server-card-rendering', error);
      showGlobalError?.(renderFailureMessage);
      return { item, reconciled: false, code: 'notebook_card_render_failed' };
    }
  }

  if (typeof html !== 'string' || !html.trim()) {
    const error = new NotebookCardHtmlError('Notebook card response was empty.');
    logReconciliationFailure(item, 'empty-card-response', error);
    showGlobalError?.(renderFailureMessage);
    return { item, reconciled: false, code: 'notebook_empty_card_response' };
  }

  // SECTION: Board reconciliation
  try {
    board.upsertCard(item.id, html, item.isPinned, { preservePosition, prepend });
    return { item, reconciled: true };
  } catch (error) {
    const classification = classifyReconciliationError(error);
    logReconciliationFailure(item, classification.stage, error);
    showGlobalError?.(classification.isRenderFailure ? renderFailureMessage : reconcileFailureMessage);
    updateCardConcurrencyState(existingCard || board?.findCard?.(item.id), item);
    return { item, reconciled: false, code: classification.code };
  }
}


// SECTION: Typed reconciliation error classification
export function classifyReconciliationError(error) {
  switch (error?.code) {
    case 'notebook_invalid_card_html':
      return { stage: 'invalid-card-html', code: 'notebook_invalid_card_html', isRenderFailure: true };
    case 'notebook_target_board_missing':
      return { stage: 'target-board', code: 'notebook_target_board_missing', isRenderFailure: false };
    case 'notebook_board_update_failed':
      return { stage: 'card-replacement', code: 'notebook_board_update_failed', isRenderFailure: false };
    default:
      return { stage: 'card-replacement', code: 'notebook_board_reconcile_failed', isRenderFailure: false };
  }
}

// A colleague may have changed a shared note since this card was drawn. A tick, a pin or a move to the
// Archive means the same on the newer version, so it is done there instead of failing until a reload.
// Quick clicks on one note go one after the other; each uses the version the one before it made.
const lastActionOnNote = new Map();

export function withLatestVersion(card, run, getItem) {
  const id = card.dataset.noteId;
  const work = (lastActionOnNote.get(id) ?? Promise.resolve()).then(() => runOnLatestVersion(card, run, getItem));
  const done = work.catch(() => {});
  lastActionOnNote.set(id, done);
  done.then(() => { if (lastActionOnNote.get(id) === done) lastActionOnNote.delete(id); });
  return work;
}

async function runOnLatestVersion(card, run, getItem) {
  try {
    const response = await run(card.dataset.version);
    if (response?.item?.version) card.dataset.version = response.item.version;
    return response;
  } catch (error) {
    if (error?.status !== 409) throw error;
    const latest = error.currentItem ?? await getItem(card.dataset.noteId);
    card.dataset.version = latest.version;
    return run(latest.version);
  }
}
