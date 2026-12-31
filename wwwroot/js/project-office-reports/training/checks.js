// Records to check: one box ticks everyone, and the count beside the button follows the ticks.
(() => {
  const form = document.querySelector('[data-training-checks]');
  if (!form) return;
  const all = form.querySelector('[data-check-all]');
  const people = [...form.querySelectorAll('input[name="People"]')];
  const count = form.querySelector('[data-check-count]');
  const button = form.querySelector('button[type="submit"]');

  const show = () => {
    const ticked = people.filter((box) => box.checked).length;
    all.checked = ticked === people.length;
    all.indeterminate = ticked > 0 && ticked < people.length;
    button.disabled = ticked === 0;
    count.textContent = ticked === 0 ? 'Nobody ticked' : `${ticked} of ${people.length} ticked`;
  };

  all.hidden = false;
  all.addEventListener('change', () => {
    people.forEach((box) => { box.checked = all.checked; });
    show();
  });
  people.forEach((box) => box.addEventListener('change', show));
  window.addEventListener('pageshow', show);
  show();
})();
