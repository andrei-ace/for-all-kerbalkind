const film = document.querySelector('.film');
const video = film.querySelector('video');
const filmTitle = film.querySelector('h2');
const videoDownload = film.querySelector('.film-file a');
const videoError = film.querySelector('[role="status"]');
const titles = {
  1: 'Season 1 · The race to the Mun',
  2: 'Season 2 · The Jamestown Expansion',
};

if (typeof film.showModal === 'function') {
  for (const link of document.querySelectorAll('[data-film]')) {
    link.addEventListener('click', event => {
      if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
      film.showModal();
      event.preventDefault();
      filmTitle.textContent = titles[link.dataset.film];
      videoError.hidden = true;
      videoDownload.href = link.href;
      video.poster = link.dataset.poster;
      video.src = link.href;
      const start = Number(link.dataset.start ?? 0);
      if (start > 0) video.currentTime = start;
      video.play().catch(() => {
        // Native controls stay available when the browser requires a separate play gesture.
      });
    });
  }
  video.addEventListener('error', () => { videoError.hidden = !film.open; });
  film.addEventListener('close', () => {
    if (film.open) return;
    video.pause();
    video.removeAttribute('src');
    video.load();
  });
}

const links = [...document.querySelectorAll('.hangar-switch a')];
const dossiers = [...document.querySelectorAll('[data-dossier]')];

function showCraft(scroll = false) {
  const linked = links.find(link => link.hash === location.hash);
  if (!linked && scroll) return;
  const current = linked ?? links[0];
  for (const link of links) {
    if (link === current) link.setAttribute('aria-current', 'location');
    else link.removeAttribute('aria-current');
  }
  const target = document.getElementById(current.hash.slice(1));
  for (const dossier of dossiers) dossier.hidden = dossier !== target;
  if (scroll) target.scrollIntoView();
}

window.addEventListener('hashchange', () => showCraft(true));
showCraft();
