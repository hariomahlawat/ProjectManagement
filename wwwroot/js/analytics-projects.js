// =============================================================================
// Projects → Analytics: chart rendering for the five modes (Ongoing, Completed,
// CoE, Insights, ARPP). Data arrives in data-* attributes written by the Razor
// partials; the PageModel owns every business number. This file only draws.
//
// Style: everything goes through charts/pm-chart-defaults.js (one chart style,
// token colours, HTML legend chips, printed values). No colour literals here.
// =============================================================================
import {
  PM_CHART,
  applyPmChartDefaults,
  barScales,
  categoryColor,
  categorySeriesColors,
  chartTokens,
  enableBarClick,
  lifecycleColor,
  renderLegend,
  sizeChartHost,
  watchTheme
} from './charts/pm-chart-defaults.js';

// SECTION: Small helpers
function ensureNumber(value) {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : 0;
}

function readJson(element, key, fallback = []) {
  const raw = element?.dataset?.[key];
  if (!raw) return fallback;
  try {
    return JSON.parse(raw);
  } catch (error) {
    console.error(`Analytics: could not parse data-${key}.`, error);
    return fallback;
  }
}

function getCssVar(name, fallback) {
  const value = getComputedStyle(document.documentElement).getPropertyValue(name);
  return value ? value.trim() : fallback;
}

const root = () => document.getElementById('analytics-root');

// SECTION: In-page drill-down
// A chart bar opens the matching row (details[data-drill-key]) on the page instead of leaving
// it; the row's project links are the way out. Returns a click action, or null when the page
// has no row for that key (the bar is then inert).
// Opens a row and anything it is folded into (the earlier years of the Completed tab).
function openRow(row) {
  for (let fold = row; fold; fold = fold.parentElement?.closest('details')) fold.open = true;
}

const scrollBehavior = () => (window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth');

// The one way a figure, bar or sentence link shows its rows: the rows it opened last time are closed
// again (rows the reader opened stay), the first one stops just below the page header (scroll-margin
// in analytics.css) and takes the keyboard focus.
let shownRows = [];
function showRows(rows) {
  if (!rows.length) return;
  shownRows.filter((row) => !rows.includes(row)).forEach((row) => { row.open = false; });
  shownRows = [...rows.filter((row) => !row.open), ...shownRows.filter((row) => rows.includes(row) && row.open)];
  rows.forEach(openRow);
  const [first] = rows;
  first.querySelector('summary')?.focus({ preventScroll: true });
  first.scrollIntoView({ block: 'start', behavior: scrollBehavior() });
  rows.forEach((row) => row.classList.remove('is-flash'));
  void first.offsetWidth; // restart the highlight
  rows.forEach((row) => row.classList.add('is-flash'));
}

function drillAction(scope, key) {
  const row = (scope ?? document).querySelector(`[data-drill-key="${CSS.escape(key)}"]`);
  if (!row) return null;
  return () => showRows([row]);
}
// END SECTION
const chartRegistry = new Map(); // canvas id → () => Chart, so a theme switch can redraw

function mount(canvas, build) {
  if (!canvas || !window.Chart) return null;
  const existing = window.Chart.getChart(canvas);
  if (existing) existing.destroy();
  const chart = build();
  if (chart) chartRegistry.set(canvas, build);
  return chart;
}

function renderEmptyState(canvas, message) {
  const host = canvas?.parentElement;
  if (!host) return;
  canvas.hidden = true;
  if (host.querySelector('.analytics-empty')) return;
  const empty = document.createElement('p');
  empty.className = 'analytics-empty';
  empty.setAttribute('role', 'status');
  empty.textContent = message || canvas.dataset.emptyMessage || 'No data yet.';
  host.appendChild(empty);
  host.style.height = 'auto';
}
// END SECTION

// SECTION: Stage axis
// Every stage chart draws the same workflow order (from #analytics-root data-stages) and
// the same short labels, so the eye can compare charts across modes.
const stageShortLabels = {
  FS: 'FS', IPA: 'IPA', SOW: 'SoW', AON: 'AoN', BID: 'Bid', TEC: 'TEC', BM: 'BM', COB: 'COB',
  PNC: 'PNC', EAS: 'EAS', SO: 'SO', DEVP: 'Devp', ATP: 'ATP', PAYMENT: 'Pay', TOT: 'ToT',
  // Buckets that are not workflow stages.
  UNASSIGNED: 'Unassigned', NOT_KNOWN: 'Not known', COMPLETED: 'Completed'
};

function workflowStages() {
  return readJson(root(), 'stages', []).map((stage) => ({
    code: String(stage.code ?? ''),
    name: String(stage.name ?? stage.code ?? '')
  }));
}

// Known stages first in workflow order, then anything ad hoc that appears in the data.
function stageAxis(codesInData, namesByCode = new Map()) {
  const axis = workflowStages().map((stage) => ({ ...stage, short: stageShortLabels[stage.code] ?? stage.code }));
  const known = new Set(axis.map((stage) => stage.code.toUpperCase()));
  codesInData.forEach((code) => {
    const key = String(code ?? '').toUpperCase();
    if (!key || known.has(key)) return;
    known.add(key);
    const name = namesByCode.get(code) ?? code;
    axis.push({ code, name, short: stageShortLabels[key] ?? (name.length > 8 ? code : name) });
  });
  return axis;
}

function stageTooltipTitle(axis) {
  return (items) => axis[items?.[0]?.dataIndex ?? -1]?.name ?? '';
}
// END SECTION

// SECTION: Category series (DCD / CoE / Other R&D)
const categoryOrder = ['DCD Projects', 'CoE', 'Other R&D Projects'];

function orderCategories(names) {
  const present = Array.from(new Set(names.filter(Boolean)));
  const ranked = categoryOrder.filter((name) => present.includes(name));
  const rest = present.filter((name) => !ranked.includes(name)).sort((a, b) => a.localeCompare(b));
  return [...ranked, ...rest];
}

function paintCategoryDots(scope) {
  const tokens = chartTokens();
  (scope ?? document).querySelectorAll('[data-category-dot]').forEach((dot) => {
    dot.style.setProperty('--pm-dot', categoryColor(dot.dataset.categoryDot, tokens));
  });
}

// END SECTION

// SECTION: Steps above a stage chart (Ongoing phases, CoE and ARPP progress, Completed periods)
// The steps and their stages come from the server (AnalyticsSteps.cs) through data-phases and the
// buttons above the chart. On the page the buttons stand over their stages; a downloaded picture has
// no buttons, so there the same steps are drawn as brackets under the axis.
const PHASE_BRACKET_HEIGHT = 42;

// A step's figure for the series that are switched on. Bars outside the step's own stages (AlsoOpens) count
// whole for "Unassigned"; of the Not known bar only some projects belong to a step, counted by category.
function visibleStepCount(step, hidden, indexOf) {
  const codes = [...(step.stageCodes ?? []), ...(step.alsoOpens === 'UNASSIGNED' ? ['UNASSIGNED'] : [])];
  const indexes = codes.map((code) => indexOf.get(String(code).trim().toUpperCase())).filter((index) => index !== undefined);
  return hidden.reduce((count, dataset) => count
    - indexes.reduce((sum, index) => sum + (Number(dataset.data[index]) || 0), 0)
    - (Number(step.alsoCounts?.[dataset.label]) || 0), Number(step.count) || 0);
}

const hiddenSeries = (chart) => chart.data.datasets.filter((_, index) => !chart.isDatasetVisible(index));

function phaseBracketsPlugin(axis, phases) {
  const indexOf = new Map(axis.map((stage, index) => [stage.code.toUpperCase(), index]));
  return {
    id: 'pmPhaseBrackets',
    afterDraw(chart, _args, options) {
      const x = chart.scales?.x;
      if (!options?.display || !x || !phases.length || axis.length === 0) return;
      const scale = Number(options?.scale) || 1;
      const t = chartTokens();
      const ctx = chart.ctx;
      const slot = axis.length > 1 ? (x.getPixelForValue(1) - x.getPixelForValue(0)) / 2 : (x.right - x.left) / 2;
      const top = x.bottom + 6 * scale;
      ctx.save();
      ctx.lineWidth = 1.5 * scale;
      ctx.strokeStyle = t.grid;
      ctx.fillStyle = t.text;
      ctx.font = `600 ${Math.round(11 * scale)}px ${t.font}`;
      ctx.textAlign = 'center';
      ctx.textBaseline = 'top';
      // A label wider than its bracket (Development spans one stage; any phase on a phone) drops to a
      // second row, and two overflowing neighbours alternate rows so they never overlap.
      let previousOverflowRow = 2;
      const hidden = hiddenSeries(chart);
      phases.forEach((phase) => {
        const indexes = (phase.stageCodes ?? []).map((code) => indexOf.get(String(code).toUpperCase())).filter((i) => i !== undefined);
        if (!indexes.length) return;
        const x0 = x.getPixelForValue(Math.min(...indexes)) - slot + 4 * scale;
        const x1 = x.getPixelForValue(Math.max(...indexes)) + slot - 4 * scale;
        ctx.beginPath();
        ctx.moveTo(x0, top);
        ctx.lineTo(x0, top + 5 * scale);
        ctx.lineTo(x1, top + 5 * scale);
        ctx.lineTo(x1, top);
        ctx.stroke();
        const name = `${phase.name ?? ''} · ${visibleStepCount(phase, hidden, indexOf)}`;
        const fits = ctx.measureText(name).width <= x1 - x0;
        const row = fits ? 1 : (previousOverflowRow === 2 ? 1 : 2);
        if (!fits) previousOverflowRow = row;
        // Keep the label inside the canvas when its bracket sits at an edge.
        const half = ctx.measureText(name).width / 2 + 2 * scale;
        const cx = Math.min(Math.max((x0 + x1) / 2, half), chart.width - half);
        ctx.fillText(name, cx, top + (9 + (row - 1) * 13) * scale);
      });
      ctx.restore();
    }
  };
}

// Stands each step over its stages. It follows the chart's own layout, so it is right at any width;
// when the bars are too close for the names, the steps fall back to a plain row.
const STEP_MIN_SLOT = 74;
// The CoE steps carry only a short name and span, so they fit over narrower bars.
const COE_STEP_MIN_SLOT = 50;
// The periods over the completed years are wider than their names; only the current year stands on one bar.
const YEAR_STEP_MIN_SLOT = 30;

function stepsPlugin(panel, axis, minSlot = STEP_MIN_SLOT) {
  const band = panel.querySelector('[data-chart-steps]');
  const indexOf = new Map(axis.map((stage, index) => [stage.code.toUpperCase(), index]));
  return {
    id: 'pmSteps',
    // With a series switched off by its key, a figure counts the bars that are left. Its small line
    // (days waiting, order value, a year) is for all projects, so it steps back meanwhile.
    beforeLayout(chart) {
      if (!band || !panel.contains(chart.canvas)) return;
      const hidden = hiddenSeries(chart);
      band.classList.toggle('is-filtered', hidden.length > 0);
      band.querySelectorAll('[data-step-stages]').forEach((step) => {
        const figure = step.querySelector('strong');
        figure.dataset.all ??= figure.textContent;
        figure.textContent = String(visibleStepCount({
          count: figure.dataset.all,
          stageCodes: step.dataset.stepStages.split(','),
          alsoOpens: step.dataset.stepAlso,
          alsoCounts: step.dataset.stepAlsoCounts ? JSON.parse(step.dataset.stepAlsoCounts) : null
        }, hidden, indexOf));
      });
    },
    afterLayout(chart) {
      const x = chart.scales?.x;
      // The PNG export draws a copy of the chart on its own canvas: leave the page alone.
      if (!band || !x || !panel.contains(chart.canvas)) return;
      const slot = (x.right - x.left) / Math.max(1, axis.length);
      const fits = slot >= minSlot;
      band.classList.toggle('is-aligned', fits);
      band.classList.toggle('is-tight', fits && ((minSlot === COE_STEP_MIN_SLOT && slot < 62) || (minSlot === STEP_MIN_SLOT && slot < 88)));
      if (!fits) return;
      const shift = chart.canvas.getBoundingClientRect().left - band.getBoundingClientRect().left;
      band.querySelectorAll('[data-step-stages]').forEach((step) => {
        const indexes = step.dataset.stepStages.split(',').map((code) => indexOf.get(code.toUpperCase())).filter((i) => i !== undefined);
        if (!indexes.length) return;
        const first = Math.min(...indexes);
        const last = Math.max(...indexes);
        step.style.setProperty('--step-left', `${shift + x.left + first * slot + 3}px`);
        step.style.setProperty('--step-width', `${(last - first + 1) * slot - 6}px`);
        step.classList.toggle('is-narrow', first === last);
      });
    }
  };
}

// A step opens every row of its stages in the board and scrolls to the first.
function enableSteps(panel, prefix = 'stage') {
  panel.querySelectorAll('[data-step-stages]').forEach((step) => {
    const rows = [...step.dataset.stepStages.split(','), step.dataset.stepAlso ?? '']
      .map((code) => panel.querySelector(`[data-drill-key="${CSS.escape(`${prefix}:${code.trim()}`)}"]`))
      .filter(Boolean);
    step.addEventListener('click', () => showRows(rows));
  });
}
// END SECTION

// SECTION: Ongoing mode
function initOngoing(panel) {
  initOngoingStageFilterPopover(panel);
  paintCategoryDots(panel);
  enableSteps(panel);

  const canvas = panel.querySelector('#ongoing-by-stage-chart');
  const points = readJson(canvas, 'series', []);
  const phases = readJson(canvas, 'phases', []);
  if (!canvas) return;
  if (!points.length) {
    renderEmptyState(canvas);
    return;
  }

  const stageNames = new Map(points.map((p) => [p.stageCode, p.stageName]));
  const axis = stageAxis(points.map((p) => p.stageCode), stageNames);
  const categories = orderCategories(points.map((p) => p.categoryName ?? 'Unassigned'));

  sizeChartHost(canvas.parentElement, { min: 300, max: 340 });
  mount(canvas, () => {
    const tokens = chartTokens();
    const datasets = categories.map((category) => ({
      label: category,
      data: axis.map((stage) => points
        .filter((p) => p.stageCode === stage.code && (p.categoryName ?? 'Unassigned') === category)
        .reduce((sum, p) => sum + ensureNumber(p.count), 0)),
      backgroundColor: categoryColor(category, tokens),
      stack: 'category'
    }));
    const chart = new window.Chart(canvas, {
      type: 'bar',
      data: { labels: axis.map((stage) => stage.short), datasets },
      options: {
        interaction: { mode: 'index', intersect: true },
        scales: barScales({ stacked: true }),
        plugins: {
          pmPhaseBrackets: { display: false },
          tooltip: {
            callbacks: {
              title: stageTooltipTitle(axis),
              label: (item) => `${item.dataset.label}: ${item.formattedValue}`,
              footer: (items) => `Total: ${items.reduce((sum, item) => sum + ensureNumber(item.parsed.y), 0)}`
            }
          }
        }
      },
      plugins: [phaseBracketsPlugin(axis, phases), stepsPlugin(panel, axis)]
    });
    renderLegend(panel.querySelector('[data-legend="ongoing-by-stage-chart"]'), chart, datasets.map((dataset, index) => ({
      label: dataset.label,
      color: dataset.backgroundColor,
      value: dataset.data.reduce((sum, value) => sum + value, 0),
      datasetIndex: index
    })));
    enableBarClick(chart, (index) => drillAction(panel, `stage:${axis[index]?.code ?? ''}`));
    return chart;
  });
}

function initOngoingStageFilterPopover(panel) {
  const form = panel.querySelector('[data-stage-filter-form]');
  if (!form) return;
  const trigger = form.querySelector('[data-stage-filter-trigger]');
  const popover = form.querySelector('[data-stage-filter-popover]');
  const summary = form.querySelector('[data-stage-filter-summary]');
  const options = Array.from(form.querySelectorAll('[data-stage-filter-option]'));
  if (!trigger || !popover || !summary || !options.length) return;

  const labelOf = (option) => form.querySelector(`label[for="${option.id}"]`)?.textContent?.trim() ?? '';
  const setOpen = (open) => {
    trigger.setAttribute('aria-expanded', open ? 'true' : 'false');
    popover.hidden = !open;
  };
  const selected = () => options.filter((option) => option.checked);
  const updateSummary = () => {
    const count = selected().length;
    summary.textContent = count === 0 || count === options.length
      ? 'All'
      : count === 1 ? labelOf(selected()[0]) : `${count} selected`;
  };

  trigger.addEventListener('click', () => setOpen(popover.hidden));
  form.querySelector('[data-stage-filter-select-all]')?.addEventListener('click', () => {
    options.forEach((option) => { option.checked = true; });
    updateSummary();
  });
  form.querySelector('[data-stage-filter-clear]')?.addEventListener('click', () => {
    options.forEach((option) => { option.checked = false; });
    updateSummary();
  });
  options.forEach((option) => option.addEventListener('change', updateSummary));
  form.addEventListener('submit', () => {
    if (!selected().length) options.forEach((option) => { option.checked = true; });
    setOpen(false);
  });
  document.addEventListener('click', (event) => {
    if (event.target instanceof Element && !form.contains(event.target)) setOpen(false);
  });
  document.addEventListener('keydown', (event) => {
    if (event.key === 'Escape' && !popover.hidden) {
      setOpen(false);
      trigger.focus();
    }
  });
  setOpen(false);
  updateSummary();
  // As in enableAutoSubmit: after Back, the ticks must match the chart that is shown.
  window.addEventListener('pageshow', () => {
    form.reset();
    updateSummary();
  });
}
// END SECTION

// SECTION: Completed per year, five-year average view
// The bands come from the server (CompletedYearBandVm): the current year on its own, then five-year
// bands counting back from it. Each band bar is the band's average a year, stacked by parent
// category; the current-year bar is hatched and reads "so far"; a dashed line marks the latest full
// band's average, so the current year can be read against it.
const COMPLETED_VIEW_KEY = 'pm.analytics.completedView';

function formatAverage(value) {
  const rounded = Math.round(ensureNumber(value) * 10) / 10;
  return Number.isInteger(rounded) ? String(rounded) : rounded.toFixed(1);
}

function bandMarksPlugin() {
  return {
    id: 'pmBandMarks',
    afterDatasetsDraw(chart, _args, options) {
      const s = Number(options?.scale) || 1;
      const t = chartTokens();
      const { ctx, chartArea } = chart;
      const currentIndex = Number.isInteger(options?.currentIndex) ? options.currentIndex : -1;

      // Hatch the current-year bar: a partial year, not a finished one.
      if (currentIndex >= 0) {
        ctx.save();
        ctx.strokeStyle = t.card;
        ctx.globalAlpha = 0.6;
        ctx.lineWidth = 2 * s;
        chart.getSortedVisibleDatasetMetas().forEach((meta) => {
          const bar = meta.data[currentIndex];
          if (!bar) return;
          const { x, y, base, width } = bar.getProps(['x', 'y', 'base', 'width'], true);
          const top = Math.min(y, base);
          const height = Math.abs(base - y);
          if (height < 1) return;
          ctx.save();
          ctx.beginPath();
          ctx.rect(x - width / 2, top, width, height);
          ctx.clip();
          const step = 7 * s;
          ctx.beginPath();
          for (let offset = -height; offset < width + height; offset += step) {
            ctx.moveTo(x - width / 2 + offset, top + height);
            ctx.lineTo(x - width / 2 + offset + height, top);
          }
          ctx.stroke();
          ctx.restore();
        });
        ctx.restore();
      }

      // The latest full band's average as a dashed line across the chart.
      const reference = options?.reference;
      const yScale = chart.scales?.y;
      if (!reference || !yScale || !(ensureNumber(reference.value) > 0)) return;
      const y = Math.round(yScale.getPixelForValue(ensureNumber(reference.value))) + 0.5;
      ctx.save();
      ctx.strokeStyle = t.textStrong;
      ctx.globalAlpha = 0.7;
      ctx.lineWidth = 1.5 * s;
      ctx.setLineDash([6 * s, 4 * s]);
      ctx.beginPath();
      ctx.moveTo(chartArea.left, y);
      ctx.lineTo(chartArea.right, y);
      ctx.stroke();
      ctx.setLineDash([]);
      ctx.globalAlpha = 1;
      ctx.font = `700 ${12 * s}px ${t.font}`;
      ctx.textAlign = 'left';
      ctx.textBaseline = 'bottom';
      const text = String(reference.label ?? '');
      const width = ctx.measureText(text).width;
      const lx = chartArea.left + 6 * s;
      ctx.fillStyle = t.card;
      ctx.fillRect(lx - 4 * s, y - 18 * s, width + 8 * s, 16 * s);
      ctx.fillStyle = t.textStrong;
      ctx.fillText(text, lx, y - 4 * s);
      ctx.restore();
    }
  };
}

function drawCompletedBands(panel, canvas, legend, bands) {
  return mount(canvas, () => {
    const tokens = chartTokens();
    const categories = orderCategories(bands.flatMap((band) => (band.categories ?? []).map((c) => c.parentCategoryName ?? 'Unassigned')));
    const currentIndex = bands.findIndex((band) => band.isCurrentYear);
    const latestFull = bands.filter((band) => !band.isCurrentYear).at(-1) ?? null;
    const categoryOf = (band, category) => (band.categories ?? []).find((c) => (c.parentCategoryName ?? 'Unassigned') === category);
    const datasets = categories.map((category) => ({
      label: category,
      data: bands.map((band) => ensureNumber(categoryOf(band, category)?.perYear)),
      counts: bands.map((band) => ensureNumber(categoryOf(band, category)?.categoryCount)),
      backgroundColor: categories.length === 1 ? tokens.primary : categoryColor(category, tokens),
      stack: 'band'
    }));
    const projects = (count) => `${count} project${count === 1 ? '' : 's'}`;
    const chart = new window.Chart(canvas, {
      type: 'bar',
      data: {
        // Two-line axis labels: the band, then what it holds.
        labels: bands.map((band) => [band.shortLabel, band.isCurrentYear ? 'so far' : projects(ensureNumber(band.count))]),
        datasets
      },
      options: {
        interaction: { mode: 'index', intersect: true },
        scales: barScales({ stacked: true }),
        plugins: {
          pmValueLabels: {
            format: formatAverage,
            formatTotal: (total, index) => (index === currentIndex ? `${formatAverage(total)} so far` : formatAverage(total))
          },
          pmBandMarks: {
            currentIndex,
            reference: latestFull && latestFull.count > 0
              ? { value: latestFull.perYear, label: `${latestFull.label} average · ${formatAverage(latestFull.perYear)} a year` }
              : null
          },
          tooltip: {
            callbacks: {
              title: (items) => {
                const band = bands[items?.[0]?.dataIndex ?? -1];
                if (!band) return '';
                return band.isCurrentYear ? `Completed in ${band.label} so far` : `Completed in ${band.label}`;
              },
              label: (item) => {
                const band = bands[item.dataIndex];
                const count = item.dataset.counts[item.dataIndex];
                return band?.isCurrentYear
                  ? `${item.dataset.label}: ${count}`
                  : `${item.dataset.label}: ${formatAverage(item.parsed.y)} a year (${count})`;
              },
              footer: (items) => {
                const band = bands[items?.[0]?.dataIndex ?? -1];
                if (!band) return '';
                return band.isCurrentYear
                  ? `Total: ${band.count}`
                  : `Total: ${formatAverage(band.perYear)} a year · ${projects(ensureNumber(band.count))}`;
              }
            }
          }
        }
      },
      plugins: [bandMarksPlugin()]
    });
    renderLegend(legend, chart, datasets.map((dataset, index) => ({
      label: dataset.label,
      color: dataset.backgroundColor,
      value: dataset.counts.reduce((sum, value) => sum + value, 0),
      datasetIndex: index
    })));
    enableBarClick(chart, (index) => drillAction(panel, `band:${bands[index]?.fromYear ?? ''}`));
    return chart;
  });
}

// The "Per year | 5-year average" switch: redraws the chart, swaps the caption and the rows below,
// and is remembered per browser.
function initCompletedViews(panel, draws) {
  const group = panel.querySelector('[data-completed-view]');
  const meta = panel.querySelector('[data-completed-view-meta]');
  const show = (view) => {
    const chosen = draws[view] ? view : 'year';
    group?.querySelectorAll('button[data-value]').forEach((button) => {
      button.setAttribute('aria-pressed', button.dataset.value === chosen ? 'true' : 'false');
    });
    panel.querySelectorAll('[data-completed-view-section]').forEach((section) => {
      section.hidden = section.dataset.completedViewSection !== chosen;
    });
    // Drawn once the figures above the chart are in view: they are placed from the chart's layout.
    draws[chosen]();
    if (meta) meta.textContent = chosen === 'band' ? meta.dataset.metaBand : meta.dataset.metaYear;
    return chosen;
  };

  let saved = 'year';
  try { saved = window.localStorage.getItem(COMPLETED_VIEW_KEY) || 'year'; } catch { /* storage blocked */ }
  show(saved);

  group?.querySelectorAll('button[data-value]').forEach((button) => {
    button.addEventListener('click', () => {
      const chosen = show(button.dataset.value);
      try { window.localStorage.setItem(COMPLETED_VIEW_KEY, chosen); } catch { /* storage blocked */ }
    });
  });
}
// END SECTION

// SECTION: Completed mode
// The years on the axis: in full where they fit, then as '14, and on a phone every fifth one.
function yearLabel(year, slot) {
  const short = `'${String(year).slice(-2)}`;
  if (slot >= 34) return String(year);
  if (slot >= 22) return short;
  return year % 5 === 0 ? short : '';
}

function yearScales(years) {
  const scales = barScales({ stacked: true });
  scales.x.ticks = {
    ...scales.x.ticks,
    maxRotation: 0,
    callback(_value, index) {
      // In letter sizes, so a downloaded picture with its larger letters chooses rightly too.
      return yearLabel(years[index], this.width / years.length / ((Number(this.options.ticks.font?.size) || 12) / 12));
    }
  };
  return scales;
}

function initCompleted(panel) {
  const data = readJson(panel, 'completedAnalytics', null);
  if (!data) return;
  paintCategoryDots(panel);
  enableSteps(panel, 'year');

  // Projects completed per year: the big chart, stacked by parent category. A switch in the card
  // head shows the same completions as five-year averages instead (see drawCompletedBands).
  const perYearCanvas = panel.querySelector('#completedPerYearChart');
  const perYearPoints = Array.isArray(data.perYearByParentCategory) && data.perYearByParentCategory.length
    ? data.perYearByParentCategory
    : (data.perYear ?? []).map((p) => ({ year: p.year, categoryName: 'All projects', count: p.count }));
  if (perYearCanvas) {
    if (!perYearPoints.length) {
      renderEmptyState(perYearCanvas);
    } else {
      const phases = readJson(perYearCanvas, 'phases', []);
      // Every year from the first to the last, so a year without a completion shows as a gap; the current
      // year keeps its place also before its first one: its step stands over it.
      const known = [...perYearPoints.map((p) => p.year), ...phases.flatMap((step) => step.stageCodes.map(Number))];
      const firstYear = Math.min(...known);
      const years = Array.from({ length: Math.max(...known) - firstYear + 1 }, (_, index) => firstYear + index);
      const axis = years.map((year) => ({ code: String(year) }));
      const categories = orderCategories(perYearPoints.map((p) => p.categoryName ?? 'Unassigned'));
      const legend = panel.querySelector('[data-legend="completedPerYearChart"]');
      sizeChartHost(perYearCanvas.parentElement, { min: 340, max: 380 });
      const drawPerYear = () => mount(perYearCanvas, () => {
        const tokens = chartTokens();
        const datasets = categories.map((category) => ({
          label: category,
          data: years.map((year) => perYearPoints
            .filter((p) => p.year === year && (p.categoryName ?? 'Unassigned') === category)
            .reduce((sum, p) => sum + ensureNumber(p.count), 0)),
          backgroundColor: categories.length === 1 ? tokens.primary : categoryColor(category, tokens),
          stack: 'year'
        }));
        const chart = new window.Chart(perYearCanvas, {
          type: 'bar',
          data: { labels: years, datasets },
          options: {
            interaction: { mode: 'index', intersect: true },
            scales: yearScales(years),
            plugins: {
              pmPhaseBrackets: { display: false },
              tooltip: {
                callbacks: {
                  title: (items) => `Completed in ${items?.[0]?.label ?? ''}`,
                  label: (item) => `${item.dataset.label}: ${item.formattedValue}`,
                  footer: (items) => `Total: ${items.reduce((sum, item) => sum + ensureNumber(item.parsed.y), 0)}`
                }
              }
            }
          },
          plugins: [phaseBracketsPlugin(axis, phases), stepsPlugin(panel, axis, YEAR_STEP_MIN_SLOT)]
        });
        renderLegend(legend, chart, datasets.map((dataset, index) => ({
          label: dataset.label,
          color: dataset.backgroundColor,
          value: dataset.data.reduce((sum, value) => sum + value, 0),
          datasetIndex: index
        })));
        enableBarClick(chart, (index) => drillAction(panel, `year:${years[index]}`));
        return chart;
      });
      const bands = Array.isArray(data.yearBands) ? data.yearBands : [];
      initCompletedViews(panel, {
        year: drawPerYear,
        band: bands.length ? () => drawCompletedBands(panel, perYearCanvas, legend, bands) : null
      });
    }
  }

  // By category: a doughnut in the fixed category colours with the total in the hole.
  const byCategoryCanvas = panel.querySelector('#completedByCategoryChart');
  const byCategory = Array.isArray(data.byCategory) ? data.byCategory : [];
  if (byCategoryCanvas) {
    if (!byCategory.length) {
      renderEmptyState(byCategoryCanvas);
    } else {
      sizeChartHost(byCategoryCanvas.parentElement, { min: 260, max: 280 });
      mount(byCategoryCanvas, () => {
        const tokens = chartTokens();
        const colors = categorySeriesColors(byCategory.map((p) => p.name), tokens);
        const chart = new window.Chart(byCategoryCanvas, {
          type: 'doughnut',
          data: {
            labels: byCategory.map((p) => p.name),
            datasets: [{ data: byCategory.map((p) => ensureNumber(p.count)), backgroundColor: colors, borderWidth: 3, borderColor: tokens.card, hoverOffset: 6 }]
          },
          options: {
            cutout: '68%',
            layout: { padding: 8 },
            plugins: {
              pmValueLabels: { centreLabel: 'completed' },
              tooltip: {
                callbacks: {
                  label(item) {
                    const total = byCategory.reduce((sum, p) => sum + ensureNumber(p.count), 0);
                    const share = total ? Math.round((item.parsed / total) * 100) : 0;
                    return `${item.label}: ${item.formattedValue} (${share}%)`;
                  }
                }
              }
            }
          }
        });
        // The rows below are the ring's key: each takes its slice's colour.
        byCategory.forEach((p, index) => {
          const row = panel.querySelector(`[data-drill-key="${CSS.escape(`cat:${p.id ?? 'none'}`)}"]`);
          row?.classList.add('is-keyed');
          row?.style.setProperty('--pm-dot', colors[index]);
        });
        enableBarClick(chart, (index) => drillAction(panel, `cat:${byCategory[index]?.id ?? 'none'}`));
        return chart;
      });
    }
  }
}
// END SECTION

// SECTION: CoE mode: AR/VR proliferation and training (stacked bars per year; a bar opens the year's row)
function initArVrImpact(panel) {
  const stackedByYear = (canvas, { labelOf, series, drillPrefix, yearKey, unit }) => {
    if (!canvas) return;
    const points = readJson(canvas, 'series', []);
    if (!points.length) {
      renderEmptyState(canvas);
      return;
    }
    sizeChartHost(canvas.parentElement, { min: 240, max: 280 });
    mount(canvas, () => {
      const tokens = chartTokens();
      const datasets = series(tokens).map((s) => ({
        label: s.label,
        data: points.map((p) => ensureNumber(p[s.field])),
        backgroundColor: s.color,
        stack: 'year'
      }));
      const chart = new window.Chart(canvas, {
        type: 'bar',
        data: { labels: points.map(labelOf), datasets },
        options: {
          interaction: { mode: 'index', intersect: true },
          scales: barScales({ stacked: true }),
          plugins: {
            tooltip: {
              callbacks: {
                label: (item) => `${item.dataset.label}: ${item.formattedValue}`,
                footer: (items) => `Total: ${items.reduce((sum, item) => sum + ensureNumber(item.parsed.y), 0)} ${unit}`
              }
            }
          }
        }
      });
      renderLegend(panel.querySelector(`[data-legend="${canvas.id}"]`), chart, datasets.map((dataset, index) => ({
        label: dataset.label,
        color: dataset.backgroundColor,
        value: dataset.data.reduce((sum, value) => sum + value, 0),
        datasetIndex: index
      })));
      enableBarClick(chart, (index) => drillAction(panel, `${drillPrefix}:${points[index]?.[yearKey] ?? ''}`));
      return chart;
    });
  };

  stackedByYear(panel.querySelector('#arvr-proliferation-chart'), {
    labelOf: (p) => String(p.year),
    yearKey: 'year',
    drillPrefix: 'prolif-year',
    unit: 'units',
    series: (tokens) => [
      { label: 'SDD', field: 'sdd', color: tokens.primary },
      { label: 'ABW 515', field: 'abw515', color: tokens.primarySoft }
    ]
  });
  stackedByYear(panel.querySelector('#arvr-training-chart'), {
    labelOf: (p) => String(p.label),
    yearKey: 'startYear',
    drillPrefix: 'training-year',
    unit: 'people',
    series: (tokens) => [
      { label: 'Officers', field: 'officers', color: tokens.primary },
      { label: 'JCOs', field: 'jcos', color: tokens.primarySoft },
      { label: 'Other ranks', field: 'otherRanks', color: tokens.category.neutral }
    ]
  });
}
// END SECTION

// SECTION: CoE mode
function initCoe(panel) {
  initArVrImpact(panel);
  enableSteps(panel);
  // What the AR/VR projects delivered: a year opens its row below, a total goes to its card.
  panel.querySelectorAll('[data-opens-row]').forEach((figure) => {
    figure.addEventListener('click', () => drillAction(panel, figure.dataset.opensRow)?.());
  });
  panel.querySelectorAll('[data-opens-card]').forEach((figure) => {
    figure.addEventListener('click', () => {
      const card = document.getElementById(figure.dataset.opensCard);
      if (!card) return;
      card.tabIndex = -1;
      card.focus({ preventScroll: true });
      card.scrollIntoView({ behavior: scrollBehavior(), block: 'start' });
    });
  });

  const stageCanvas = panel.querySelector('#coe-by-stage-chart');
  const stageSeries = readJson(stageCanvas, 'series', []);
  const phases = readJson(stageCanvas, 'phases', []);
  if (stageCanvas) {
    if (!stageSeries.length) {
      renderEmptyState(stageCanvas);
    } else {
      const names = new Map(stageSeries.map((p) => [p.stageKey, p.stageName]));
      const axis = stageAxis(stageSeries.map((p) => p.stageKey), names);
      sizeChartHost(stageCanvas.parentElement, { min: 280, max: 300 });
      mount(stageCanvas, () => {
        const tokens = chartTokens();
        const chart = new window.Chart(stageCanvas, {
          type: 'bar',
          data: {
            labels: axis.map((stage) => stage.short),
            datasets: [{
              label: 'Ongoing CoE projects',
              data: axis.map((stage) => stageSeries
                .filter((p) => String(p.stageKey).toUpperCase() === stage.code.toUpperCase())
                .reduce((sum, p) => sum + ensureNumber(p.projectCount ?? p.value), 0)),
              // Ongoing blue, as in the sub-category bars above it: the CoE green reads as "Completed" there.
              backgroundColor: lifecycleColor('Ongoing', tokens)
            }]
          },
          options: {
            scales: barScales(),
            plugins: {
              pmPhaseBrackets: { display: false },
              tooltip: { callbacks: { title: stageTooltipTitle(axis), label: (item) => `${item.formattedValue} ongoing` } }
            }
          },
          plugins: [phaseBracketsPlugin(axis, phases), stepsPlugin(panel, axis, COE_STEP_MIN_SLOT)]
        });
        enableBarClick(chart, (index) => drillAction(panel, `stage:${axis[index]?.code ?? ''}`));
        return chart;
      });
    }
  }
}
// END SECTION

// SECTION: ARPP mode (one financial year's listed projects)
function initArpp(panel) {
  paintCategoryDots(panel);
  enableSteps(panel);

  // Where they stand: the stages to Development, then one Completed bar (always there, for its step),
  // stacked by parent category. The series carries only the categories present in the year's ARPP, so
  // the legend never names an empty one.
  const stageCanvas = panel.querySelector('#arpp-by-stage-chart');
  const stageSeries = readJson(stageCanvas, 'series', []);
  const steps = readJson(stageCanvas, 'phases', []);
  if (stageCanvas) {
    if (!stageSeries.some((p) => ensureNumber(p.count) > 0)) {
      renderEmptyState(stageCanvas);
    } else {
      const names = new Map([['COMPLETED', 'Completed'], ...stageSeries.map((p) => [p.stageCode, p.stageName])]);
      // Post-development stages have no bar of their own: the server counts them in Completed.
      const folded = new Set(readJson(stageCanvas, 'folded', []));
      const axis = stageAxis(['COMPLETED', ...stageSeries.map((p) => p.stageCode)], names).filter((stage) => !folded.has(stage.code));
      // The server's order (each category's own sort order), shared with the row chips.
      const present = new Set(stageSeries.filter((p) => ensureNumber(p.count) > 0).map((p) => p.categoryName ?? 'Uncategorized'));
      const served = readJson(stageCanvas, 'categories', []).filter((name) => present.has(name));
      const categories = served.length === present.size ? served : orderCategories([...present]);
      sizeChartHost(stageCanvas.parentElement, { min: 280, max: 300 });
      mount(stageCanvas, () => {
        const tokens = chartTokens();
        const datasets = categories.map((category) => ({
          label: category,
          data: axis.map((stage) => stageSeries
            .filter((p) => String(p.stageCode).toUpperCase() === stage.code.toUpperCase() && (p.categoryName ?? 'Uncategorized') === category)
            .reduce((sum, p) => sum + ensureNumber(p.count), 0)),
          backgroundColor: categoryColor(category, tokens),
          stack: 'category'
        }));
        const chart = new window.Chart(stageCanvas, {
          type: 'bar',
          data: { labels: axis.map((stage) => stage.short), datasets },
          options: {
            interaction: { mode: 'index', intersect: true },
            scales: barScales({ stacked: true }),
            plugins: {
              pmPhaseBrackets: { display: false },
              tooltip: {
                callbacks: {
                  title: stageTooltipTitle(axis),
                  label: (item) => `${item.dataset.label}: ${item.formattedValue}`,
                  footer: (items) => `Total: ${items.reduce((sum, item) => sum + ensureNumber(item.parsed.y), 0)}`
                }
              }
            }
          },
          plugins: [phaseBracketsPlugin(axis, steps), stepsPlugin(panel, axis)]
        });
        renderLegend(panel.querySelector('[data-legend="arpp-by-stage-chart"]'), chart, datasets.map((dataset, index) => ({
          label: dataset.label,
          color: dataset.backgroundColor,
          value: dataset.data.reduce((sum, value) => sum + value, 0),
          datasetIndex: index
        })));
        enableBarClick(chart, (index) => drillAction(panel, `stage:${axis[index]?.code ?? ''}`));
        return chart;
      });
    }
  }
}
// END SECTION

// SECTION: Insights mode (one stage cycle-time chart with toggles, with its figures and the list beside it)
const costBands = [
  { key: 'UpTo2Cr', label: 'Up to ₹2 crore' },
  { key: 'Above2Cr', label: 'Above ₹2 crore' }
];

// The typical stage (the median of the stage medians, from the server) as a dashed line behind the bars.
// A value that would sit on the line gets a clear patch, so the number stays readable.
function typicalStagePlugin() {
  return {
    id: 'pmTypicalStage',
    beforeDatasetsDraw(chart, _args, options) {
      const days = ensureNumber(options?.days);
      const yScale = chart.scales?.y;
      if (!(days > 0) || !yScale) return;
      const s = Number(options?.scale) || 1;
      const t = chartTokens();
      const { ctx, chartArea } = chart;
      const y = Math.round(yScale.getPixelForValue(days)) + 0.5;
      ctx.save();
      ctx.strokeStyle = t.text;
      ctx.lineWidth = 1.5 * s;
      ctx.setLineDash([5 * s, 4 * s]);
      ctx.beginPath();
      ctx.moveTo(chartArea.left, y);
      ctx.lineTo(chartArea.right, y);
      ctx.stroke();
      ctx.fillStyle = t.card;
      chart.getDatasetMeta(0).data.forEach((bar, index) => {
        if (!(ensureNumber(chart.data.datasets[0].data[index]) > 0)) return;
        const { x, y: barTop } = bar.getProps(['x', 'y'], true);
        if (barTop > y && barTop - 20 * s < y) ctx.fillRect(x - 13 * s, barTop - 19 * s, 26 * s, 17 * s);
      });
      const text = `Typical stage: ${Math.round(days)} ${Math.round(days) === 1 ? 'day' : 'days'}`;
      ctx.font = `700 ${12 * s}px ${t.font}`;
      ctx.textAlign = 'right';
      ctx.textBaseline = 'bottom';
      ctx.fillStyle = t.textStrong;
      // Left out where a bar or its value stands in the way (phones); the card's text gives the figure too.
      const labelLeft = chartArea.right - ctx.measureText(text).width - 4 * s;
      const blocked = chart.getDatasetMeta(0).data.some((bar, index) => {
        const { x, y: barTop, width } = bar.getProps(['x', 'y', 'width'], true);
        return ensureNumber(chart.data.datasets[0].data[index]) > 0 && x + width / 2 > labelLeft && barTop - 20 * s < y;
      });
      if (!blocked) ctx.fillText(text, chartArea.right, y - 4 * s);
      ctx.restore();
    }
  };
}

// The three tallest bars keep the full colour, the rest the lighter tint of the same hue.
function slowestColors(values, tokens) {
  const slowest = new Set(values
    .map((value, index) => ({ value, index }))
    .filter((item) => item.value > 0)
    .sort((a, b) => b.value - a.value || a.index - b.index)
    .slice(0, 3)
    .map((item) => item.index));
  return values.map((_, index) => (slowest.has(index) ? tokens.primary : tokens.primarySoft));
}

function initInsights(panel) {
  const canvas = panel.querySelector('#stage-cycle-time-chart');
  if (!canvas) return;
  const rows = readJson(canvas, 'rows', []);                     // per stage × cost band
  const categoryRows = readJson(canvas, 'categoryRows', []);     // per stage × parent category
  const points = readJson(canvas, 'points', []);                 // per stage, all projects
  if (!points.length && !rows.length) {
    renderEmptyState(canvas);
    return;
  }

  const names = new Map([...points, ...rows, ...categoryRows].map((p) => [p.stageKey, p.stageName]));
  const codes = Array.from(new Set([...points, ...rows, ...categoryRows].map((p) => p.stageKey)));
  const categories = orderCategories(categoryRows.map((r) => r.bucket));
  const axis = stageAxis(codes, names);
  const state = { measure: 'median', split: 'all' };
  const legend = panel.querySelector('[data-legend="stage-cycle-time-chart"]');
  const field = () => (state.measure === 'mean' ? 'averageDays' : 'medianDays');
  const measureLabel = () => (state.measure === 'mean' ? 'Mean' : 'Median');
  const matchStage = (p, stage) => String(p.stageKey).toUpperCase() === stage.code.toUpperCase();

  sizeChartHost(canvas.parentElement, { min: 300, max: 340 });

  const sentence = document.querySelector('.pm-top__say');
  const medianSentence = [...(sentence?.childNodes ?? [])];
  const meanSentence = panel.querySelector('template[data-cycle-say="mean"]');

  // The large figures belong to all projects together; the list follows the measure in every view.
  const showMeasure = () => {
    panel.querySelectorAll('[data-cycle-figures]').forEach((figures) => {
      figures.hidden = state.split !== 'all' || figures.dataset.cycleFigures !== state.measure;
    });
    panel.querySelectorAll('[data-cycle-list]').forEach((list) => {
      list.hidden = list.dataset.cycleList !== state.measure;
    });
    // The sentence at the top follows the measure too: "typically" is the median.
    if (meanSentence && sentence) {
      sentence.replaceChildren(...(state.measure === 'mean' ? [...meanSentence.content.cloneNode(true).childNodes] : medianSentence));
    }
  };

  const draw = () => mount(canvas, () => {
    const tokens = chartTokens();
    let datasets;
    if (state.split === 'band') {
      const tints = [tokens.primary, tokens.primarySoft];
      datasets = costBands.map((band, index) => ({
        label: band.label,
        bandKey: band.key,
        source: rows,
        data: axis.map((stage) => ensureNumber(rows.find((r) => matchStage(r, stage) && r.bucket === band.key)?.[field()])),
        backgroundColor: tints[index]
      }));
    } else if (state.split === 'category') {
      // The same category colours as the Ongoing chart: DCD blue, CoE green, Other R&D amber, anything else grey.
      datasets = categories.map((category) => ({
        label: category,
        bandKey: category,
        source: categoryRows,
        data: axis.map((stage) => ensureNumber(categoryRows.find((r) => matchStage(r, stage) && r.bucket === category)?.[field()])),
        backgroundColor: categoryColor(category, tokens)
      }));
    } else {
      const values = axis.map((stage) => ensureNumber(points.find((p) => matchStage(p, stage))?.[field()]));
      datasets = [{
        label: `${measureLabel()} days in stage`,
        data: values,
        backgroundColor: slowestColors(values, tokens)
      }];
    }
    const chart = new window.Chart(canvas, {
      type: 'bar',
      data: { labels: axis.map((stage) => stage.short), datasets },
      options: {
        interaction: { mode: 'index', intersect: true },
        scales: barScales({ integer: false }),
        plugins: {
          pmValueLabels: { format: (value) => Math.round(value).toString() },
          // The line is a median, so it stands only beside the medians of all projects.
          pmTypicalStage: { days: state.split === 'all' && state.measure === 'median' ? ensureNumber(canvas.dataset.typicalDays) : 0 },
          tooltip: {
            callbacks: {
              title: stageTooltipTitle(axis),
              label(item) {
                const stage = axis[item.dataIndex];
                const source = item.dataset.bandKey
                  ? item.dataset.source.find((r) => matchStage(r, stage) && r.bucket === item.dataset.bandKey)
                  : points.find((p) => matchStage(p, stage));
                if (!source) return `${item.dataset.label}: no finished stages yet`;
                return [
                  `${item.dataset.label}: ${Math.round(ensureNumber(source[field()]))} days`,
                  `${state.measure === 'mean' ? 'Median' : 'Mean'}: ${Math.round(ensureNumber(source[state.measure === 'mean' ? 'medianDays' : 'averageDays']))} days`,
                  `${ensureNumber(source.projectCount)} project${ensureNumber(source.projectCount) === 1 ? '' : 's'}${ensureNumber(source.projectCount) < 3 ? ' (small sample)' : ''}`
                ];
              }
            }
          }
        }
      },
      plugins: [typicalStagePlugin()]
    });
    // One series needs no key: the card and the figures say what it is.
    renderLegend(legend, chart, datasets.length < 2 ? [] : datasets.map((dataset, index) => ({
      label: dataset.label,
      color: dataset.backgroundColor,
      datasetIndex: index
    })));
    return chart;
  });

  // Both choices go into the address and with the category form, so another category, Back and a
  // copied link show the same view.
  const form = panel.querySelector('.analytics-filter-form');
  const address = new URL(window.location.href);
  panel.querySelectorAll('[data-cycle-toggle]').forEach((group) => {
    const key = group.dataset.cycleToggle;
    const buttons = [...group.querySelectorAll('button[data-value]')];
    const choose = (button) => {
      state[key] = button.dataset.value;
      buttons.forEach((other) => other.setAttribute('aria-pressed', other === button ? 'true' : 'false'));
      const input = form?.elements.namedItem(key);
      if (input) {
        input.value = state[key];
        input.disabled = button === buttons[0];
      }
    };
    const asked = buttons.find((button) => button.dataset.value === address.searchParams.get(key));
    if (asked) choose(asked);
    buttons.forEach((button) => {
      button.addEventListener('click', () => {
        choose(button);
        if (button === buttons[0]) address.searchParams.delete(key);
        else address.searchParams.set(key, state[key]);
        window.history.replaceState(window.history.state, '', address);
        showMeasure();
        draw();
      });
    });
  });

  showMeasure();
  draw();
}

function enableAutoSubmit(scope) {
  scope.querySelectorAll('[data-auto-submit="change"]').forEach((element) => {
    element.addEventListener('change', () => {
      const form = element.closest('form');
      if (form?.requestSubmit) form.requestSubmit();
      else form?.submit();
    });
  });
  // After Back the browser puts the last choice into the picker, beside figures for the earlier one.
  window.addEventListener('pageshow', () => {
    scope.querySelectorAll('[data-auto-submit="change"]').forEach((element) => element.closest('form')?.reset());
  });
}
// END SECTION

// SECTION: Bootstrap
function hydrate() {
  const ongoing = document.querySelector('.analytics-panel--ongoing');
  const completed = document.querySelector('.analytics-panel--completed');
  const coe = document.querySelector('.analytics-panel--coe');
  const insights = document.querySelector('.analytics-panel--insights');
  const arpp = document.querySelector('.analytics-panel--arpp');
  enableAutoSubmit(document);
  if (ongoing) initOngoing(ongoing);
  else if (completed) initCompleted(completed);
  else if (coe) initCoe(coe);
  else if (insights) initInsights(insights);
  else if (arpp) initArpp(arpp);
}

// On a phone the tabs scroll sideways: bring the open one into view, without moving the page.
function showActiveMode() {
  const tabs = document.querySelector('[data-analytics-modes]');
  const active = tabs?.querySelector('[aria-current="page"]');
  if (!active) return;
  tabs.scrollLeft += active.getBoundingClientRect().left - tabs.getBoundingClientRect().left - 40;
}

// A link in the sentence opens its row on the page.
function enableDrillLinks() {
  document.querySelectorAll('[data-open-drill]').forEach((link) => {
    const open = drillAction(document, link.dataset.openDrill);
    if (!open) return;
    link.addEventListener('click', (event) => {
      event.preventDefault();
      open();
    });
  });
}

function boot() {
  enableDrillLinks();
  showActiveMode();
  if (!document.getElementById('analytics-root') || !window.Chart) return;
  applyPmChartDefaults(window.Chart);
  hydrate();
  initAnalyticsChartDownloads();
  watchTheme(window.Chart, () => {
    chartRegistry.forEach((build, canvas) => mount(canvas, build));
    paintCategoryDots(document);
  });
}

if (document.readyState === 'loading') {
  document.addEventListener('DOMContentLoaded', boot, { once: true });
} else {
  boot();
}
// END SECTION

// SECTION: Chart export (PNG, 1920x1080). Colours come from the chart tokens, never literals.

// SECTION: Export profile constants
const EXPORT_PROFILE = {
  width: 1920,
  height: 1080,
  dpr: 2
};

const EXPORT_TYPOGRAPHY = {
  legend: 32,
  axisX: 26,
  axisY: 26,
  footerTitle: 30,
  footerText: 26,
  watermark: 24,
  title: 36,
  subtitle: 28
};

const EXPORT_PADDING = {
  top: 100,
  right: 100,
  bottom: 200,
  left: 100
};

// How much larger than on screen the export draws a chart's own marks, relative to the 1920 px
// image (the canvas itself is EXPORT_PROFILE.dpr times that). Value labels and phase names print
// at twice their screen size; bars are 1.6 times as thick, so a stage chart keeps solid bars.
const EXPORT_LABEL_GROWTH = 2;
const EXPORT_BAR_GROWTH = 1.6;
// END SECTION

// SECTION: Export-only helpers
function formatExportTimestamp() {
  return new Date().toLocaleString();
}

function drawWrappedText(ctx, text, x, y, maxWidth, lineHeight, maxLines = 2) {
  if (!text) {
    return { lines: 0, height: 0 };
  }

  const words = String(text).split(/\s+/).filter(Boolean);
  const lines = [];
  let currentLine = '';

  words.forEach((word) => {
    const candidate = currentLine ? `${currentLine} ${word}` : word;
    if (ctx.measureText(candidate).width > maxWidth && currentLine) {
      lines.push(currentLine);
      currentLine = word;
    } else {
      currentLine = candidate;
    }
  });

  if (currentLine) {
    lines.push(currentLine);
  }

  const limitedLines = lines.slice(0, maxLines);
  limitedLines.forEach((line, index) => {
    ctx.fillText(line, x, y + index * lineHeight);
  });

  return { lines: limitedLines.length, height: limitedLines.length * lineHeight };
}

function createExportHeaderFooterPlugin({
  title,
  meta,
  contextLine,
  timestamp,
  branding,
  scale = 1,
  footerHeight = EXPORT_PADDING.bottom * scale
}) {
  return {
    id: 'exportHeaderFooter',
    afterDraw(chart) {
      const ctx = chart.ctx;
      const padding = chart.options?.layout?.padding ?? {};
      const left = padding.left ?? 0;
      const right = padding.right ?? 0;
      const top = padding.top ?? 0;
      const bottom = padding.bottom ?? 0;
      const maxWidth = chart.width - left - right;

      ctx.save();
      ctx.fillStyle = chartTokens().textStrong;
      ctx.textBaseline = 'top';

      // SECTION: Header branding
      if (branding) {
        ctx.font = `${EXPORT_TYPOGRAPHY.watermark * scale}px "Inter", "Segoe UI", Arial, sans-serif`;
        ctx.textAlign = 'right';
        ctx.fillText(
          branding,
          chart.width - right,
          Math.max(0, (top - 16 * scale) / 2)
        );
      }
      // END SECTION

      // SECTION: Footer content
      // The footer has its own band at the bottom; the padding above it may hold phase brackets.
      const footerTop = chart.height - Math.min(bottom, footerHeight) + 12 * scale;
      let cursorY = footerTop;

      ctx.textAlign = 'left';
      ctx.font = `600 ${EXPORT_TYPOGRAPHY.footerTitle * scale}px "Inter", "Segoe UI", Arial, sans-serif`;
      const titleMetrics = drawWrappedText(
        ctx,
        title,
        left,
        cursorY,
        maxWidth,
        (EXPORT_TYPOGRAPHY.footerTitle + 6) * scale,
        2
      );
      cursorY += titleMetrics.height + 6 * scale;

      ctx.font = `${EXPORT_TYPOGRAPHY.footerText * scale}px "Inter", "Segoe UI", Arial, sans-serif`;
      const metaMetrics = drawWrappedText(
        ctx,
        meta,
        left,
        cursorY,
        maxWidth,
        (EXPORT_TYPOGRAPHY.footerText + 4) * scale,
        2
      );
      cursorY += metaMetrics.height + 6 * scale;

      const detailLine = [contextLine, timestamp].filter(Boolean).join(' • ');
      ctx.fillStyle = chartTokens().text;
      ctx.font = `${EXPORT_TYPOGRAPHY.watermark * scale}px "Inter", "Segoe UI", Arial, sans-serif`;
      drawWrappedText(
        ctx,
        detailLine,
        left,
        cursorY,
        maxWidth,
        (EXPORT_TYPOGRAPHY.watermark + 4) * scale,
        1
      );
      // END SECTION

      ctx.restore();
    }
  };
}

// END SECTION

function sanitizeFilename(name) {
  return (name || 'chart')
    .trim()
    .replace(/[\\/:*?"<>|]+/g, '')
    .replace(/\s+/g, '-')
    .toLowerCase();
}

function cloneForExport(value) {
  if (Array.isArray(value)) {
    return value.map(cloneForExport);
  }

  if (!value || typeof value !== 'object') {
    return value;
  }

  if (value instanceof Date) {
    return new Date(value.getTime());
  }

  const out = {};
  Object.keys(value).forEach((key) => {
    out[key] = cloneForExport(value[key]);
  });
  return out;
}

// SECTION: Export theme overrides
function applyExportChartOverrides(exportConfig, dpr = EXPORT_PROFILE.dpr) {
  exportConfig.options = exportConfig.options || {};
  exportConfig.options.plugins = exportConfig.options.plugins || {};
  exportConfig.options.scales = exportConfig.options.scales || {};
  exportConfig.options.layout = exportConfig.options.layout || {};
  const scale = dpr;

  // SECTION: Export-only rendering rules
  exportConfig.options.responsive = false;
  exportConfig.options.animation = false;
  exportConfig.options.maintainAspectRatio = false;
  exportConfig.options.devicePixelRatio = dpr;
  exportConfig.options.layout.padding = {
    top: EXPORT_PADDING.top * scale,
    right: EXPORT_PADDING.right * scale,
    bottom: EXPORT_PADDING.bottom * scale,
    left: EXPORT_PADDING.left * scale
  };
  exportConfig.options.plugins.datalabels = false;
  // The chart's own value labels (its number format and fit rules), drawn larger; a doughnut
  // also prints each slice's value, since the page's hover is not in a picture.
  const labelScale = scale * EXPORT_LABEL_GROWTH;
  if (exportConfig.options.plugins.pmValueLabels?.display !== false) {
    exportConfig.options.plugins.pmValueLabels = {
      ...(exportConfig.options.plugins.pmValueLabels || {}),
      scale: labelScale,
      slices: true
    };
  }
  if (exportConfig.options.plugins.pmPhaseBrackets) {
    exportConfig.options.plugins.pmPhaseBrackets = { display: true, scale: labelScale };
    exportConfig.options.layout.padding.bottom += PHASE_BRACKET_HEIGHT * labelScale;
  }
  if (exportConfig.options.plugins.pmBandMarks) {
    exportConfig.options.plugins.pmBandMarks = { ...exportConfig.options.plugins.pmBandMarks, scale: labelScale };
  }
  if (exportConfig.options.plugins.pmTypicalStage) {
    exportConfig.options.plugins.pmTypicalStage = { ...exportConfig.options.plugins.pmTypicalStage, scale: labelScale };
  }
  if (exportConfig.type === 'bar') {
    scaleExportBars(exportConfig, scale * EXPORT_BAR_GROWTH);
  }
  // The HTML legend chips are not part of the canvas, so the export draws Chart.js's own legend
  // whenever there is more than one series, or more than one slice of a doughnut.
  const exportNeedsLegend = (exportConfig.data?.datasets?.length ?? 0) > 1
    || (exportConfig.type === 'doughnut' && (exportConfig.data?.labels?.length ?? 0) > 1);
  exportConfig.options.plugins.legend = { ...(exportConfig.options.plugins.legend || {}), display: exportNeedsLegend };
  delete exportConfig.options.onClick;
  delete exportConfig.options.onHover;
  // END SECTION

  // SECTION: Legend typography
  exportConfig.options.plugins.legend = exportConfig.options.plugins.legend || {};
  exportConfig.options.plugins.legend.position = 'top';
  exportConfig.options.plugins.legend.labels = exportConfig.options.plugins.legend.labels || {};
  exportConfig.options.plugins.legend.labels.font = {
    ...(exportConfig.options.plugins.legend.labels.font || {}),
    size: EXPORT_TYPOGRAPHY.legend * scale,
    weight: '600'
  };
  exportConfig.options.plugins.legend.labels.boxWidth = 20 * scale;
  exportConfig.options.plugins.legend.labels.boxHeight = 20 * scale;
  exportConfig.options.plugins.legend.labels.padding = 18 * scale;
  exportConfig.options.plugins.legend.labels.usePointStyle = false;
  // A slice too thin for its number on the ring still shows it in the legend.
  if (exportConfig.type === 'doughnut') {
    const sliceLabels = Chart.overrides.doughnut.plugins.legend.labels.generateLabels;
    exportConfig.options.plugins.legend.labels.generateLabels = (c) => sliceLabels(c).map((item) => ({
      ...item,
      text: `${item.text} · ${ensureNumber(c.data.datasets[0]?.data?.[item.index]).toLocaleString()}`
    }));
  }
  // END SECTION

  // SECTION: Title/subtitle typography
  if (exportConfig.options.plugins.title?.display) {
    exportConfig.options.plugins.title.font = {
      size: EXPORT_TYPOGRAPHY.title * scale,
      weight: '700'
    };
  }
  if (exportConfig.options.plugins.subtitle?.display) {
    exportConfig.options.plugins.subtitle.font = {
      size: EXPORT_TYPOGRAPHY.subtitle * scale,
      weight: '500'
    };
  }
  // END SECTION

  // SECTION: Axis typography
  if (exportConfig.options.scales.x?.ticks) {
    exportConfig.options.scales.x.ticks.font = {
      ...(exportConfig.options.scales.x.ticks.font || {}),
      size: EXPORT_TYPOGRAPHY.axisX * scale,
      weight: '600'
    };
    exportConfig.options.scales.x.ticks.padding =
      (exportConfig.options.scales.x.ticks.padding ?? 12) * scale;
    exportConfig.options.scales.x.ticks.maxRotation = 0;
    exportConfig.options.scales.x.ticks.minRotation = 0;
  }

  if (exportConfig.options.scales.y?.ticks) {
    exportConfig.options.scales.y.ticks.font = {
      ...(exportConfig.options.scales.y.ticks.font || {}),
      size: EXPORT_TYPOGRAPHY.axisY * scale,
      weight: '600'
    };
    exportConfig.options.scales.y.ticks.padding =
      (exportConfig.options.scales.y.ticks.padding ?? 12) * scale;
  }
  // END SECTION

}

// Bar thickness and corner radius are screen pixels in the chart config and in the shared defaults;
// on the larger export canvas they would come out as hairlines.
function scaleExportBars(exportConfig, factor) {
  const options = exportConfig.options;
  options.datasets = options.datasets || {};
  options.datasets.bar = {
    ...(options.datasets.bar || {}),
    maxBarThickness: (options.datasets.bar?.maxBarThickness ?? PM_CHART.maxBarThickness) * factor
  };
  options.elements = options.elements || {};
  const radius = options.elements.bar?.borderRadius;
  options.elements.bar = {
    ...(options.elements.bar || {}),
    borderRadius: (typeof radius === 'number' ? radius : PM_CHART.barRadius) * factor
  };
  (exportConfig.data?.datasets ?? []).forEach((dataset) => {
    ['maxBarThickness', 'barThickness', 'borderRadius'].forEach((key) => {
      if (typeof dataset[key] === 'number') dataset[key] *= factor;
    });
  });
}
// END SECTION

// Stage names under the bars stay clear of their neighbours: a name of two words takes two lines, and
// where one word is still wider than its bar's place all names are printed a little smaller.
function fitExportCategoryLabels(exportConfig, width, scale) {
  const ticks = exportConfig.options.scales?.x?.ticks;
  const labels = exportConfig.data?.labels ?? [];
  if (exportConfig.type !== 'bar' || exportConfig.options.indexAxis === 'y' || !ticks || !labels.length
    || labels.some((label) => typeof label !== 'string')) return;
  const ctx = document.createElement('canvas').getContext('2d');
  const size = EXPORT_TYPOGRAPHY.axisX * scale;
  ctx.font = `600 ${size}px ${chartTokens().font}`;
  // The value axis takes a little of the width as well.
  const place = (width - (EXPORT_PADDING.left + EXPORT_PADDING.right + 60) * scale) / labels.length - 8 * scale;
  const widest = (lines) => Math.max(...lines.map((line) => ctx.measureText(line).width));
  exportConfig.data.labels = labels.map((label) => (widest([label]) > place && label.includes(' ') ? label.split(' ') : label));
  const needed = Math.max(...exportConfig.data.labels.map((label) => widest([].concat(label))));
  if (needed > place) ticks.font = { ...ticks.font, size: Math.max(size * 0.7, (size * place) / needed) };
}

function exportChartAsPngFullHd(chart, opts = {}) {
  const width = opts.width ?? EXPORT_PROFILE.width;
  const height = opts.height ?? EXPORT_PROFILE.height;
  const dpr = opts.dpr ?? EXPORT_PROFILE.dpr;
  const scale = dpr;
  const title = opts.title ?? '';
  const meta = opts.meta ?? '';
  const contextLine = opts.contextLine ?? '';
  const branding = opts.branding ?? '';
  const backgroundColor = (opts.backgroundColor ?? getCssVar('--pm-card', '')) || chartTokens().card;

  const hiResWidth = width * dpr;
  const hiResHeight = height * dpr;
  const offscreen = document.createElement('canvas');
  offscreen.width = hiResWidth;
  offscreen.height = hiResHeight;
  offscreen.style.width = `${width}px`;
  offscreen.style.height = `${height}px`;

  const exportConfig = {
    type: chart.config.type,
    data: cloneForExport(chart.config.data),
    options: cloneForExport(chart.config.options),
    plugins: Array.isArray(chart.config.plugins) ? [...chart.config.plugins] : []
  };
  // A series switched off with its legend chip stays off in the picture.
  (exportConfig.data?.datasets ?? []).forEach((dataset, index) => {
    if (!chart.isDatasetVisible(index)) dataset.hidden = true;
  });

  // SECTION: Export theme overrides
  applyExportChartOverrides(exportConfig, dpr);
  // END SECTION

  exportConfig.plugins.push({
    id: 'exportBackgroundFill',
    beforeDraw(c) {
      const ctx = c.ctx;
      ctx.save();
      ctx.globalCompositeOperation = 'destination-over';
      ctx.fillStyle = backgroundColor;
      ctx.fillRect(0, 0, c.width, c.height);
      ctx.restore();
    }
  });

  exportConfig.plugins.push(
    createExportHeaderFooterPlugin({
      title,
      meta,
      contextLine,
      timestamp: formatExportTimestamp(),
      branding,
      scale
    })
  );

  fitExportCategoryLabels(exportConfig, hiResWidth, scale);
  const exportChart = new Chart(offscreen.getContext('2d'), exportConfig);
  const finalCanvas = document.createElement('canvas');
  finalCanvas.width = width;
  finalCanvas.height = height;
  const finalCtx = finalCanvas.getContext('2d');
  finalCtx.drawImage(offscreen, 0, 0, width, height);
  const dataUrl = finalCanvas.toDataURL('image/png', 1.0);

  exportChart.destroy();
  return dataUrl;
}

// Card metas end with how to use the chart on the page ("click a bar to see its projects below");
// a picture has nothing to click, so those clauses are left out of its caption.
function exportCaption(text) {
  return String(text ?? '')
    .replace(/\s+/g, ' ')
    .replace(/;\s*click\b[^.]*\.?/gi, '.')
    .replace(/(^|[.!?])\s*click\b[^.]*\.?/gi, '$1')
    .trim();
}

// What the picture shows: the mode as the switcher names it, the card's toggles (Median,
// By cost band) and its filters (Parent category: DCD Projects). A card without filters of its
// own takes the panel's (the ARPP year chip sits on the first card but sets the whole mode).
function exportContextLine(card) {
  const mode = document.querySelector('[data-analytics-modes] [aria-current="page"] [data-mode-label]')?.textContent?.trim();
  const toggles = card
    ? [...card.querySelectorAll('.analytics-seg [aria-pressed="true"]')].map((button) => button.textContent.trim())
    : [];
  const filterScope = card?.querySelector('.analytics-filter') ? card : card?.closest('.analytics-panel');
  const filters = filterScope
    ? [...filterScope.querySelectorAll('.analytics-filter')]
      .map((filter) => [filter.querySelector('span')?.textContent?.trim(), filter.querySelector('b')?.textContent?.trim()])
      .filter(([name, value]) => name && value)
      .map(([name, value]) => `${name}: ${value}`)
    : [];
  // What was switched off with the legend chips is missing from the picture: say so.
  const off = [...(card?.querySelectorAll('.pm-chart-legend__chip[aria-pressed="false"] span:not(.pm-chart-legend__swatch)') ?? [])]
    .map((name) => name.textContent.trim()).filter(Boolean);
  if (off.length) filters.push(`Without ${off.join(' and ')}`);
  return [mode ? `Analytics · ${mode}` : 'Analytics', ...toggles, ...filters].filter(Boolean).join(' · ');
}

function triggerDownload(dataUrl, filenameBase) {
  const today = new Date().toISOString().slice(0, 10);
  const link = document.createElement('a');
  link.href = dataUrl;
  link.download = `${filenameBase}-${today}.png`;
  document.body.appendChild(link);
  link.click();
  link.remove();
}

function initAnalyticsChartDownloads() {
  const buttons = document.querySelectorAll('[data-chart-download-target]');
  if (!buttons.length) {
    return;
  }

  buttons.forEach((btn) => {
    const targetId = btn.dataset.chartDownloadTarget;
    const canvas = targetId ? document.getElementById(targetId) : null;

    if (!canvas) {
      btn.disabled = true;
      return;
    }

    const chartInstance = Chart.getChart(canvas);
    btn.disabled = !chartInstance;

    btn.addEventListener('click', () => {
      const chart = Chart.getChart(canvas);
      if (!chart) {
        return;
      }

      const card = btn.closest('.analytics-card');
      const titleEl = card ? card.querySelector('.analytics-card__title') : null;
      const metaEl = card ? card.querySelector('.analytics-card__meta') : null;
      const titleText = titleEl ? titleEl.textContent.trim() : 'chart';
      const metaText = exportCaption(metaEl ? metaEl.textContent : '');
      const contextLine = exportContextLine(card);
      const filenameBase = sanitizeFilename(titleText);

      const png = exportChartAsPngFullHd(chart, {
        width: 1920,
        height: 1080,
        dpr: 2,
        title: titleText,
        meta: metaText,
        contextLine,
        branding: 'PRISM ERP'
      });
      triggerDownload(png, filenameBase);
    });
  });
}
// END SECTION
