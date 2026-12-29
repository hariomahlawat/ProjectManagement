const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const { JSDOM } = require('jsdom');

function load(document) {
  let source = fs.readFileSync('wwwroot/js/notebook/notebook-masonry-grid.js', 'utf8');
  source = source
    .replace(/export function calculateMasonrySpan/, 'function calculateMasonrySpan')
    .replace(/export function layoutMasonryBoard/, 'function layoutMasonryBoard')
    .replace(/export function initNotebookMasonryGrid/, 'function initNotebookMasonryGrid')
    .replace(/export const notebookMasonryTestHelpers =/, 'const notebookMasonryTestHelpers =');
  source += '\nmodule.exports = { calculateMasonrySpan, layoutMasonryBoard, notebookMasonryTestHelpers };';
  const context = {
    module: { exports: {} }, exports: {}, document, window: document.defaultView,
    MutationObserver: document.defaultView.MutationObserver,
    HTMLImageElement: document.defaultView.HTMLImageElement,
    getComputedStyle: document.defaultView.getComputedStyle
  };
  vm.createContext(context);
  vm.runInContext(source, context);
  return context.module.exports;
}

test('masonry span is calculated from intrinsic height and grid metrics', () => {
  const dom = new JSDOM('<div></div>');
  const { calculateMasonrySpan } = load(dom.window.document);
  assert.equal(calculateMasonrySpan(88, 8, 12), 5);
  assert.equal(calculateMasonrySpan(1, 8, 12), 1);
});

test('masonry layout applies row spans while preserving DOM order', () => {
  const dom = new JSDOM('<div class="notebook-shell" data-board-view="grid"><div id="b" data-notebook-board data-layout="masonry"><article data-note-id="a"></article><article data-note-id="b"></article></div></div>');
  const document = dom.window.document;
  const board = document.querySelector('#b');
  Object.defineProperty(dom.window, 'getComputedStyle', { value: () => ({ gridAutoRows: '8px', rowGap: '12px' }) });
  global.getComputedStyle = dom.window.getComputedStyle;
  document.querySelector('[data-note-id="a"]').getBoundingClientRect = () => ({ height: 88 });
  document.querySelector('[data-note-id="b"]').getBoundingClientRect = () => ({ height: 128 });
  const { layoutMasonryBoard } = load(document);
  layoutMasonryBoard(board, document.querySelector('.notebook-shell'));
  assert.equal(document.querySelector('[data-note-id="a"]').style.gridRowEnd, 'span 5');
  assert.equal(document.querySelector('[data-note-id="b"]').style.gridRowEnd, 'span 7');
  assert.deepEqual([...board.children].map((x) => x.dataset.noteId), ['a', 'b']);
});

test('the space between cards is exact and a single column is left to the page', () => {
  const dom = new JSDOM('<div class="notebook-shell" data-board-view="grid"><div id="b" data-notebook-board data-layout="masonry"><article data-note-id="a"></article></div></div>');
  const document = dom.window.document;
  const card = document.querySelector('[data-note-id]');
  card.getBoundingClientRect = () => ({ height: 101 });
  let style = { gridAutoRows: '4px', rowGap: '0px', columnGap: '14px' };
  Object.defineProperty(dom.window, 'getComputedStyle', { value: () => style });
  const { layoutMasonryBoard } = load(document);
  const run = () => layoutMasonryBoard(document.querySelector('#b'), document.querySelector('.notebook-shell'));

  run();
  assert.equal(card.style.gridRowEnd, 'span 29'); // 29 rows of 4 = 102 for the card + 14 below it
  assert.equal(card.style.minHeight, '102px');

  style = { gridAutoRows: 'auto', rowGap: '14px', columnGap: '14px' };
  run();
  assert.equal(card.getAttribute('style') || '', '');
});

test('the board keeps its height while its cards are measured', () => {
  const dom = new JSDOM('<div class="notebook-shell" data-board-view="grid"><div id="b" data-notebook-board data-layout="masonry"><article data-note-id="a"></article></div></div>');
  const document = dom.window.document;
  const board = document.querySelector('#b');
  board.getBoundingClientRect = () => ({ height: 2400 });
  let heldAt = '';
  document.querySelector('[data-note-id]').getBoundingClientRect = () => { heldAt = board.style.minHeight; return { height: 101 }; };
  Object.defineProperty(dom.window, 'getComputedStyle', { value: () => ({ gridAutoRows: '4px', rowGap: '0px', columnGap: '14px' }) });

  load(document).layoutMasonryBoard(board, document.querySelector('.notebook-shell'));

  assert.equal(heldAt, '2400px');
  assert.equal(board.style.minHeight, '');
});

test('list mode clears masonry spans', () => {
  const dom = new JSDOM('<div class="notebook-shell" data-board-view="list"><div id="b" data-notebook-board data-layout="masonry"><article data-note-id="a" style="grid-row-end:span 5"></article></div></div>');
  const document = dom.window.document;
  const { layoutMasonryBoard } = load(document);
  layoutMasonryBoard(document.querySelector('#b'), document.querySelector('.notebook-shell'));
  assert.equal(document.querySelector('[data-note-id="a"]').style.gridRowEnd, '');
});


test('normal grid layout clears spans and relies on natural row height', () => {
  const dom = new JSDOM('<div class="notebook-shell" data-board-view="grid"><div id="b" data-notebook-board data-layout="grid"><article data-note-id="a" style="grid-row-end:span 5"></article></div></div>');
  const document = dom.window.document;
  const { layoutMasonryBoard } = load(document);
  const board = document.querySelector('#b');
  layoutMasonryBoard(board, document.querySelector('.notebook-shell'));
  assert.equal(document.querySelector('[data-note-id="a"]').style.gridRowEnd, '');
  assert.equal(board.classList.contains('is-masonry-ready'), false);
});

test('system home card participates in masonry measurement exactly like a normal note', () => {
  const dom = new JSDOM('<div class="notebook-shell" data-board-view="grid"><div id="b" data-notebook-board data-layout="masonry"><article data-notebook-system-home-card="conference-directions"></article><article data-note-id="a"></article></div></div>');
  const document = dom.window.document;
  const board = document.querySelector('#b');
  Object.defineProperty(dom.window, 'getComputedStyle', { value: () => ({ gridAutoRows: '8px', rowGap: '12px' }) });
  global.getComputedStyle = dom.window.getComputedStyle;
  document.querySelector('[data-notebook-system-home-card]').getBoundingClientRect = () => ({ height: 328 });
  document.querySelector('[data-note-id="a"]').getBoundingClientRect = () => ({ height: 88 });

  const { layoutMasonryBoard, notebookMasonryTestHelpers } = load(document);
  layoutMasonryBoard(board, document.querySelector('.notebook-shell'));

  assert.equal(notebookMasonryTestHelpers.directItems(board).length, 2);
  assert.equal(document.querySelector('[data-notebook-system-home-card]').style.gridRowEnd, 'span 17');
  assert.equal(document.querySelector('[data-note-id="a"]').style.gridRowEnd, 'span 5');
});

test('list mode clears an existing masonry span from the system home card', () => {
  const dom = new JSDOM('<div class="notebook-shell" data-board-view="list"><div id="b" data-notebook-board data-layout="masonry"><article data-notebook-system-home-card="conference-directions" style="grid-row-end:span 17"></article></div></div>');
  const document = dom.window.document;
  const { layoutMasonryBoard } = load(document);

  layoutMasonryBoard(document.querySelector('#b'), document.querySelector('.notebook-shell'));

  assert.equal(document.querySelector('[data-notebook-system-home-card]').style.gridRowEnd, '');
});

