// Runs before the page is drawn: a reader who keeps the filter column open (wide screens) gets
// the results beside it from the start, instead of seeing them jump when search.js runs.
(function () {
  try {
    if (window.localStorage.getItem('prism.search.filters') === 'open') {
      document.documentElement.classList.add('pm-gs-filters-open');
    }
  } catch (error) {
    // No storage: the column starts closed.
  }
})();
