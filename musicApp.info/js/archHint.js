// "Not sure which one?": guesses the visitor's CPU and, on hover or focus, draws an arrow
// from the hint to that download. Clicking the hint moves focus to the download.
(() => {
  const area = document.querySelector('.dl-area');
  const hint = area?.querySelector('.arch-hint');
  if (!hint) return;

  const grid = area.querySelector('.downloads');
  const line = area.querySelector('.arrow-line');
  const head = area.querySelector('.arrow-head');
  const buttons = [...grid.querySelectorAll('.home-download-btn')];
  const GAP = 6;
  const CORNER = 10;
  const HEAD = 6;
  let target = null;

  // Only Chromium browsers report the real CPU. Firefox, Safari and non-Windows get x64,
  // which also runs on Windows 11 ARM through emulation.
  async function guessArch() {
    try {
      const ua = await navigator.userAgentData?.getHighEntropyValues(['architecture', 'bitness']);
      if (ua?.platform !== 'Windows') return 'x64';
      if (ua.architecture === 'arm') return 'arm64';
      if (ua.architecture === 'x86' && ua.bitness === '32') return 'x86';
    } catch {}
    return 'x64';
  }

  function setTarget(arch) {
    target?.classList.remove('is-suggested');
    target = buttons.find((b) => b.dataset.arch === arch);
    target.classList.add('is-suggested');
    draw();
  }

  const n = (v) => Math.round(v * 10) / 10;

  function draw() {
    const box = area.getBoundingClientRect();
    const rect = (el) => {
      const r = el.getBoundingClientRect();
      return { l: r.left - box.left, r: r.right - box.left, t: r.top - box.top, b: r.bottom - box.top };
    };
    const h = rect(hint);
    const t = rect(target);
    const g = rect(grid);
    const hy = (h.t + h.b) / 2;
    const tx = (t.l + t.r) / 2;
    let d;
    let end;
    let dir;

    if (t.b >= g.b - 1) {
      // Bottom row: run sideways out of the text, then curve up into the button
      end = [tx, t.b + GAP];
      dir = [0, -1];
      if (tx > h.l - 12 && tx < h.r + 12) {
        d = `M${n(tx)} ${n(h.t - GAP)}V${n(end[1])}`;
      } else {
        const sx = tx < h.l ? h.l - GAP : h.r + GAP;
        d = `M${n(sx)} ${n(hy)}Q${n(tx)} ${n(hy)} ${n(tx)} ${n(end[1])}`;
      }
    } else {
      // Upper row: go around the outside of the grid and come in from the side
      const left = tx < g.l + (g.r - g.l) / 2;
      const s = left ? -1 : 1;
      const room = left ? box.left + g.l : document.documentElement.clientWidth - box.left - g.r;
      const lane = Math.max(8, Math.min(20, room - 4));
      const lx = left ? g.l - lane : g.r + lane;
      const sx = left ? h.l - GAP : h.r + GAP;
      const ty = (t.t + t.b) / 2;
      end = [left ? t.l - GAP : t.r + GAP, ty];
      dir = [-s, 0];
      d = `M${n(sx)} ${n(hy)}H${n(lx - s * CORNER)}Q${n(lx)} ${n(hy)} ${n(lx)} ${n(hy - CORNER)}`
        + `V${n(ty + CORNER)}Q${n(lx)} ${n(ty)} ${n(lx - s * CORNER)} ${n(ty)}H${n(end[0])}`;
    }

    const [ex, ey] = end;
    const [dx, dy] = dir;
    const w = HEAD * 0.8;
    line.setAttribute('d', d);
    head.setAttribute('d', `M${n(ex - dx * HEAD - dy * w)} ${n(ey - dy * HEAD + dx * w)}`
      + `L${n(ex)} ${n(ey)}L${n(ex - dx * HEAD + dy * w)} ${n(ey - dy * HEAD - dx * w)}`);
  }

  setTarget('x64');
  guessArch().then(setTarget);
  hint.addEventListener('pointerenter', draw);
  hint.addEventListener('focus', draw);
  hint.addEventListener('click', () => target.focus());
  addEventListener('resize', draw);
})();
