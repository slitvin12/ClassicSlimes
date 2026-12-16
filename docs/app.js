'use strict';

const find = selector => document.querySelector(selector);
const all = selector => Array.from(document.querySelectorAll(selector));
const english = new URL(location.href).searchParams.get('lang') === 'en';
const localize = (ru, en) => english ? en : ru;
const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)');
const language = find('#language');
const header = find('header');
const menu = find('.menu');
const cinema = find('#cinema');
const film = find('#film');
const demo = find('#demo');
const toggle = find('#toggle');
const tabs = all('[role="tab"]');
const profile = find('#profile');

if (english) {
  document.documentElement.lang = 'en';
  document.title = 'Classic Slimes — a mod for Slime Rancher 2';
  all('[data-en]').forEach(el => { el.textContent = el.dataset.en; });
  all('[data-label]').forEach(el => el.setAttribute('aria-label', el.dataset.label));
  language.textContent = 'RU';
  language.lang = 'ru';
  language.setAttribute('aria-label', 'Русский');
}
function languageURL() {
  const url = new URL(location.href);
  if (english) url.searchParams.delete('lang');
  else url.searchParams.set('lang','en');
  language.href = url.href;
}
languageURL();
window.addEventListener('hashchange', languageURL);

function setMenu(open) {
  header.classList.toggle('open', open);
  menu.setAttribute('aria-expanded', String(open));
}
menu.addEventListener('click', () => setMenu(!header.classList.contains('open')));
document.addEventListener('click', e => {
  if (!menu.contains(e.target)) setMenu(false);
});
document.addEventListener('keydown', e => {
  if (e.key === 'Escape' && header.classList.contains('open')) {
    setMenu(false);
    menu.focus();
  }
});
header.addEventListener('focusout', e => {
  if (!header.contains(e.relatedTarget)) setMenu(false);
});

// The location names match the game's RU and EN localization.
const entries = {
  glitch: [
    localize('Аномальное Ущелье Глитча','Glitch Anomaly Gorge'),
    localize('Приглядись к улыбке. Глючный слайм копирует соседей, но лицо его выдаёт. Поймай его вакпаком, чтобы получить награду.',
             'Watch the smile. A Glitch Slime can copy its neighbours, but its face gives it away. Catch it with your vacpack for a reward.')
  ],
  quantum: [
    localize('Древние Квантовые Руины','Quantum Ancient Ruins'),
    localize('Если за стеной загона мелькнула жёлтая копия, проверь кормушку. Голодный квантовый слайм может поменяться местами со своим двойником. Его любимая еда — фазовый лимон.',
             'If a yellow ghost appears outside the corral, check the feeder. A hungry Quantum Slime can switch places with its double. Keep some Phase Lemons handy.')
  ],
  mosaic: [
    localize('Хрустальная Вершина Мозаики','Mosaic Crystal Summit'),
    localize('На солнце грани мозаичного слайма переливаются и привлекают соседей. Следи за искрами в воздухе. Они падают на землю и вспыхивают. Любимое угощение — серебряный пастернак.',
             'Sunlight glints off the glass tiles and draws other slimes close. Watch the sparks overhead. They fall and burst into flame. This slime loves Silver Parsnips.')
  ],
  quicksilver: [
    localize('Каньонный Трек Ртути','Quicksilver Canyon Circuit'),
    localize('Лови серебристый след на повороте. Ртутный слайм скользит по земле, а у энерговрат получает заряд. Пройди через ворота вслед за ним, чтобы ускориться и пополнить энергию.',
             'Follow the silver trail around the bend. Quicksilver Slimes skim the ground and charge up near the gates. Race through a gate yourself for a speed boost and an energy refill.')
  ],
  rad: [
    localize('Изумрудный Рад-Кратер','Emerald Rad Crater'),
    localize('Зелёный купол расширяется и облучает всё вокруг. Сбей его струёй воды, а потом подходи ближе. Захвати ока-оку — это любимая еда радиоактивного слайма.',
             'The green aura expands and exposes you to radiation. Splash the slime with water before moving closer. Bring some Oca Oca, its favourite food.')
  ]
};

let visible = false;
let userPaused = reduceMotion.matches || !!navigator.connection?.saveData;
let current;
function refreshToggle() {
  const playing = !demo.paused;
  toggle.querySelector('use').setAttribute('href', playing ? '#i-pause' : '#i-play');
  toggle.setAttribute('aria-label', playing ? localize('Пауза','Pause clip') : localize('Воспроизвести','Play clip'));
}
function playClip() {
  if (!demo.hasAttribute('src')) {
    demo.src = 'media/' + current + '.mp4';
    demo.muted = true;
  }
  demo.play().catch(refreshToggle);
}
function updateClip() {
  if (userPaused || !visible || cinema.open || document.hidden) demo.pause();
  else playClip();
}
function select(tab) {
  const key = tab.dataset.slime;
  if (current === key) return;
  const initial = !current;
  current = key;
  tabs.forEach(other => {
    other.setAttribute('aria-selected', String(other === tab));
    other.tabIndex = other === tab ? 0 : -1;
  });
  profile.setAttribute('aria-labelledby',tab.id);
  const name = tab.getAttribute('aria-label');
  find('#name').textContent = name;
  find('#habitat').textContent = entries[key][0];
  find('#tip').textContent = entries[key][1];
  demo.pause();
  demo.setAttribute('aria-label', name);
  demo.removeAttribute('src');
  demo.poster = 'media/' + key + '.webp';
  demo.load();
  if (!initial && !reduceMotion.matches) {
    find('.entry').animate([{opacity:.3,transform:'translateY(8px)'},{opacity:1,transform:'none'}],{duration:250});
  }
  updateClip();
}
tabs.forEach((tab,i) => {
  tab.addEventListener('click', () => select(tab));
  tab.addEventListener('keydown', e => {
    const dest = {ArrowLeft:(i+tabs.length-1)%tabs.length,ArrowRight:(i+1)%tabs.length,Home:0,End:tabs.length-1}[e.key];
    if (dest === undefined) return;
    e.preventDefault();
    tabs[dest].focus();
    select(tabs[dest]);
  });
});
select(tabs[0]);
demo.addEventListener('play',refreshToggle);
demo.addEventListener('pause',refreshToggle);
refreshToggle();
toggle.addEventListener('click', () => {
  userPaused = !demo.paused;
  if (userPaused) demo.pause();
  else playClip();
});
if ('IntersectionObserver' in window) {
  const observer = new IntersectionObserver(([entry]) => {
    visible = entry.isIntersecting && entry.intersectionRatio >= .15;
    updateClip();
  },{threshold:[0,.15]});
  observer.observe(demo);
}
reduceMotion.addEventListener('change', e => {
  if (e.matches) {userPaused = true; updateClip();}
});
document.addEventListener('visibilitychange',updateClip);

if (typeof cinema.showModal === 'function') {
  function openPlayer(link, autoplay) {
    demo.pause();
    cinema.showModal();
    if (!film.hasAttribute('src')) {
      film.src = link.href;
      if (english) film.textTracks[1].mode = 'showing';
    }
    if (autoplay) film.play().catch(() => film.focus());
  }
  all('[data-watch]').forEach(link => link.addEventListener('click', e => {
    if (e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
    e.preventDefault();
    openPlayer(link, true);
  }));
  if (location.hash === '#watch') openPlayer(find('[data-watch]'), false);
  find('#close').addEventListener('click', () => cinema.close());
  cinema.addEventListener('click', e => {
    if (e.target === cinema) cinema.close();
  });
  cinema.addEventListener('close', () => {
    film.pause();
    if (location.hash === '#watch') {
      history.replaceState(null, '', location.pathname + location.search);
      languageURL();
    }
    updateClip();
  });
}

const scene = find('.scenery img');
const desktop = matchMedia('(min-width: 1101px) and (prefers-reduced-motion: no-preference)');
let scheduled = false;
function depth() {
  if (scheduled) return;
  scheduled = true;
  requestAnimationFrame(() => {
    const fraction = Math.min(1, Math.max(0, scrollY / innerHeight));
    scene.style.transform = desktop.matches ? 'scale(' + (1 + .065 * fraction) + ')' : '';
    scheduled = false;
  });
}
window.addEventListener('scroll',depth,{passive:true});
desktop.addEventListener('change',depth);
depth();
