const $ = id => document.getElementById(id);
const canvas = $('c');
const ctx = canvas.getContext('2d');

const PRESETS = [
  ['Game of Life', 'B3/S23'],
  ['HighLife', 'B36/S23'],
  ['Day & Night', 'B3678/S34678'],
  ['Seeds', 'B2/S'],
  ['Maze', 'B3/S12345'],
  ['Replicator', 'B1357/S1357'],
  ['Diamoeba', 'B35678/S5678'],
  ['2x2', 'B36/S125'],
  ['Morley', 'B368/S245'],
  ['Anneal', 'B4678/S35678']
];
const SIZES = [128, 256, 512, 1024, 2048];
const ALIVE = 0xff5f3a1f;
const DEAD = 0xffe6eff2;
const CORES = Math.max(1, navigator.hardwareConcurrency || 4);
const MAX_THREADS = Math.max(CORES, 8);
const BENCH = {
  size: 2048,
  steps: 32,
  warmup: 3,
  runs: 10,
  seed: 20261202,
  density: 0.3,
  rule: 'B3/S23',
  plans: {
    quick: { threads: [1, 2, 4, 8], modes: [false] },
    full: { threads: [1, 2, 3, 4, 5, 6, 7, 8], modes: [false, true] }
  }
};
const MODE_NAME = { false: 'statyczny', true: 'dynamiczny' };
const supported = typeof SharedArrayBuffer !== 'undefined' && self.crossOriginIsolated;

let W = 512, H = 512;
let bufs = null;
let workers = [];
let epoch = 0;
let cur = 0;
let gen = 0;
let running = false;
let busy = false;
let pending = 0;
let batchSteps = 0;
let batchStart = 0;
let batchStats = [];
let lastBatchMs = 0;
let rateGen = 0, rateT = performance.now(), rate = 0;
let rule = parseRule('B3/S23');
let dynamic = false;
let img, px;
let benchmarking = false;
let benchResolve = null;
const paints = [];
const queue = [];

function parseRule(s) {
  const m = /^\s*B([0-8]*)\s*\/\s*S([0-8]*)\s*$/i.exec(s);
  if (!m) return null;
  let birth = 0, survive = 0;
  for (const ch of m[1]) birth |= 1 << +ch;
  for (const ch of m[2]) survive |= 1 << +ch;
  return { birth, survive };
}

function threadWord(n) {
  if (n === 1) return 'wątek';
  const d = n % 10, t = n % 100;
  return d >= 2 && d <= 4 && (t < 12 || t > 14) ? 'wątki' : 'wątków';
}

function browserName() {
  const ua = navigator.userAgent;
  if (/Firefox\//.test(ua)) return 'Firefox (Gecko)';
  if (/Edg\//.test(ua)) return 'Edge (Chromium)';
  if (/OPR\//.test(ua)) return 'Opera (Chromium)';
  if (/Chrome\//.test(ua)) return 'Chrome (Chromium)';
  if (/Safari\//.test(ua)) return 'Safari (WebKit)';
  return 'Nieznana';
}

function mulberry32(a) {
  return () => {
    a = (a + 0x6d2b79f5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function fmt(v, digits) {
  return v.toFixed(digits).replace('.', ',');
}

function el(tag, text, cls) {
  const e = document.createElement(tag);
  if (text !== undefined) e.textContent = text;
  if (cls) e.className = cls;
  return e;
}

function setup(size, threads) {
  const old = bufs && W === size ? bufs[cur].slice() : null;
  for (const w of workers) w.terminate();
  workers = [];
  epoch++;
  busy = false;
  pending = 0;
  W = H = size;
  const sab = new SharedArrayBuffer(W * H * 2);
  bufs = [new Uint8Array(sab, 0, W * H), new Uint8Array(sab, W * H, W * H)];
  cur = 0;
  if (old) bufs[0].set(old);
  const ctrl = new SharedArrayBuffer(16);
  const n = Math.min(threads, H);
  const myEpoch = epoch;
  for (let i = 0; i < n; i++) {
    const w = new Worker('worker.js');
    w.onmessage = e => { if (e.data.epoch === myEpoch) onDone(e.data); };
    w.onerror = e => console.error(e);
    w.postMessage({ cmd: 'init', sab, ctrl, W, H, n, id: i, epoch: myEpoch });
    workers.push(w);
  }
  canvas.width = W;
  canvas.height = H;
  img = ctx.createImageData(W, H);
  px = new Uint32Array(img.data.buffer);
  flush();
  render();
  updateStats();
  if (running) schedule();
}

function dispatch(steps) {
  flush();
  busy = true;
  pending = workers.length;
  batchSteps = steps;
  batchStats = new Array(workers.length);
  batchStart = performance.now();
  for (const w of workers) {
    w.postMessage({ cmd: 'run', cur, steps, birth: rule.birth, survive: rule.survive, dynamic });
  }
}

function onDone(data) {
  batchStats[data.id] = data;
  if (--pending > 0) return;
  lastBatchMs = performance.now() - batchStart;
  cur ^= batchSteps & 1;
  gen += batchSteps;
  busy = false;
  if (benchResolve) {
    const resolve = benchResolve;
    benchResolve = null;
    render();
    resolve({ ms: lastBatchMs, stats: batchStats });
    return;
  }
  flush();
  render();
  updateStats();
  if (running) schedule();
}

function schedule() {
  requestAnimationFrame(() => {
    if (running && !busy && !benchmarking) dispatch(+$('spf').value);
  });
}

function runBatch(steps) {
  return new Promise(resolve => {
    benchResolve = resolve;
    dispatch(steps);
  });
}

function nextFrame() {
  return new Promise(resolve => requestAnimationFrame(() => resolve()));
}

async function waitIdle() {
  while (busy) await nextFrame();
}

function whenIdle(fn) {
  queue.push(fn);
  if (!busy) {
    flush();
    render();
    updateStats();
  }
}

function flush() {
  applyPaints();
  while (queue.length) queue.shift()();
}

function render() {
  const src = bufs[cur];
  for (let i = 0; i < src.length; i++) px[i] = src[i] ? ALIVE : DEAD;
  ctx.putImageData(img, 0, 0);
}

function updateStats() {
  const now = performance.now();
  if (now - rateT >= 500) {
    rate = (gen - rateGen) * 1000 / (now - rateT);
    rateGen = gen;
    rateT = now;
  }
  let alive = 0;
  const src = bufs[cur];
  for (let i = 0; i < src.length; i++) alive += src[i];
  $('gen').textContent = gen.toLocaleString('pl-PL');
  $('rate').textContent = running ? Math.round(rate).toLocaleString('pl-PL') : '0';
  $('ms').textContent = lastBatchMs.toFixed(2);
  $('alive').textContent = alive.toLocaleString('pl-PL');
  $('nthreads').textContent = workers.length;
  $('cores').textContent = CORES;
}

function randomize() {
  const d = +$('density').value / 100;
  whenIdle(() => {
    const g = bufs[cur];
    for (let i = 0; i < g.length; i++) g[i] = Math.random() < d ? 1 : 0;
    gen = 0;
  });
}

function seedGrid(seed, density) {
  const rnd = mulberry32(seed);
  const g = bufs[cur];
  for (let i = 0; i < g.length; i++) g[i] = rnd() < density ? 1 : 0;
  gen = 0;
}

function clearGrid() {
  whenIdle(() => {
    bufs[cur].fill(0);
    gen = 0;
  });
}

function setRunning(v) {
  running = v;
  $('play').textContent = running ? 'Zatrzymaj' : 'Uruchom';
  $('play').classList.toggle('on', running);
  $('step').disabled = running;
  if (running) {
    rateGen = gen;
    rateT = performance.now();
    if (!busy) dispatch(+$('spf').value);
  } else {
    updateStats();
  }
}

function setLocked(v) {
  document.querySelectorAll('.panel button, .panel input, .panel select').forEach(e => { e.disabled = v; });
  if (!v) $('step').disabled = running;
}

function summarize(times) {
  const s = [...times].sort((a, b) => a - b);
  const m = s.length >> 1;
  const median = s.length % 2 ? s[m] : (s[m - 1] + s[m]) / 2;
  return { median, min: s[0], max: s[s.length - 1] };
}

async function measure(threads, mode, status) {
  dynamic = mode;
  setup(BENCH.size, threads);
  seedGrid(BENCH.seed, BENCH.density);
  render();
  updateStats();
  const times = [];
  const perThread = Array.from({ length: threads }, (_, i) => ({ id: i, compute: 0, wait: 0, rows: 0 }));
  const total = BENCH.warmup + BENCH.runs;
  for (let i = 0; i < total; i++) {
    const phase = i < BENCH.warmup
      ? `rozgrzewka ${i + 1}/${BENCH.warmup}`
      : `pomiar ${i - BENCH.warmup + 1}/${BENCH.runs}`;
    status(`${threads} ${threadWord(threads)}, podział ${MODE_NAME[mode]}: ${phase}`);
    const { ms, stats } = await runBatch(BENCH.steps);
    if (i >= BENCH.warmup) {
      times.push(ms);
      for (const s of stats) {
        perThread[s.id].compute += s.compute / BENCH.runs;
        perThread[s.id].wait += s.wait / BENCH.runs;
        perThread[s.id].rows += s.rows;
      }
    }
    updateStats();
    await nextFrame();
  }
  const allRows = perThread.reduce((a, t) => a + t.rows, 0);
  for (const t of perThread) t.share = allRows ? t.rows / allRows : 0;
  return { threads, dynamic: mode, ...summarize(times), perThread };
}

async function benchmark() {
  if (benchmarking) return;
  if (running) setRunning(false);
  benchmarking = true;
  setLocked(true);
  await waitIdle();
  const prevRule = rule;
  const prevDynamic = dynamic;
  const prevSize = +$('size').value;
  const prevThreads = +$('threads').value;
  const plan = BENCH.plans[$('benchPlan').value] || BENCH.plans.quick;
  const statusEl = $('benchStatus');
  const status = text => { statusEl.textContent = text; };
  const rows = [];
  let failed = null;
  rule = parseRule(BENCH.rule);
  try {
    for (const t of plan.threads) {
      for (const mode of plan.modes) {
        rows.push(await measure(t, mode, status));
      }
    }
  } catch (e) {
    failed = e;
    console.error(e);
  } finally {
    rule = prevRule;
    dynamic = prevDynamic;
    setup(prevSize, prevThreads);
    if (prevSize !== BENCH.size) randomize();
    benchmarking = false;
    setLocked(false);
  }
  if (failed || rows.length === 0) {
    status('Pomiar się nie udał. Szczegóły są w konsoli przeglądarki.');
    return;
  }
  showResults(rows, plan);
}

function showResults(rows, plan) {
  const name = $('benchName').value.trim() || browserName();
  const base = rows.find(r => r.threads === 1 && !r.dynamic) || rows[0];
  for (const r of rows) {
    r.speedup = base.median / r.median;
    r.efficiency = r.speedup / r.threads;
  }
  const both = plan.modes.length > 1;
  const find = (t, mode) => rows.find(r => r.threads === t && r.dynamic === mode);

  const head = $('benchHead');
  const headRow = el('tr');
  const cols = both
    ? ['Wątki', 'Stat. [ms]', 'Dyn. [ms]', 'Stat.', 'Dyn.']
    : ['Wątki', 'Mediana [ms]', 'Przyspieszenie', 'Efektywność'];
  for (const c of cols) headRow.append(el('th', c));
  head.replaceChildren(headRow);

  const body = $('benchBody');
  body.replaceChildren(...plan.threads.map(t => {
    const tr = el('tr');
    const s = find(t, false), d = find(t, true);
    const cells = both
      ? [t, fmt(s.median, 1), fmt(d.median, 1), `${fmt(s.speedup, 2)}×`, `${fmt(d.speedup, 2)}×`]
      : [t, fmt(s.median, 1), `${fmt(s.speedup, 2)}×`, `${Math.round(s.efficiency * 100)}%`];
    for (const v of cells) tr.append(el('td', String(v)));
    return tr;
  }));
  $('benchTable').hidden = false;

  const details = $('threadDetails');
  const maxT = Math.max(...plan.threads);
  details.replaceChildren(...plan.modes.map(mode => {
    const r = find(maxT, mode);
    const box = el('div');
    box.append(el('h3', `${maxT} ${threadWord(maxT)}, podział ${MODE_NAME[mode]}: średnio na partię`));
    const table = el('table', undefined, 'results');
    const hr = el('tr');
    for (const c of ['Wątek', 'Liczy [ms]', 'Czeka [ms]', 'Wiersze', '']) hr.append(el('th', c));
    const thead = el('thead');
    thead.append(hr);
    const tbody = el('tbody');
    for (const t of r.perThread) {
      const tr = el('tr');
      for (const v of [t.id + 1, fmt(t.compute, 1), fmt(t.wait, 1), `${Math.round(t.share * 100)}%`]) tr.append(el('td', String(v)));
      const td = el('td');
      const bar = el('div', undefined, 'bar');
      const sum = t.compute + t.wait || 1;
      const b1 = el('span', undefined, 'busy');
      b1.style.width = `${(t.compute / sum) * 100}%`;
      const b2 = el('span', undefined, 'idle');
      b2.style.width = `${(t.wait / sum) * 100}%`;
      bar.append(b1, b2);
      td.append(bar);
      tr.append(td);
      tbody.append(tr);
    }
    table.append(thead, tbody);
    box.append(table);
    return box;
  }));
  if (plan.modes.length) {
    details.append(el('p', 'Pasek: ciemny to liczenie, żółty to czekanie na barierze.', 'hint'));
  }

  const lines = [
    `Przeglądarka: ${name}`,
    `Rdzenie wg przeglądarki: ${CORES}`,
    `User agent: ${navigator.userAgent}`,
    `Siatka: ${BENCH.size} × ${BENCH.size}, ${BENCH.steps} pokolenia na partię, rozgrzewka ${BENCH.warmup}, pomiarów ${BENCH.runs}`,
    '',
    ['Podział', 'Wątki', 'Mediana [ms]', 'Min [ms]', 'Max [ms]', 'Przyspieszenie', 'Efektywność'].join('\t'),
    ...rows.map(r => [
      MODE_NAME[r.dynamic],
      r.threads,
      fmt(r.median, 1),
      fmt(r.min, 1),
      fmt(r.max, 1),
      fmt(r.speedup, 2),
      `${Math.round(r.efficiency * 100)}%`
    ].join('\t')),
    '',
    'Wątki osobno, średnio na partię',
    ['Podział', 'Wątki', 'Wątek', 'Liczenie [ms]', 'Czekanie [ms]', 'Udział wierszy'].join('\t'),
    ...rows.flatMap(r => r.perThread.map(t => [
      MODE_NAME[r.dynamic],
      r.threads,
      t.id + 1,
      fmt(t.compute, 1),
      fmt(t.wait, 1),
      `${fmt(t.share * 100, 1)}%`
    ].join('\t')))
  ];
  $('benchText').value = lines.join('\n');
  $('copy').hidden = false;
  $('benchStatus').textContent = `Gotowe: ${name}. Skopiuj wyniki przyciskiem poniżej.`;
}

async function copyResults() {
  const text = $('benchText').value;
  const btn = $('copy');
  try {
    await navigator.clipboard.writeText(text);
    btn.textContent = 'Skopiowano';
    setTimeout(() => { btn.textContent = 'Kopiuj wyniki'; }, 1500);
  } catch {
    const ta = $('benchText');
    ta.hidden = false;
    ta.focus();
    ta.select();
    $('benchStatus').textContent = 'Nie udało się skopiować automatycznie. Zaznaczyłem wyniki, skopiuj je skrótem klawiszowym.';
  }
}

function cellAt(e) {
  const r = canvas.getBoundingClientRect();
  return {
    x: Math.floor((e.clientX - r.left) / r.width * W),
    y: Math.floor((e.clientY - r.top) / r.height * H)
  };
}

function paintLine(a, b, v) {
  const dx = b.x - a.x, dy = b.y - a.y;
  const n = Math.max(Math.abs(dx), Math.abs(dy), 1);
  for (let i = 0; i <= n; i++) {
    paints.push(Math.round(a.x + dx * i / n), Math.round(a.y + dy * i / n), v);
  }
  if (!busy) {
    applyPaints();
    render();
  }
}

function applyPaints() {
  if (!paints.length || !bufs) return;
  const g = bufs[cur];
  const r = +$('brush').value;
  for (let i = 0; i < paints.length; i += 3) {
    const cx = paints[i], cy = paints[i + 1], v = paints[i + 2];
    for (let dy = -r; dy <= r; dy++) {
      for (let dx = -r; dx <= r; dx++) {
        if (dx * dx + dy * dy > r * r + r) continue;
        const x = (((cx + dx) % W) + W) % W;
        const y = (((cy + dy) % H) + H) % H;
        g[y * W + x] = v;
      }
    }
  }
  paints.length = 0;
}

function init() {
  const preset = $('preset');
  PRESETS.forEach(([name, r]) => preset.add(new Option(`${name} (${r})`, r)));
  const sizeSel = $('size');
  SIZES.forEach(s => sizeSel.add(new Option(`${s} × ${s}`, s)));
  sizeSel.value = 512;
  const thr = $('threads');
  for (let i = 1; i <= MAX_THREADS; i++) thr.add(new Option(`${i} ${threadWord(i)}`, i));
  thr.value = CORES;
  $('benchName').value = browserName();
  $('cores').textContent = CORES;

  const showRange = (id, format) => {
    const e = $(id), out = $(id + 'v');
    const upd = () => { out.textContent = format(+e.value); };
    e.addEventListener('input', upd);
    upd();
  };
  showRange('spf', v => v);
  showRange('density', v => `${v}%`);
  showRange('brush', v => v === 0 ? '1 px' : `r = ${v}`);

  if (!supported) {
    $('warn').hidden = false;
    document.querySelectorAll('.panel button, .panel input, .panel select').forEach(e => { e.disabled = true; });
    return;
  }

  $('play').addEventListener('click', () => setRunning(!running));
  $('step').addEventListener('click', () => { if (!running && !busy) dispatch(1); });
  $('random').addEventListener('click', randomize);
  $('clear').addEventListener('click', clearGrid);
  $('bench').addEventListener('click', benchmark);
  $('copy').addEventListener('click', copyResults);
  $('split').addEventListener('change', e => { dynamic = e.target.value === 'dynamic'; });
  $('rule').addEventListener('input', e => {
    const p = parseRule(e.target.value);
    e.target.classList.toggle('invalid', !p);
    if (p) rule = p;
    const match = PRESETS.find(([, r]) => r.toUpperCase() === e.target.value.trim().toUpperCase());
    preset.value = match ? match[1] : '';
  });
  preset.addEventListener('change', () => {
    if (!preset.value) return;
    $('rule').value = preset.value;
    $('rule').dispatchEvent(new Event('input'));
  });
  sizeSel.addEventListener('change', () => {
    setup(+sizeSel.value, +thr.value);
    randomize();
  });
  thr.addEventListener('change', () => setup(+sizeSel.value, +thr.value));

  let drawing = false, value = 1, last = null;
  canvas.addEventListener('contextmenu', e => e.preventDefault());
  canvas.addEventListener('pointerdown', e => {
    if (benchmarking) return;
    drawing = true;
    value = e.button === 2 || e.shiftKey ? 0 : 1;
    canvas.setPointerCapture(e.pointerId);
    last = cellAt(e);
    paintLine(last, last, value);
  });
  canvas.addEventListener('pointermove', e => {
    if (!drawing || benchmarking) return;
    const p = cellAt(e);
    paintLine(last, p, value);
    last = p;
  });
  const stop = () => { drawing = false; last = null; };
  canvas.addEventListener('pointerup', stop);
  canvas.addEventListener('pointercancel', stop);

  document.addEventListener('keydown', e => {
    if (benchmarking) return;
    if (e.target.matches('input[type=text], select, textarea')) return;
    if (e.code === 'Space') { e.preventDefault(); setRunning(!running); }
    else if (e.key === 'n' || e.key === 'N') { if (!running && !busy) dispatch(1); }
    else if (e.key === 'r' || e.key === 'R') randomize();
    else if (e.key === 'c' || e.key === 'C') clearGrid();
  });

  preset.value = 'B3/S23';
  setup(512, CORES);
  randomize();
}

init();