const CHUNK = 8;

let W, H, n, id, y0, y1, bufs, ctrl, epoch, chunks;

self.onmessage = e => {
  const d = e.data;
  if (d.cmd === 'init') {
    W = d.W;
    H = d.H;
    n = d.n;
    id = d.id;
    epoch = d.epoch;
    y0 = Math.floor(H * id / n);
    y1 = Math.floor(H * (id + 1) / n);
    chunks = Math.ceil(H / CHUNK);
    bufs = [new Uint8Array(d.sab, 0, W * H), new Uint8Array(d.sab, W * H, W * H)];
    ctrl = new Int32Array(d.ctrl);
  } else if (d.cmd === 'run') {
    let c = d.cur;
    let compute = 0, wait = 0, rows = 0;
    for (let s = 0; s < d.steps; s++) {
      const t0 = performance.now();
      if (d.dynamic) {
        for (;;) {
          const k = Atomics.add(ctrl, 2, 1);
          if (k >= chunks) break;
          const a = k * CHUNK;
          const b = Math.min(H, a + CHUNK);
          step(bufs[c], bufs[c ^ 1], a, b, d.birth, d.survive);
          rows += b - a;
        }
      } else {
        step(bufs[c], bufs[c ^ 1], y0, y1, d.birth, d.survive);
        rows += y1 - y0;
      }
      const t1 = performance.now();
      barrier();
      compute += t1 - t0;
      wait += performance.now() - t1;
      c ^= 1;
    }
    self.postMessage({ epoch, id, compute, wait, rows });
  }
};

function barrier() {
  const g = Atomics.load(ctrl, 1);
  if (Atomics.add(ctrl, 0, 1) === n - 1) {
    Atomics.store(ctrl, 0, 0);
    Atomics.store(ctrl, 2, 0);
    Atomics.add(ctrl, 1, 1);
    Atomics.notify(ctrl, 1);
  } else {
    while (Atomics.load(ctrl, 1) === g) Atomics.wait(ctrl, 1, g);
  }
}

function step(src, dst, from, to, birth, survive) {
  for (let y = from; y < to; y++) {
    const r = y * W;
    const u = ((y + H - 1) % H) * W;
    const dn = ((y + 1) % H) * W;
    for (let x = 0; x < W; x++) {
      const xl = x === 0 ? W - 1 : x - 1;
      const xr = x === W - 1 ? 0 : x + 1;
      const c =
        src[u + xl] + src[u + x] + src[u + xr] +
        src[r + xl] + src[r + xr] +
        src[dn + xl] + src[dn + x] + src[dn + xr];
      dst[r + x] = src[r + x] ? (survive >> c) & 1 : (birth >> c) & 1;
    }
  }
}