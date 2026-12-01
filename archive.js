const film = document.querySelector('.film');
const video = film.querySelector('video');
const filmTitle = film.querySelector('h2');
const titles = {
  1: 'Season 1 · The race to the Mun',
  2: 'Season 2 · The Jamestown Expansion',
};

if (typeof film.showModal === 'function') {
  for (const link of document.querySelectorAll('[data-film]')) {
    link.addEventListener('click', event => {
      if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
      event.preventDefault();
      const season = link.dataset.film;
      filmTitle.textContent = titles[season];
      video.poster = `assets/season-${season}.jpg`;
      video.src = link.href;
      film.showModal();
      video.play().catch(() => {
        // Native controls stay available when the browser requires a separate play gesture.
      });
    });
  }
  film.addEventListener('close', () => {
    video.pause();
    video.removeAttribute('src');
    video.load();
  });
}

const switcher = document.querySelector('.hangar-switch');
const buttons = [...switcher.querySelectorAll('button')];
const dossiers = [...document.querySelectorAll('[data-dossier]')];

function showCraft(id) {
  for (const button of buttons) {
    button.setAttribute('aria-pressed', String(button.dataset.craft === id));
  }
  for (const dossier of dossiers) dossier.hidden = dossier.id !== id;
}

switcher.addEventListener('click', event => {
  const button = event.target.closest('button[data-craft]');
  if (button) showCraft(button.dataset.craft);
});
showCraft(buttons[0].dataset.craft);
switcher.hidden = false;
