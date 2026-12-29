// SECTION: DOM-order-safe adaptive masonry for Notebook cards
const BOARD_SELECTOR = '[data-notebook-board]';
const ITEM_SELECTOR = [
  ':scope > [data-note-id]',
  ':scope > [data-notebook-system-home-card]',
  ':scope > .notebook-card-placeholder'
].join(', ');
const DEFAULT_ROW_HEIGHT = 8;
const DEFAULT_GAP = 12;

function directItems(board) {
  return [...board.querySelectorAll(ITEM_SELECTOR)];
}

function numericStyle(value, fallback) {
  const parsed = Number.parseFloat(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

// "space" is what must stay free below a card before the next one starts.
export function calculateMasonrySpan(height, rowHeight = DEFAULT_ROW_HEIGHT, gap = DEFAULT_GAP, space = gap) {
  if (!Number.isFinite(height) || height <= 0) return 1;
  return Math.max(1, Math.ceil((height + Math.max(gap, space)) / (rowHeight + gap)));
}

function clearMasonry(items) {
  items.forEach((item) => {
    item.style.removeProperty('grid-row-end');
    item.style.removeProperty('min-height');
  });
}

export function layoutMasonryBoard(board, shell = board?.closest?.('.notebook-shell')) {
  if (!board) return;
  const isGrid = shell?.dataset?.boardView !== 'list';
  const useMasonry = isGrid && board.dataset.layout === 'masonry';
  const items = directItems(board);

  if (!useMasonry) {
    clearMasonry(items);
    board.classList.remove('is-masonry-ready');
    return;
  }

  board.classList.add('is-masonry-ready');
  const style = getComputedStyle(board);
  // The board keeps its height meanwhile: a page that gets short for a moment scrolls to the top.
  board.style.minHeight = `${board.getBoundingClientRect().height}px`;
  layoutMeasuredItems(items, style);
  board.style.removeProperty('min-height');
}

function layoutMeasuredItems(items, style) {
  // Old values off, then measure everything, then write: one layout for the board, not one per card.
  clearMasonry(items);
  if (style.gridAutoRows === 'auto') return; // one column on a phone
  const rowHeight = numericStyle(style.gridAutoRows, DEFAULT_ROW_HEIGHT);
  const rowGap = numericStyle(style.rowGap, DEFAULT_GAP);
  const space = Math.max(rowGap, numericStyle(style.columnGap, rowGap));
  const heights = items.map((item) => item.getBoundingClientRect().height);

  items.forEach((item, index) => {
    const span = calculateMasonrySpan(heights[index], rowHeight, rowGap, space);
    item.style.gridRowEnd = `span ${span}`;
    // A card grows by the few pixels to its last row, so the space between cards is always the same.
    if (heights[index] > 0) item.style.minHeight = `${span * (rowHeight + rowGap) - space}px`;
  });
}

export function initNotebookMasonryGrid(shell, options = {}) {
  if (!shell) return null;
  const windowRef = options.windowRef || window;
  const boards = () => [...shell.querySelectorAll(BOARD_SELECTOR)];
  let frame = 0;
  let cardObserver = null;

  const run = () => {
    frame = 0;
    boards().forEach((board) => layoutMasonryBoard(board, shell));
  };

  const schedule = () => {
    if (frame) return;
    frame = windowRef.requestAnimationFrame(run);
  };

  const observeCards = () => {
    if (!cardObserver || shell.dataset.boardView === 'list') return;
    cardObserver.disconnect();
    boards().forEach((board) => directItems(board).forEach((item) => {
      cardObserver.observe(item);
      // A card holds its height once laid out, so only its content shows that it got shorter.
      [...item.children].forEach((child) => cardObserver.observe(child));
    }));
  };

  if ('ResizeObserver' in windowRef) {
    cardObserver = new windowRef.ResizeObserver(schedule);
  }

  const boardObserver = new MutationObserver(() => {
    observeCards();
    schedule();
  });
  boards().forEach((board) => boardObserver.observe(board, { childList: true, subtree: true }));

  const onImageLoad = (event) => {
    if (event.target instanceof HTMLImageElement && event.target.closest(BOARD_SELECTOR)) schedule();
  };
  const onBoardView = () => {
    observeCards();
    schedule();
  };
  const onExplicitRefresh = () => schedule();

  shell.addEventListener('load', onImageLoad, true);
  shell.addEventListener('notebook:masonry-refresh', onExplicitRefresh);
  document.addEventListener('notebook:board-view-changed', onBoardView);
  windowRef.addEventListener('resize', schedule, { passive: true });

  observeCards();
  schedule();

  return {
    refresh: schedule,
    destroy() {
      if (frame) windowRef.cancelAnimationFrame(frame);
      cardObserver?.disconnect();
      boardObserver.disconnect();
      shell.removeEventListener('load', onImageLoad, true);
      shell.removeEventListener('notebook:masonry-refresh', onExplicitRefresh);
      document.removeEventListener('notebook:board-view-changed', onBoardView);
      windowRef.removeEventListener('resize', schedule);
    }
  };
}

export const notebookMasonryTestHelpers = { directItems, numericStyle };
