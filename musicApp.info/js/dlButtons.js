// Download buttons: replay the arrow's down-and-up dip on every click.
document.querySelectorAll('.home-download-btn .dl-icon').forEach((icon) => {
  icon.closest('a').addEventListener('click', () => {
    icon.classList.remove('is-dropping');
    void icon.offsetWidth; // restart the animation on quick repeat clicks
    icon.classList.add('is-dropping');
  });
  icon.addEventListener('animationend', () => icon.classList.remove('is-dropping'));
});
