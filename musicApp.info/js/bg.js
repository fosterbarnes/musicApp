// Page background: a faint light from above (sheen) and slightly darker edges (vignette).
// Drawn per device pixel with dithering: a CSS gradient this dark has only a few 8-bit steps,
// so it shows bands. Each pixel gets up to +-1 step of random offset before rounding, which
// spreads those steps into noise too fine to see.
(() => {
  const BASE = [19, 19, 19];
  const SHEEN = [7, 6, 10]; // added at the very top, gone by SHEEN_END of the height
  const SHEEN_END = 0.55;
  const VIGNETTE = 0.3; // darkening at the far corners
  const smooth = (a, b, x) => {
    const t = Math.min(Math.max((x - a) / (b - a), 0), 1);
    return t * t * (3 - 2 * t);
  };

  const canvas = document.createElement('canvas');
  canvas.className = 'bg-canvas';
  canvas.setAttribute('aria-hidden', 'true');
  const ctx = canvas.getContext('2d', { alpha: false });
  // Triangular noise in -1..1, made once and read with a wrapping index. Its length is prime so
  // the pattern never lines up with the rows into visible stripes.
  const NOISE = new Float32Array(65521);
  for (let i = 0; i < NOISE.length; i++) NOISE[i] = Math.random() + Math.random() - 1;

  const draw = () => {
    const w = Math.round(innerWidth * devicePixelRatio);
    const h = Math.round(innerHeight * devicePixelRatio);
    if (canvas.width === w && canvas.height === h) return;
    canvas.width = w;
    canvas.height = h;
    const img = ctx.createImageData(w, h);
    const px = img.data;
    const dx2 = new Float32Array(w);
    for (let x = 0; x < w; x++) dx2[x] = ((x / w - 0.5) / 0.9) ** 2;
    let n = 0;
    const next = () => (n = n + 1 === NOISE.length ? 0 : n + 1);
    for (let y = 0, i = 0; y < h; y++) {
      const sheen = 1 - smooth(0, SHEEN_END, y / h);
      const [r, g, b] = BASE.map((v, c) => v + SHEEN[c] * sheen);
      const dy2 = ((y / h - 0.4) / 0.85) ** 2;
      for (let x = 0; x < w; x++, i += 4) {
        const keep = 1 - VIGNETTE * smooth(0.55, 1, Math.sqrt(dx2[x] + dy2));
        px[i] = r * keep + NOISE[next()];
        px[i + 1] = g * keep + NOISE[next()];
        px[i + 2] = b * keep + NOISE[next()];
        px[i + 3] = 255;
      }
    }
    ctx.putImageData(img, 0, 0);
  };

  // While a resize is in progress the canvas just stretches; it redraws once it settles.
  let timer;
  addEventListener('resize', () => {
    clearTimeout(timer);
    timer = setTimeout(draw, 150);
  });
  draw();
  document.body.prepend(canvas);
  document.documentElement.classList.add('bg-ready');
})();
