// SECTION: The whole Notebook menu as a sheet, for screens where the rail is a strip
function copyItem(item) {
  const copy = item.cloneNode(true);
  copy.querySelectorAll('[data-notebook-count]').forEach((node) => node.removeAttribute('data-notebook-count'));
  return copy;
}

function header(documentRef, { text, id, className, action, label, onAction }) {
  const row = documentRef.createElement('div');
  row.className = `notebook-rail-sheet__header ${className || ''}`.trim();
  const title = documentRef.createElement('h2');
  title.textContent = text;
  if (id) title.id = id;
  const button = documentRef.createElement('button');
  button.type = 'button';
  button.textContent = action;
  if (label) button.setAttribute('aria-label', label);
  button.addEventListener('click', onAction);
  row.append(title, button);
  return row;
}

export function initNotebookRailSheet(shell, { openLabelManager } = {}) {
  const rail = shell?.querySelector('.notebook-rail');
  const sheet = shell?.querySelector('[data-notebook-rail-sheet]');
  const opener = rail?.querySelector('[data-notebook-rail-more]');
  if (!rail || !sheet || !opener) return null;
  const documentRef = shell.ownerDocument;

  // Built from the rail each time it opens, so counts and labels are the ones now shown there.
  const render = () => {
    const items = [...rail.children].filter((node) => node.matches('a.notebook-rail__item') && !node.hidden).map(copyItem);
    const isStorage = (item) => /[?&]view=(archive|completed|trash)\b/i.test(item.getAttribute('href') || '');
    const labels = [...rail.querySelectorAll('.notebook-rail__item--label')].map(copyItem);
    sheet.replaceChildren(
      header(documentRef, { text: 'Notebook', id: 'notebook-rail-sheet-title', action: 'Close', onAction: () => sheet.close() }),
      ...items.filter((item) => !isStorage(item)),
      header(documentRef, {
        text: 'Labels',
        className: 'notebook-rail-sheet__header--labels',
        action: labels.length ? 'Edit' : 'Create',
        label: labels.length ? 'Edit labels' : 'Create label',
        onAction: () => { sheet.close(); openLabelManager?.(); }
      }),
      ...labels,
      documentRef.createElement('hr'),
      ...items.filter(isStorage)
    );
  };

  opener.addEventListener('click', () => { render(); sheet.showModal(); });
  sheet.addEventListener('click', (event) => { if (event.target === sheet) sheet.close(); });
  return { render };
}
