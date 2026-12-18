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
const tabs = all('#guide [role="tab"]');
const profile = find('#profile');
const verTabs = all('#updates [role="tab"]');
const verPanel = find('#ver-panel');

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

const changelog = {
  '1.4.1': {
    tag: localize('v1.4.1 · 18.12.2026 · Актуальная', 'v1.4.1 · Dec 18, 2026 · Latest'),
    title: localize('Стабильность, защита сейвов и IL2CPP', 'Save Safety, Stability & IL2CPP'),
    url: 'https://github.com/slitvin12/ClassicSlimes/releases/tag/v1.4.1',
    items: english ? [
      ['Drone Quantum Cloud:', 'fixes the vanilla SR2 1.3.0 load crash on removed modded items (1000+ NRE → 0) and moves Classic Slimes cloud items to per-save ', 'drone_cloud_state.json', '.'],
      ['Radiant Slimes, SR1 Gardens & Gordos:', 'full ', 'radiants_state.json', ' sidecar (including largos and cross-save isolation), reliable garden crop loading for Oca Oca, Silver Parsnip and Phase Lemons (normal & deluxe), and safe GordoSnare guards.'],
      ['Classic Island:', 'real gadget placement blocking (red hologram + notice), dry-beach and 60–144 FPS sea rescue, per-save return of dropped items/radiants, radiation preservation on resume, and ', 'LabyrinthMap', ' bounds fix.'],
      ['IL2CPP, Behaviours & Plort Market:', 'cleaned up ', 'WasCollected', ' and GC write-barrier bugs, Mosaic facet culling fix, Glitch vacpack debug release, Radiant general Slimepedia unlock, and Plort Market price calibration.']
    ] : [
      ['Облако дронов (Quantum Cloud):', 'вылечен ванильный краш SR2 1.3.0 при загрузке сейва с предметами удалённых модов (1000+ NRE → 0); классические плорты и еда дронов вынесены в сайдкар ', 'drone_cloud_state.json', '.'],
      ['Лучистые, грядки SR1 и гордо:', 'полный сайдкар ', 'radiants_state.json', ' (с ларго и изоляцией слотов сейвов), надёжная сохранность посаженных ока-ока, серебряного пастернака и фазовых лимонов (обычных и делюкс), защита ловушек гордо.'],
      ['Остров Классики:', 'реальная блокировка гаджетов (красная голограмма и уведомление), спасение из моря на 60–144 FPS без ложных телепортов, возврат вещей и лучистых после релога, сохранение радиации и границ ', 'LabyrinthMap', '.'],
      ['IL2CPP, поведение и Рынок плортов:', 'вычищены баги ', 'WasCollected', '/GC, исправлено пропадание граней Мозаичного, выпуск Глитча с вакпака после дебага, открытие общей статьи «Лучистые» и точная калибровка цен 29-слотового Рынка.']
    ]
  },
  '1.4.0': {
    tag: localize('v1.4.0 · 16.12.2026', 'v1.4.0 · Dec 16, 2026'),
    title: localize('Остров Классики', 'Classic Island'),
    url: 'https://github.com/slitvin12/ClassicSlimes/releases/tag/v1.4.0',
    items: english ? [
      ['New 640×640 m island:', 'Ancient Portal on the cliff southwest of the Conservatory, 6 Tarr-free biomes, 64,000+ 3D meadow grass tufts, solid landmark colliders, 2 Map Nodes (', 'E', ') and native world map (', 'M', ').'],
      ['Quicksilver Track & SR1 Foods:', '1 km canyon circuit with 10 energy gates, harvestable Oca Oca and Silver Parsnip patches, and working Phase Lemon trees.'],
      ['Market, Slimepedia & Co-op:', 'curved 29-slot Plort Market board, 27-slot Radiant Slimepedia (added Radiant Quantum & Glitch vac-hold unlock), ', 'Lycoreia 2.2.0-rc1', ' sync and CottonForge 0.3.3.']
    ] : [
      ['Новый остров 640×640 м:', 'Древний портал на юго-западном утёсе у Оранжереи, 6 биомов без Тарров, 64 000+ пучков 3D-травы, твёрдые коллайдеры, 2 физических узла карты (', 'E', ') и родная карта мира (', 'M', ').'],
      ['Каньонный Трек Ртути и еда SR1:', 'кольцевая трасса с 10 энерговратами, собираемые грядки ока-оки и серебряного пастернака, рабочие деревья фазового лимона.'],
      ['Рынок, Слаймопедия и кооп:', 'изогнутое 29-слотовое табло Рынка плортов, 27-ячеечная Слаймопедия Лучистых (добавлен Лучистый Квантовый и открытие Глитча в вакпаке), синхронизация ', 'Lycoreia 2.2.0-rc1', ' и CottonForge 0.3.3.']
    ]
  },
  '1.3.5': {
    tag: localize('v1.3.5 – v1.3.9 · Ноябрь 2026', 'v1.3.5 – v1.3.9 · Nov 2026'),
    title: localize('Лучистые слаймы и кооператив', 'Radiant Slimes & Co-op Sync'),
    url: 'https://github.com/slitvin12/ClassicSlimes/releases/tag/v1.3.9',
    items: english ? [
      ['Radiant variants:', 'added Radiant versions of the classic slimes, updated Mosaic Slimepedia art and Mosaic largo shimmer.'],
      ['Classic SR1 behaviours:', 'Quicksilver terrain-hugging canyon fleeing, Glitch SR1 panic flee, Rad Gordo aura & audio, and Phase Lemon fixes.'],
      ['Multiplayer:', 'sync support for ', 'Lycoreia 2.1.0-rc4', ' and a broad stability sweep.']
    ] : [
      ['Лучистые варианты:', 'добавлены Лучистые версии классических слаймов, обновлённый арт Мозаичного в Слаймопедии и переливы Мозаичных ларго.'],
      ['Поведение из SR1:', 'наземный бег Ртутного по склонам и скалам, панический побег Глитча, аура и звук Рад-гордо, фиксы фазовых лимонов.'],
      ['Кооператив:', 'синхронизация для ', 'Lycoreia 2.1.0-rc4', ' и масштабная чистка багов.']
    ]
  },
  '1.3.0': {
    tag: localize('v1.3.0 – v1.3.3 · Ноябрь 2026', 'v1.3.0 – v1.3.3 · Nov 2026'),
    title: localize('Классические гордо и гранёное стекло SR1', 'Classic Gordos & SR1 Faceted Glass'),
    url: 'https://github.com/slitvin12/ClassicSlimes/releases/tag/v1.3.3',
    items: english ? [
      ['Three wild Gordos:', 'Rad, Quantum and Mosaic Gordos placed in their home zones with full save state, burst crates and Rad Gordo radiation aura.'],
      ['SR1 115-facet glass shell:', 'elastic faceted glass shell for Mosaic slimes, Gordos and largos that survives pause/menu and warps with the body.'],
      ['Safer Ember Valley plateau:', 'moved the Mosaic Gordo 15 m back from the cliff drop and added SR1 Slimepedia art.']
    ] : [
      ['Три диких гордо:', 'Рад, Квантовый и Мозаичный гордо в своих зонах с сохранением прогресса, ящиками наград и радиационной аурой Рад-гордо.'],
      ['Гранёная оболочка SR1 (115 граней):', 'эластичное переливающееся стекло для Мозаичных слаймов, гордо и ларго, которое тянется с телом и не пропадает после паузы.'],
      ['Безопасное плато Мозаичного:', 'гордо перенесён в центр плато (15 м от обрыва) и добавлен арт Слаймопедии в стиле SR1.']
    ]
  },
  '1.2.3': {
    tag: localize('v1.1.0 – v1.2.3 · Ноябрь 2026', 'v1.1.0 – v1.2.3 · Nov 2026'),
    title: localize('Пять классических слаймов и 63 ларго', 'Five Classic Slimes & 63 Largos'),
    url: 'https://github.com/slitvin12/ClassicSlimes/releases/tag/v1.2.3',
    items: english ? [
      ['All 5 SR1 slimes:', 'Rad, Quantum, Mosaic, Quicksilver and Glitch slimes plus 63 largos with faithful SR1 Rad largo faces and Ringtail rings.'],
      ['Signature mechanics:', 'hungry Quantum corral wall-phasing, stable wild spawn homes, SR1 wild food patches, and Phase Lemon trees.'],
      ['29-slot Plort Market:', 'expanded the Plort Market board to display all vanilla and classic plorts cleanly.']
    ] : [
      ['Все 5 слаймов SR1:', 'Радиоактивный, Квантовый, Мозаичный, Ртутный и Глючный + 63 ларго с фирменными лицами Рад-ларго и кольцами Кольцехвостого.'],
      ['Фирменные механики:', 'прохождение голодного Квантового сквозь стены загона, постоянные дикие дома спавна, грядки еды SR1 и деревья фазовых лимонов.'],
      ['Рынок на 29 слотов:', 'расширенное табло Рынка плортов для всех ванильных и классических плортов.']
    ]
  }
};

function renderVersion(tab, animate) {
  const data = changelog[tab.dataset.ver];
  if (!data) return;
  verTabs.forEach(other => {
    other.setAttribute('aria-selected', String(other === tab));
    other.tabIndex = other === tab ? 0 : -1;
  });
  verPanel.setAttribute('aria-labelledby', tab.id);
  find('#ver-tag').textContent = data.tag;
  find('#ver-title').textContent = data.title;
  find('#ver-link').href = data.url;
  const list = find('#ver-list');
  list.textContent = '';
  data.items.forEach(parts => {
    const li = document.createElement('li');
    const strong = document.createElement('strong');
    strong.textContent = parts[0] + ' ';
    li.appendChild(strong);
    for (let i = 1; i < parts.length; i++) {
      if (i % 2 === 0) {
        const code = document.createElement('code');
        code.textContent = parts[i];
        li.appendChild(code);
      } else {
        li.appendChild(document.createTextNode(parts[i]));
      }
    }
    list.appendChild(li);
  });
  if (animate && !reduceMotion.matches) {
    verPanel.animate([{opacity:.5,transform:'translateY(8px)'},{opacity:1,transform:'none'}],{duration:220});
  }
}

if (verTabs.length) {
  verTabs.forEach((tab, i) => {
    tab.addEventListener('click', () => renderVersion(tab, true));
    tab.addEventListener('keydown', e => {
      const dest = {ArrowLeft:(i+verTabs.length-1)%verTabs.length,ArrowRight:(i+1)%verTabs.length,Home:0,End:verTabs.length-1}[e.key];
      if (dest === undefined) return;
      e.preventDefault();
      verTabs[dest].focus();
      renderVersion(verTabs[dest], true);
    });
  });
  renderVersion(verTabs[0], false);
}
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
