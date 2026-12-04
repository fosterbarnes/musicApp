// Screenshot stack: each click sends the front layer to the back and moves the others forward.
(() => {
  const stack = document.querySelector('.shots-stack');
  if (!stack) return;

  const shots = [...stack.querySelectorAll('.shot')];
  const backPos = String(shots.length - 1);
  const reducedMotion = matchMedia('(prefers-reduced-motion: reduce)');
  let busy = false;

  Promise.all(shots.map((img) => img.decode().catch(() => {}))).then(() => {
    stack.classList.add('is-ready');
  });

  stack.addEventListener('click', () => {
    if (busy) return;
    const front = shots.find((img) => img.dataset.pos === '0');
    for (const img of shots) {
      if (img !== front) img.dataset.pos = String(Number(img.dataset.pos) - 1);
    }

    if (reducedMotion.matches) {
      front.dataset.pos = backPos;
      return;
    }

    busy = true;
    delete front.dataset.pos;
    front.classList.add('is-leaving');
    front.addEventListener('animationend', () => {
      front.classList.remove('is-leaving');
      front.dataset.pos = backPos;
      busy = false;
    }, { once: true });
  });
})();
