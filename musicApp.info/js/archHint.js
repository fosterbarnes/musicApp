// "Not sure which one?": guesses the visitor's CPU and, on hover or focus, draws an arrow
// from the hint to that download. Clicking the hint moves focus to the download.
(() => {
  const area = document.querySelector('.dl-area');
  const hint = area?.querySelector('.arch-hint');
  if (!hint) return;

  const grid = area.querySelector('.downloads');
  const svg = area.querySelector('.arch-arrow');
  const line = area.querySelector('.arrow-line');
  const head = area.querySelector('.arrow-head');
  const buttons = [...grid.querySelectorAll('.home-download-btn')];
  const GAP = 6;
  const CORNER = 10;
  const HEAD = 6;
  const STROKE = 1.7;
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

  const n = (v) => Math.round(v * 100) / 100;

  // The path is straight runs joined by rounded corners, and the head always sits on a
  // straight run at least HEAD long. Coordinates snap to device pixels and the stroke is a
  // whole number of them, so the straight runs stay sharp at any zoom or display scale.
  function draw() {
    const box = area.getBoundingClientRect();
    const dpr = devicePixelRatio || 1;
    const px = Math.max(1, Math.round(STROKE * dpr));
    const half = (px % 2) / 2;
    const snapX = (v) => (Math.round((box.left + v) * dpr - half) + half) / dpr - box.left;
    const snapY = (v) => (Math.round((box.top + v) * dpr - half) + half) / dpr - box.top;
    svg.style.strokeWidth = `${px / dpr}px`;

    const rect = (el) => {
      const r = el.getBoundingClientRect();
      return { l: r.left - box.left, r: r.right - box.left, t: r.top - box.top, b: r.bottom - box.top };
    };
    const h = rect(hint);
    const t = rect(target);
    const g = rect(grid);
    const hy = snapY((h.t + h.b) / 2);
    const tx = snapX((t.l + t.r) / 2);
    let d;
    let end;
    let dir;

    if (t.b >= g.b - 1) {
      // Bottom row: straight out of the text, one corner, straight up into the button
      end = [tx, snapY(t.b + GAP)];
      dir = [0, -1];
      if (tx > h.l - 12 && tx < h.r + 12) {
        // Right above the text: straight up, with the gaps tightened to keep a shaft
        const gap = Math.min(GAP, (h.t - t.b - HEAD * 2) / 2);
        end[1] = snapY(t.b + gap);
        d = `M${n(tx)} ${n(snapY(h.t - gap))}V${n(end[1])}`;
      } else {
        const s = tx < h.l ? -1 : 1;
        const sx = snapX(s < 0 ? h.l - GAP : h.r + GAP);
        const r = Math.max(0, Math.min(CORNER, hy - end[1] - HEAD));
        d = `M${n(sx)} ${n(hy)}H${n(tx - s * r)}Q${n(tx)} ${n(hy)} ${n(tx)} ${n(hy - r)}V${n(end[1])}`;
      }
    } else {
      // Upper row: around the outside of the grid and in from the side. On narrow screens
      // the lane is tight, so the gap and corner give way before the straight run under the head.
      const left = tx < g.l + (g.r - g.l) / 2;
      const s = left ? -1 : 1;
      const room = left ? box.left + g.l : document.documentElement.clientWidth - box.left - g.r;
      const lane = Math.max(8, Math.min(20, room - 4));
      const gap = Math.max(2, Math.min(GAP, lane - HEAD - 4));
      const r = Math.max(0, Math.min(CORNER, lane - gap - HEAD));
      const lx = snapX(left ? g.l - lane : g.r + lane);
      const sx = snapX(left ? h.l - GAP : h.r + GAP);
      const ty = snapY((t.t + t.b) / 2);
      end = [snapX(left ? t.l - gap : t.r + gap), ty];
      dir = [-s, 0];
      d = `M${n(sx)} ${n(hy)}H${n(lx - s * CORNER)}Q${n(lx)} ${n(hy)} ${n(lx)} ${n(hy - CORNER)}`
        + `V${n(ty + r)}Q${n(lx)} ${n(ty)} ${n(lx - s * r)} ${n(ty)}H${n(end[0])}`;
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
