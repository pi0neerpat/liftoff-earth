'use strict';

const themes = [
  ['horizon', 'Horizon Dual', 'linear-gradient(135deg, #5cc8f5 50%, #ff9b42 50%)'],
  ['pelagic', 'Pelagic Carbon', '#74dce9'],
  ['ember', 'Ember Alloy', '#ffc274'],
  ['violet', 'Violet Terminator', '#e6a8f5']
];
const icons = [
  ['orbital-quad', 'Orbital Quad', 'Stylized light quadcopter hovering above a blue-to-amber Earth horizon.'],
  ['telemetry-compass', 'Telemetry Reticle', 'Minimal light quad-shaped telemetry reticle with centered directional arrow, no globe.'],
  ['horizon-crest', 'Horizon Crest', 'A gold contrail rises from a recessed midnight horizon.'],
  ['solar-liftoff', 'Solar Liftoff', 'A four-rotor emblem inside a sunrise-to-violet orbital ring.']
];
let places = [
  { id: 'colorado', name: 'Colorado Springs', region: 'United States', coords: '38.8721, -104.8868', cache: 412, favorite: true },
  { id: 'portofino', name: 'Portofino', region: 'Italy', coords: '44.3030, 9.2090', cache: 286, favorite: true },
  { id: 'positano', name: 'Positano', region: 'Italy', coords: '40.6273, 14.4862', cache: 194, favorite: true },
  { id: 'fira', name: 'Fira', region: 'Greece', coords: '36.4170, 25.4316', cache: 0 },
  { id: 'rio', name: 'Rio de Janeiro', region: 'Brazil', coords: '-22.9490, -43.1570', cache: 520 },
  { id: 'genoa', name: 'Genoa', region: 'Italy', coords: '44.4100, 8.9270', cache: 0 },
  { id: 'moon', name: 'The Moon', region: 'Cesium Moon Terrain', coords: '3 lunar landing sites', cache: 0 }
];
const detailOptions = ['Slow', 'Balanced', 'High detail'];
const timeOptions = ['Dawn', 'Day', 'Golden', 'Dusk', 'Night'];
const timePresets = [360, 750, 1035, 1155, 1320];
const skyOptions = ['Clear', 'Partly Cloudy', 'Overcast', 'Hazy'];
const shortcuts = [['Esc', 'Pause'], ['R', 'Reset'], ['T', 'Telemetry'], ['P', 'Propellers'], ['B', 'Race Builder'], ['↑/↓', 'Detail'], ['G', 'Fog'], ['L/U', 'Lighting'], ['F5', 'Refresh']];
const brandMarks = [
  ['orbit', 'Orbital Horizon', 'Orbitron · blue-to-amber horizon glow', '<path d="M3 22Q58 7 113 22" fill="none" stroke="url(#orbital-horizon-bloom)" stroke-width="6.5" stroke-linecap="round" filter="url(#orbital-glow-wide)" opacity=".9"/><path d="M4 22Q58 7 112 22" fill="none" stroke="url(#orbital-horizon-rim)" stroke-width="2.5" stroke-linecap="round" filter="url(#orbital-glow-soft)"/><path d="M16 19.2Q58 7.6 100 19.2" fill="none" stroke="url(#orbital-horizon-core)" stroke-width="1.2" stroke-linecap="round" opacity=".95"/>'],
  ['thrust', 'Arcade Thrust', 'Chakra Petch · forward rake', '<path d="M5 29Q50 27 112 5L98 16Q56 32 5 29Z"/><path d="M1 24L28 20L19 24Z"/>'],
  ['crest', 'Stunt Crest', 'Barlow Condensed · racing patch', '<path d="M15 5H34L58 23L82 5H101L58 31Z"/><path d="M0 5H10L25 16H17ZM106 5H116L99 16H91Z"/>'],
  ['explorer', 'Sunset Explorer', 'Fredoka · rolling flight trail', '<path d="M4 25C22 29 33 29 50 17S80 7 94 11C79 8 70 10 52 22S23 34 4 25Z"/><path d="M105 2L108 9L116 12L108 15L105 23L102 15L95 12L102 9Z"/>']
];
const lockups = ['With Orbital Quad', 'Wordmark Only', 'Mixed (Icon + No-Icon)'];
const brandViews = ['Spotlight View', 'Compare All 4 Matrix'];
const state = {
  brandMark: 0, brandLockup: lockups[0], brandView: brandViews[0],
  theme: 'horizon', icon: 0, screen: 'home', place: 'portofino', recent: ['portofino'], sort: 'Favorites',
  caching: false, settingsOpen: true, detail: 'Balanced', mapMode: 'Satellite', zoom: 1, pins: {},
  pauseTab: 'Flight', paused: true, fps: true, perf: false, props: false, fog: true, headlight: false,
  minutes: 1035, sky: 'Partly Cloudy', raceName: 'Untitled course', raceType: 'Lap', gates: [],
  gate: -1, gateHistory: [], savedRaces: [], catalog: 'Balanced',
  walk: { step: 0, depth: false, keyReady: false, mask: '', checks: [false, false, false], link: 'Waiting', starter: 'portofino' }
};
const menu = document.querySelector('#menu-content');
const modal = document.querySelector('#modal');
const modalBody = document.querySelector('#modal-body');
const notice = document.querySelector('#notice');
let noticeTimer;
let confirmation;
let dialogType = '';
let linkAttempt = 0;
let pickerMode = 'Satellite';
let addedPlaces = 0;

const esc = (value) => String(value).replace(/[&<>"']/g, (char) => ({
  '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
})[char]);
const iconPath = (index = state.icon) => `../assets/icons/icon-${icons[index][0]}.png`;
const selectedPlace = () => places.find((place) => place.id === state.place);
const clamp = (number, min, max) => Math.max(min, Math.min(max, number));
const cacheText = (place) => place.id === 'moon'
  ? 'Requires Cesium ion token'
  : place.cache ? `Cached ${place.cache} MB` : 'Live Stream · 0 MB';
const ariaPressed = (value) => `aria-pressed="${Boolean(value)}"`;
const button = (label, action, extra = '') => `<button type="button" class="button" data-action="${action}" ${extra}>${label}</button>`;
const primary = (label, action, extra = '') => `<button type="button" class="button primary" data-action="${action}" ${extra}>${label}</button>`;
const badge = (label, type = '') => `<span class="badge ${type}">${esc(label)}</span>`;
const segments = (label, options, key, selected) => `<div class="segmented" role="group" aria-label="${label}">${options.map((name) =>
  `<button type="button" data-setting="${key}" data-value="${esc(name)}" ${ariaPressed(name === selected)}>${esc(name)}</button>`
).join('')}</div>`;
const toggle = (label, key) => `<label class="toggle-line">${label}<input type="checkbox" role="switch" class="toggle" data-toggle="${key}" ${state[key] ? 'checked' : ''}></label>`;
const clock = (minutes) => `${String(Math.floor(minutes / 60)).padStart(2, '0')}:${String(minutes % 60).padStart(2, '0')}`;
const hint = (key, label) => `<span><kbd>${key}</kbd> ${label}</span>`;

function showNotice(message) {
  clearTimeout(noticeTimer);
  notice.textContent = message;
  noticeTimer = setTimeout(() => { notice.textContent = ''; }, 3400);
}

function showDialog(type, title, content) {
  dialogType = type;
  modalBody.innerHTML = `<div class="row spread dialog-header"><h2 id="modal-title">${title}</h2>${button('Close', 'close-dialog')}</div>${content}`;
  if (!modal.open) modal.showModal();
}

function openConfirm(title, detail, action, label = 'Confirm') {
  confirmation = action;
  showDialog('confirm', esc(title), `<div class="stack"><p>${esc(detail)}</p><div class="row">${button('Cancel', 'close-dialog')}${primary(esc(label), 'confirm')}</div></div>`);
  modalBody.querySelector('.stack [data-action="close-dialog"]').focus();
}

function sortPlaces() {
  const sorted = [...places];
  if (state.sort === 'A-Z') return sorted.sort((a, b) => a.name.localeCompare(b.name));
  if (state.sort === 'Favorites') return sorted.sort((a, b) => Number(Boolean(b.favorite)) - Number(Boolean(a.favorite)));
  const position = (place) => state.recent.indexOf(place.id) + 1 || Number.MAX_SAFE_INTEGER;
  return sorted.sort((a, b) => position(a) - position(b));
}

function selectPlace(id) {
  if (!places.some((place) => place.id === id)) return;
  state.place = id;
  state.recent = [id, ...state.recent.filter((recent) => recent !== id)];
}

function showScreen(screen) {
  state.screen = screen;
  if (screen === 'pause') state.paused = true;
  renderMenu();
}

function renderMenu() {
  window.LiftoffRaceBuilder?.unmount();
  const listScroll = menu.querySelector('.place-list')?.scrollTop || 0;
  const focus = document.activeElement;
  const restore = menu.contains(focus) && focus.matches('button, input[type="checkbox"], [role="button"]');
  const attributes = restore ? [...focus.attributes].filter(({ name }) => name.startsWith('data-')) : [];
  const place = selectedPlace();
  document.querySelectorAll('[data-screen]').forEach((control) => control.setAttribute('aria-pressed', control.dataset.screen === state.screen));
  if (state.screen === 'race' && window.LiftoffRaceBuilder) {
    menu.innerHTML = '<div id="race-builder-mount"></div>';
    window.LiftoffRaceBuilder.mount(menu.querySelector('#race-builder-mount'), {
      getPlace: () => selectedPlace(),
      onExitToPause: () => showScreen('pause'),
      onSaveCourse: (course) => {
        state.savedRaces = state.savedRaces.filter((item) => item.name !== course.name || item.place !== course.place);
        state.savedRaces.push(course);
        showNotice(`Saved ${course.name}`);
      }
    });
    return;
  }
  menu.innerHTML = state.screen === 'home' ? homeScreen(place)
    : state.screen === 'preview' ? previewScreen(place)
      : state.screen === 'pause' ? pauseScreen(place) : raceScreen(place);
  const list = menu.querySelector('.place-list');
  if (list) list.scrollTop = listScroll;
  if (attributes.length) {
    const selector = attributes.map(({ name, value }) => `[${name}="${CSS.escape(value)}"]`).join('');
    menu.querySelector(selector)?.focus({ preventScroll: true });
  }
}

function placeCard(place) {
  const active = state.place === place.id;
  const placeData = `data-place="${place.id}"`;
  return `<article class="place-card soft ${active ? 'active' : ''}" data-card="${place.id}">
    <div class="row spread">
      <button type="button" class="place-title" data-action="select-place" ${placeData} ${ariaPressed(active)}>${esc(place.name)}</button>
      <button type="button" class="button icon-button favorite" data-action="favorite" ${placeData} ${ariaPressed(place.favorite)} aria-label="Favorite ${esc(place.name)}">${place.favorite ? '★' : '☆'}</button>
    </div>
    <small>${esc(place.region)} · ${esc(place.coords)}</small>
    <small>${esc(cacheText(place))}</small>
    <div class="row">
      <button type="button" class="button primary card-fly" data-action="fly" ${placeData}>Fly now</button>
      ${place.cache ? button('Clear cache', 'clear-cache', placeData) : ''}
      ${button('Remove', 'remove-place', placeData)}
    </div>
  </article>`;
}

function homeScreen(place) {
  const total = places.reduce((sum, item) => sum + item.cache, 0);
  return `<header class="app-bar spread"><div data-brand-header>${brandLockup()}</div>
    ${button('Quit', 'quit')}</header>
    <div class="home-grid">
      <aside class="app-column stack" aria-label="Saved places">
        <div class="row spread"><h3>Places</h3>${button('+ Add place', 'picker')}</div>
        ${segments('Sort places', ['Favorites', 'Recent', 'A-Z'], 'sort', state.sort)}
        <div class="place-list">${sortPlaces().map(placeCard).join('') || '<p class="muted">Add a place to get started.</p>'}</div>
      </aside>
      <div class="earth-stage" aria-label="Rotating Earth"><div class="scene-grid"></div><div class="earth"></div>
        <span class="scene-label badge">Earth</span>
        ${place && place.id !== 'moon' ? `<div class="earth-marker"><strong>${esc(place.name)}</strong><span class="readout">${esc(place.coords)}</span></div>` : ''}
        <small class="imagery-credit">Earth imagery: NASA Visible Earth</small>
      </div>
      <aside class="app-column inspector" aria-label="Place and settings">
        <div class="place-inspect soft stack">
          ${place ? `<small>Selected place</small><h3>${esc(place.name)}</h3><p class="muted">${esc(place.region)}</p>
            <small class="readout">${esc(place.coords)}</small><div>${badge(cacheText(place))}</div>
            ${primary('Preview launch spot <span aria-hidden="true">→</span>', 'preview')}
            ${button('Fly now', 'fly', `data-place="${place.id}"`)}` : '<p>Choose a place to preview it.</p>'}
        </div>
        <details class="settings soft" ${state.settingsOpen ? 'open' : ''}>
          <summary>Settings</summary>
          <div class="stack"><fieldset><legend>Tile detail</legend>${segments('Tile detail', detailOptions, 'detail', state.detail)}</fieldset>
          ${toggle('Tile cache', 'caching')}<small>Disk size · ${total.toLocaleString()} MB</small>
          ${button('Open Cache Folder', 'cache-folder')}</div>
        </details>
      </aside>
    </div>
    <footer class="app-footer">${hint('↑/↓', 'Choose')} ${hint('Enter', 'Fly')} <span>Click place to preview</span></footer>`;
}

function getPin(place) {
  return state.pins[place.id] || { x: .5, y: .5 };
}

function offsetText(pin) {
  const east = (pin.x - .5) * 6;
  const north = (.5 - pin.y) * 6;
  const distance = Math.hypot(east, north);
  if (distance < .05) return '0 km · Center';
  const bearings = ['N', 'NE', 'E', 'SE', 'S', 'SW', 'W', 'NW'];
  const bearing = (Math.round(Math.atan2(east, north) / (Math.PI / 4)) + 8) % 8;
  return `${distance.toFixed(1)} km ${bearings[bearing]}`;
}

function previewScreen(place) {
  if (!place) return `<div class="app-bar">${button('← Back', 'home')}<div data-brand-header>${brandLockup()}</div><p>Add a place to preview a launch spot.</p></div>`;
  const pin = getPin(place);
  const races = [
    { name: 'Harbor Ridge Sprint', count: 8, type: 'Lap' },
    { name: 'Coastal Cliff Run', count: 6, type: 'Point-to-Point' },
    ...state.savedRaces.filter((race) => race.place === place.id)
  ];
  return `<header class="app-bar">
    ${button('← Back', 'home')}<div data-brand-header>${brandLockup()}</div><h2>${esc(place.name)}</h2><small class="readout">${esc(place.coords)}</small>${badge(cacheText(place))}
    </header>
    <div class="preview-grid">
      <div class="stack">
        <div class="row spread">${segments('Map mode', ['Satellite', 'Map'], 'mapMode', state.mapMode)}
          <div class="row">${button('−', 'zoom-out', 'aria-label="Zoom out"')}${button('+', 'zoom-in', 'aria-label="Zoom in"')}</div>
        </div>
        <div class="map well" data-launch-map role="button" tabindex="0" aria-label="Launch zone. Click to move the pin or use arrow keys." data-mode="${state.mapMode}" style="--zoom:${state.zoom}">
          <div class="map-texture"></div><span class="pin" style="left:${pin.x * 100}%;top:${pin.y * 100}%"></span><span class="map-corner badge">6 km × 6 km · N ↑</span>
        </div>
        <div class="row spread"><span>Launch offset <output id="launch-offset" class="readout" aria-live="polite">${offsetText(pin)}</output></span>${button('Reset pin', 'reset-pin')}</div>
      </div>
      <aside class="place-inspect soft stack">
        ${primary('Fly now <span aria-hidden="true">→</span>', 'fly', `data-place="${place.id}"`)}
        <h3>Built Races</h3>
        ${races.map((race) => `<div class="row spread"><div class="stack"><strong>${esc(race.name)}</strong><small>${race.count} gates · ${race.type}</small></div>${button('Start', 'start-built', `data-name="${esc(race.name)}"`)}</div>`).join('')}
      </aside>
    </div>`;
}

function setPin(x, y) {
  const pin = { x: clamp(x, 0, 1), y: clamp(y, 0, 1) };
  state.pins[state.place] = pin;
  const marker = menu.querySelector('.map .pin');
  marker.style.left = `${pin.x * 100}%`;
  marker.style.top = `${pin.y * 100}%`;
  menu.querySelector('#launch-offset').textContent = offsetText(pin);
}

const skyStops = [
  [300, ['#262746', '#91678a', '#fdac83', '#62556c', '#242438']],
  [480, ['#466eac', '#92bee1', '#f7d3ab', '#64868b', '#294651']],
  [780, ['#3377b6', '#94c9e9', '#e2f0da', '#587c72', '#1f3a39']],
  [1035, ['#4f6595', '#cc8f83', '#ffce8f', '#7c686e', '#382d40']],
  [1155, ['#252c60', '#835889', '#f29b85', '#55506c', '#232138']],
  [1320, ['#131c37', '#202f62', '#3d416e', '#283858', '#171d35']],
  [1380, ['#11182e', '#202b4e', '#32395c', '#222d4a', '#14192d']]
];

function flightColors(minutes) {
  const upperIndex = skyStops.findIndex(([time]) => time >= minutes);
  if (upperIndex <= 0) return skyStops[0][1];
  const [fromTime, fromColors] = skyStops[upperIndex - 1];
  const [toTime, toColors] = skyStops[upperIndex];
  const fraction = (minutes - fromTime) / (toTime - fromTime);
  return fromColors.map((from, index) => {
    const to = toColors[index];
    const mix = (channel) => {
      const start = parseInt(from.slice(channel, channel + 2), 16);
      const end = parseInt(to.slice(channel, channel + 2), 16);
      return Math.round(start + (end - start) * fraction);
    };
    return `rgb(${mix(1)}, ${mix(3)}, ${mix(5)})`;
  });
}

function flightStyle() {
  const [zenith, middle, horizon, ridgeLight, ridgeDark] = flightColors(state.minutes);
  const clouds = [0, .4, .85, .62][skyOptions.indexOf(state.sky)];
  const light = state.headlight ? 'radial-gradient(ellipse at 50% 85%, #fff4c366, transparent 62%),' : '';
  return {
    '--sky': `${light}linear-gradient(180deg, ${zenith}, ${middle} 55%, ${horizon} 77%)`,
    '--ridge-light': ridgeLight,
    '--ridge-dark': ridgeDark,
    '--clouds': clouds,
    '--terrain-opacity': state.fog || state.sky === 'Hazy' ? .73 : 1
  };
}

function applyFlightStyle() {
  const scene = menu.querySelector('.flight-scene');
  if (!scene) return;
  Object.entries(flightStyle()).forEach(([name, value]) => scene.style.setProperty(name, value));
  const time = scene.querySelector('#time-readout');
  if (!time) return;
  time.textContent = clock(state.minutes);
  const nearest = timePresets.reduce((best, next, index) => Math.abs(next - state.minutes) < Math.abs(timePresets[best] - state.minutes) ? index : best, 0);
  scene.querySelectorAll('[data-setting="time"]').forEach((item) =>
    item.setAttribute('aria-pressed', item.dataset.value === timeOptions[nearest]));
}

function pauseScreen(place) {
  const environment = `<fieldset><legend>Time of Day</legend>${segments('Time of Day', timeOptions, 'time', timeOptions[timePresets.indexOf(state.minutes)])}
      <label class="row spread" for="time-slider"><small>05:00</small><output id="time-readout" class="readout">${clock(state.minutes)}</output><small>23:00</small></label>
      <input id="time-slider" type="range" min="300" max="1380" value="${state.minutes}" data-input="time" aria-label="Time of day">
    </fieldset>
    <fieldset><legend>Sky &amp; Clouds</legend>${segments('Sky & Clouds', skyOptions, 'sky', state.sky)}</fieldset>
    ${toggle('Distance Fog', 'fog')}${toggle('Night Headlight', 'headlight')}`;
  const flight = `${toggle('FPS Counter', 'fps')}${toggle('Perf Overlay', 'perf')}${toggle('Hide Propellers', 'props')}
    <fieldset><legend>Detail Level</legend>${segments('Detail Level', detailOptions, 'detail', state.detail)}</fieldset>
    ${button('Race Builder', 'race')}`;
  const styles = Object.entries(flightStyle()).map(([name, value]) => `${name}:${value}`).join(';');
  return `<div class="flight-scene" style="${styles}">
    ${state.props ? '' : '<div class="propeller-frame" aria-hidden="true"></div>'}
    ${state.fps ? badge('58 FPS · 1% 49 · 17.2ms', 'good') : ''}
    ${state.perf ? '<div class="perf well readout">CPU 8.1 ms · GPU 12.4 ms</div>' : ''}
    ${state.paused ? `<aside class="drawer panel stack" aria-label="Pause drawer">
      <div><div data-brand-header>${brandLockup()}</div><h2>Paused</h2><p>${esc(place?.name || 'Free Flight')}</p></div>
      <div class="row">${primary('Resume', 'resume')}${button('Reset Drone', 'reset-drone')}${button('Home', 'home')}</div>
      ${segments('Pause panel', ['Flight', 'Environment'], 'pauseTab', state.pauseTab)}
      ${state.pauseTab === 'Flight' ? flight : environment}
    </aside>` : primary('Pause', 'pause')}
    <aside class="shortcuts soft stack"><strong>Shortcut Reference</strong><div class="row">${shortcuts.map(([key, label]) => hint(key, label)).join('')}</div></aside>
  </div>`;
}

function rememberGates() {
  state.gateHistory.push({ gates: [...state.gates], gate: state.gate });
}

function addGate() {
  rememberGates();
  const number = state.gates.length;
  const angle = number * 2.4;
  const radius = 13 + number % 6 * 4;
  state.gates.push({ x: 50 + Math.cos(angle) * radius, y: 50 + Math.sin(angle) * radius });
  state.gate = number;
  renderMenu();
}

function moveGate(direction) {
  const from = state.gate;
  const to = from + direction;
  if (from < 0 || to < 0 || to >= state.gates.length) return;
  rememberGates();
  [state.gates[from], state.gates[to]] = [state.gates[to], state.gates[from]];
  state.gate = to;
  renderMenu();
}

function raceScreen(place) {
  const hasGate = state.gate >= 0;
  const gateList = state.gates.map((gate, index) => `<li>
    ${button(`Gate ${index + 1}<small>${Math.round(gate.x)} / ${Math.round(gate.y)}</small>`, 'select-gate', `data-index="${index}" ${ariaPressed(state.gate === index)}`)}
    </li>`).join('');
  const markers = state.gates.map((gate, index) =>
    `<button type="button" class="pin" style="left:${gate.x}%;top:${gate.y}%" data-action="select-gate" data-index="${index}" ${ariaPressed(state.gate === index)} aria-label="Gate ${index + 1}">${index + 1}</button>`
  ).join('');
  return `<header class="app-bar race-hud">
    ${button('← Races', 'preview')}
    <input type="text" aria-label="Race name" maxlength="80" value="${esc(state.raceName)}" data-input="race-name">
    ${segments('Course type', ['Lap', 'Point-to-Point'], 'raceType', state.raceType)}
    ${button('Exit to Pause', 'pause')}
    </header>
    <div class="race-grid">
      <aside class="place-inspect soft stack"><h3>Course Builder</h3>
        ${primary('+ Place Gate <span>(Space)</span>', 'add-gate')}
        <ol class="gates" aria-label="Course gates">${gateList || '<li class="muted">Place a gate to begin.</li>'}</ol>
        <div class="row">
          ${button('Move up', 'gate-up', state.gate < 1 ? 'disabled' : '')}
          ${button('Move down', 'gate-down', !hasGate || state.gate === state.gates.length - 1 ? 'disabled' : '')}
          ${button('Remove', 'remove-gate', !hasGate ? 'disabled' : '')}
          ${button('Undo', 'undo-gates', state.gateHistory.length ? '' : 'disabled')}
          ${button('Clear', 'clear-gates', state.gates.length ? '' : 'disabled')}
        </div>
        <div class="row">${button('Save', 'save-race', state.gates.length ? '' : 'disabled')}${primary('Start Race', 'start-race', state.gates.length >= 2 ? '' : 'disabled')}</div>
      </aside>
      <div class="course-scene well" aria-label="Course layout">
        <span class="scene-label badge">${esc(place?.name || 'Course')} · ${state.gates.length} gates</span>${markers}
      </div>
    </div>`;
}

function openPicker() {
  pickerMode = 'Satellite';
  showDialog('picker', 'Add place', `<form class="stack" id="picker-form">
    ${segments('Picker map mode', ['Satellite', 'Map'], 'pickerMode', pickerMode)}
    <label>Search a place or paste a Maps URL<input type="text" name="place" id="picker-query" placeholder="Genoa or 44.4100, 8.9270" maxlength="300" required></label>
    <p class="muted">Try a saved place or paste coordinates to set a launch spot.</p>
    <div class="map well" id="picker-map" data-mode="Satellite" aria-label="Map preview"><div class="map-texture"></div><span class="pin" style="left:50%;top:50%"></span><span class="map-corner badge">Map preview · N ↑</span></div>
    <div class="row"><button type="submit" class="button primary">Confirm place</button></div>
  </form>`);
  modalBody.querySelector('#picker-query').focus();
}

function addPlace(query) {
  const known = places.find((place) => place.name.toLowerCase() === query.toLowerCase());
  if (known) return known;
  const match = query.match(/(?:^|@|=)\s*(-?\d{1,2}(?:\.\d+)?)\s*,\s*(-?\d{1,3}(?:\.\d+)?)(?=$|[&,/])/);
  const isUrl = /^https?:\/\//i.test(query);
  if ((isUrl && !match) || (match && (Math.abs(Number(match[1])) > 90 || Math.abs(Number(match[2])) > 180))) return null;
  const place = {
    id: `custom-${++addedPlaces}`,
    name: match ? 'Pinned launch spot' : query,
    region: 'Custom place',
    coords: match ? `${Number(match[1]).toFixed(4)}, ${Number(match[2]).toFixed(4)}` : 'Coordinates pending',
    cache: 0
  };
  places.push(place);
  return place;
}

const stepNames = ['Welcome & Calibration', 'Google Maps API Key', 'Connect Liftoff', 'First Launch Spot'];
const preflightChecks = ['Start Liftoff offline', 'Disable AO, Bloom and DoF in Liftoff graphics', 'Start Free Flight'];
const starterPlaces = [
  ['portofino', 'Portofino'], ['colorado', 'Colorado Springs'], ['fira', 'Fira'], ['moon', 'The Moon']
];
const validKey = (value) => /^AIza\S{26,}$/.test(value);

function themeButtons() {
  return themes.map(([id, name, color]) => `<button type="button" class="theme-button" data-theme-choice="${id}" ${ariaPressed(state.theme === id)}><span class="theme-dot" style="--dot:${color}"></span>${name}${id === 'horizon' ? ' <span class="locked-label">Locked</span>' : ''}</button>`).join('');
}

function setTheme(theme) {
  state.theme = theme;
  document.documentElement.dataset.theme = theme;
  document.querySelectorAll('[data-theme-choice]').forEach((control) =>
    control.setAttribute('aria-pressed', control.dataset.themeChoice === theme));
  renderTokens();
}

function renderTokens() {
  const tokens = getComputedStyle(document.documentElement);
  const swatches = [
    ['Base', '--base'], ['Raised', '--surface-high'], ['Recess', '--recess'], ['Cool Blue', '--accent-cool'], ['Warm Orange', '--accent']
  ];
  document.querySelector('#tokens-inspector').innerHTML = `<div class="stack">
    <strong>${themes.find(([id]) => id === state.theme)[1]}</strong>
    <div class="swatches">${swatches.map(([label, token]) => `<div><i style="background:var(${token})"></i><small>${label} <span class="readout">${tokens.getPropertyValue(token).trim()}</span></small></div>`).join('')}</div>
    <div class="swatches">
      <div><i style="background:var(--surface)"></i><small>Surface gradient</small></div>
      <div><i style="background:var(--primary-gradient)"></i><small>CTA gradient</small></div>
      <div><i style="background:var(--track-gradient)"></i><small>Track gradient</small></div>
    </div>
    <div class="elevation">
      <div class="soft">Extruded</div><div class="panel">Floating</div><div class="well">Inset / Recessed</div><div class="button primary">Glowing CTA</div>
    </div>
    <div class="row">${[['sm', '8 px'], ['md', '14 px'], ['lg', '22 px'], ['pill', 'Pill']].map(([size, label]) =>
      `<small class="radius-sample" style="border-radius:var(--radius-${size})">${label}</small>`
    ).join('')}</div>
    <div class="type-samples"><strong>Display</strong><span>Body text</span><span class="readout">38.8721</span><small>Caption</small></div>
  </div>`;
}

function keyStatus() {
  return state.walk.keyReady ? `Key format accepted · ${esc(state.walk.mask)}` : 'Use an AIza prefix, at least 30 characters, and no spaces.';
}

function walkCanContinue() {
  const { step, depth, keyReady, checks, link } = state.walk;
  return [depth, keyReady, checks.every(Boolean) && link === 'Linked', true][step];
}

function walkStep() {
  const walk = state.walk;
  if (walk.step === 0) return `<h3>Welcome to Liftoff Earth</h3>
    <p>Liftoff flies the drone. The Viewer brings real terrain into your offline Free Flight.</p>
    <div class="theme-controls" aria-label="Choose a style">${themeButtons()}</div>
    <div class="row"><div class="soft depth-sample">Extruded card</div><div class="well depth-sample">Recessed well</div></div>
    <label class="toggle-line">Confirm you can distinguish the extruded card and recessed well <input class="toggle" type="checkbox" role="switch" data-walk-depth ${walk.depth ? 'checked' : ''}></label>`;
  if (walk.step === 1) return `<h3>Set up your Google Maps API key</h3>
    <ol class="checklist"><li>In Google Cloud, enable the Map Tiles API and Geocoding API.</li>
    <li>Create a key restricted to those APIs. Set a usage quota to cap requests and a budget alert to track spend.</li>
    <li>Paste your key into the Viewer. The Viewer stores it locally and never uploads it.</li></ol>
    <label>Google Maps API key<input type="password" data-input="api-key" autocomplete="off" placeholder="AIza…" aria-label="Google Maps API key"></label>
    <small data-key-status aria-live="polite">${keyStatus()}</small>
    <div>${button('Fill Demo Key', 'demo-key')}</div>`;
  if (walk.step === 2) return `<h3>Connect Liftoff</h3><p>Complete the checklist in offline Free Flight before linking.</p>
    ${preflightChecks.map((item, index) => `<label class="toggle-line">${item}<input class="toggle" type="checkbox" data-walk-check="${index}" ${walk.checks[index] ? 'checked' : ''}></label>`).join('')}
    <div class="row">${button('Simulate Liftoff Link', 'sim-link', !walk.checks.every(Boolean) || walk.link === 'Handshake' ? 'disabled' : '')}
      <span role="status">${badge(walk.link === 'Linked' ? 'Linked · 1.5 m hover ready' : walk.link, walk.link === 'Linked' ? 'good' : '')}</span></div>`;
  return `<h3>Pick your first launch spot</h3>
    <fieldset><legend>Starter location</legend><div class="segmented">
    ${starterPlaces.map(([id, name]) => `<button type="button" data-action="walk-starter" data-place="${id}" ${ariaPressed(walk.starter === id)}>${name}</button>`).join('')}
    </div></fieldset>
    <div class="row">${hint('Esc', 'Pause')} ${hint('R', 'Reset Drone')} ${hint('↑/↓', 'Detail level')} ${hint('B', 'Race Builder')}</div>`;
}

function walkMarkup() {
  return `<div class="walk-layout">
    <ol class="walk-steps" aria-label="Onboarding progress">${stepNames.map((name, index) =>
      `<li ${state.walk.step === index ? 'aria-current="step"' : ''}>${index + 1}. ${name}</li>`
    ).join('')}</ol>
    <div class="walk-body stack">${walkStep()}
      <div class="row">
        ${button('Back', 'walk-back', state.walk.step === 0 ? 'disabled' : '')}
        ${primary(state.walk.step === 3 ? 'Enter Liftoff Earth' : 'Continue', 'walk-next', walkCanContinue() ? '' : 'disabled')}
      </div>
    </div>
  </div>`;
}

function renderWalk(focusHeading = false) {
  document.querySelector('#onboarding-content').innerHTML = walkMarkup();
  if (modal.open && dialogType === 'walk') showDialog('walk', 'Launch Onboarding', walkMarkup());
  if (focusHeading) {
    const container = modal.open && dialogType === 'walk' ? modalBody : document.querySelector('#onboarding-content');
    const heading = container.querySelector('.walk-body h3');
    heading.setAttribute('tabindex', '-1');
    heading.focus();
  }
}

function updateWalkInputs() {
  document.querySelectorAll('[data-action="walk-next"]').forEach((control) => { control.disabled = !walkCanContinue(); });
  document.querySelectorAll('[data-key-status]').forEach((status) => { status.textContent = keyStatus(); });
  document.querySelectorAll('[data-action="sim-link"]').forEach((control) => {
    control.disabled = !state.walk.checks.every(Boolean) || state.walk.link === 'Handshake';
  });
}

function checkKey(input) {
  const value = input.value;
  state.walk.keyReady = validKey(value);
  state.walk.mask = state.walk.keyReady ? `AIza${'•'.repeat(10)}${value.slice(-3)}` : '';
  input.setAttribute('aria-invalid', Boolean(value) && !state.walk.keyReady);
  updateWalkInputs();
}

function brandLockup(index = state.brandMark, context = 'header') {
  const [id, , , accent] = brandMarks[index];
  const withIcon = state.brandLockup === lockups[0]
    || (state.brandLockup === lockups[2] && ['header', 'navbar', 'capsule'].includes(context));
  return `<span class="brand-lockup mark-${id}" role="img" aria-label="Liftoff Earth${withIcon ? ' with Orbital Quad' : ''}">
    ${withIcon ? `<img class="brand-icon" src="${iconPath(0)}" alt="">` : ''}
    <span class="wordmark" aria-hidden="true"><span class="wordmark-liftoff">Liftoff</span><span class="wordmark-earth">Earth</span>
      <svg class="wordmark-accent" width="116" height="34" viewBox="0 0 116 34" focusable="false">${accent}</svg>
    </span>
  </span>`;
}

function websitePreview(index) {
  return `<div class="web-preview">
    <div class="browser-chrome"><span aria-hidden="true">● ● ●</span><span>liftoffearth.game</span></div>
    <div class="web-preview-nav">
      ${brandLockup(index, 'navbar')}
      <span>Gameplay</span><span>Real World Maps</span><span>Race Gates</span><span class="web-download">Download</span>
    </div>
    <div class="web-hero storefront-art">
      ${brandLockup(index, 'hero')}
      <p>Fly your FPV drone anywhere on Earth. Dive real cliffs, carve city skylines, and build custom race gates.</p>
      <div class="row web-actions"><span>Fly Free Flight</span><span>Watch 60s Gameplay</span></div>
      <small class="web-ticker">Portofino · Colorado Springs · Rio · Fira · The Moon</small>
    </div>
  </div>`;
}

function steamPreview(index) {
  const tags = ['FPV Drone', 'Flight', 'Open World', 'Real-World Earth', 'Racing', 'Physics', 'Indie'];
  return `<div class="steam-preview">
    <div class="steam-chrome"><strong>STEAM</strong><span>Store</span><span class="steam-concept">Concept preview</span></div>
    <div class="steam-body">
      <div class="steam-hero storefront-art">${brandLockup(index, 'hero')}</div>
      <div class="steam-sidebar">
        <div class="steam-capsule storefront-art">${brandLockup(index, 'capsule')}</div>
        <p>Pilot your Liftoff FPV rig over photorealistic 3D Earth. Freestyle anywhere or race custom sky gates.</p>
        <dl class="steam-meta">
          <dt>All reviews</dt><dd>Overwhelmingly Positive</dd>
          <dt>Release date</dt><dd>2026</dd>
          <dt>Developer</dt><dd>Liftoff Earth</dd>
        </dl>
        <ul class="steam-tags">${tags.map((tag) => `<li>${tag}</li>`).join('')}</ul>
      </div>
    </div>
    <div class="row steam-actions"><span>Play Liftoff Earth</span><span>Add to Wishlist</span></div>
  </div>`;
}

function youtubePreview(index) {
  const title = 'I Flew My FPV Drone Over My Own House in 3D!! — Liftoff Earth';
  const thumb = `<div class="youtube-thumb storefront-art">
    ${brandLockup(index, 'hero')}
    <span class="youtube-hook">FLY ANYWHERE ON EARTH!</span><span class="youtube-duration">10:42</span>
  </div>`;
  return `<div class="youtube-preview">
    <div class="youtube-card">
      ${thumb}
      <div class="youtube-details">
        <img src="${iconPath(0)}" alt="" width="36" height="36">
        <div><strong>${title}</strong><small>Liftoff Earth FPV<br>184K views · 2 days ago</small></div>
      </div>
    </div>
    <div class="youtube-compact">
      <h5>Compact feed</h5>${thumb}<strong>${title}</strong>
    </div>
  </div>`;
}

function initializeBrand() {
  document.querySelector('#brand-options').innerHTML = brandMarks.map(([, name, note], index) =>
    `<button type="button" class="button brand-option" data-action="select-brand" data-index="${index}">
      <span class="well brand-specimen"></span><strong>${name}${index === 0 ? ' <span class="locked-label">Locked</span>' : ''}</strong><small>${note}</small>
    </button>`
  ).join('');
  document.querySelector('#brand-lockup').innerHTML = segments('Icon lockup', lockups, 'brandLockup', state.brandLockup);
  document.querySelector('#brand-view').innerHTML = segments('Preview view', brandViews, 'brandView', state.brandView);
  renderBrand();
}

function renderBrand() {
  document.querySelectorAll('[data-brand-header]').forEach((header) => { header.innerHTML = brandLockup(); });
  document.querySelectorAll('[data-action="select-brand"]').forEach((card, index) => {
    card.setAttribute('aria-pressed', index === state.brandMark);
    card.querySelector('.brand-specimen').innerHTML = brandLockup(index, 'specimen');
  });
  document.querySelectorAll('#brand .segmented button').forEach((control) => {
    control.setAttribute('aria-pressed', state[control.dataset.setting] === control.dataset.value);
  });
  const matrix = state.brandView === brandViews[1];
  const previews = [['Website Hero', websitePreview], ['Steam Store', steamPreview], ['YouTube Thumbnail & Feed Card', youtubePreview]];
  const container = document.querySelector('#brand-previews');
  const panel = (label, render, index) => `<section class="brand-context"><h4>${label}</h4>${render(index)}</section>`;
  container.classList.toggle('brand-matrix', matrix);
  container.innerHTML = matrix
    ? previews.map(([label, render]) => `<article class="brand-board">
        <h3>${label}</h3>
        <div class="brand-matrix-row">
          ${brandMarks.map(([, name], index) => panel(name, render, index)).join('')}
        </div>
      </article>`).join('')
    : `<article class="brand-board">
        <h3>${brandMarks[state.brandMark][1]}</h3>
        ${previews.map(([label, render]) => panel(label, render, state.brandMark)).join('')}
      </article>`;
}

function renderIcons() {
  document.querySelector('#icon-options').innerHTML = icons.map(([, name, detail], index) =>
    `<button type="button" class="button icon-option" data-action="select-icon" data-index="${index}" ${ariaPressed(index === state.icon)}><img src="${iconPath(index)}" alt=""><strong>${name}</strong>${index === 0 ? '<span class="badge locked-label">Locked Icon</span>' : ''}<small>${detail}</small></button>`
  ).join('');
}

function selectIcon(index) {
  state.icon = index;
  document.querySelector('link[rel="icon"]').href = iconPath();
  document.querySelectorAll('[data-active-icon]').forEach((img) => { img.src = iconPath(); });
  document.querySelectorAll('[data-action="select-icon"]').forEach((card) =>
    card.setAttribute('aria-pressed', Number(card.dataset.index) === index));
}

function fly(id, raceName) {
  selectPlace(id);
  if (!selectedPlace()) return;
  state.screen = 'pause';
  state.paused = false;
  renderMenu();
  showNotice(raceName ? `Race started · ${raceName}` : `Free Flight · ${selectedPlace().name}`);
}

function updateBoardNav() {
  const active = location.hash || '#brand';
  document.querySelectorAll('.board-controls nav a').forEach((link) => {
    if (link.hash === active) link.setAttribute('aria-current', 'location');
    else link.removeAttribute('aria-current');
  });
}

function saveRace() {
  const name = state.raceName.trim() || 'Untitled course';
  const race = { name, count: state.gates.length, type: state.raceType, place: state.place, gates: [...state.gates] };
  state.savedRaces = state.savedRaces.filter((item) => item.name !== name || item.place !== state.place);
  state.savedRaces.push(race);
  showNotice(`Saved ${name}`);
}

const actions = {
  'launch-onboarding': () => showDialog('walk', 'Launch Onboarding', walkMarkup()),
  'close-dialog': () => modal.close(),
  confirm: () => {
    const callback = confirmation;
    confirmation = null;
    modal.close();
    callback?.();
  },
  picker: openPicker,
  quit: () => openConfirm('Quit Liftoff Earth?', 'End the current Viewer preview.', () => {
    showScreen('home');
    showNotice('Viewer preview reset.');
  }, 'Quit'),
  'cache-folder': () => showNotice('The desktop Viewer opens the cache folder.'),
  'select-place': ({ place }) => { selectPlace(place); renderMenu(); },
  favorite: ({ place }) => {
    const target = places.find(({ id }) => id === place);
    target.favorite = !target.favorite;
    renderMenu();
  },
  'clear-cache': ({ place }) => {
    const target = places.find(({ id }) => id === place);
    openConfirm('Clear tile cache?', `Clear ${target.cache} MB of cached tiles for ${target.name}.`, () => {
      target.cache = 0;
      renderMenu();
      showNotice(`Cleared cache for ${target.name}.`);
    }, 'Clear cache');
  },
  'remove-place': ({ place }) => {
    const target = places.find(({ id }) => id === place);
    openConfirm(`Remove ${target.name}?`, 'Remove this place from the Home list.', () => {
      places = places.filter(({ id }) => id !== place);
      if (state.place === place) state.place = places[0]?.id || '';
      renderMenu();
      showNotice(`Removed ${target.name}.`);
    }, 'Remove place');
  },
  fly: ({ place }) => fly(place),
  preview: () => showScreen('preview'),
  home: () => showScreen('home'),
  pause: () => showScreen('pause'),
  race: () => showScreen('race'),
  'zoom-in': () => { state.zoom = clamp(state.zoom + .25, 1, 2.5); renderMenu(); },
  'zoom-out': () => { state.zoom = clamp(state.zoom - .25, 1, 2.5); renderMenu(); },
  'reset-pin': () => setPin(.5, .5),
  'start-built': ({ name }) => fly(state.place, name),
  resume: () => { state.paused = false; renderMenu(); },
  'reset-drone': () => showNotice('Drone reset to the launch pin.'),
  'add-gate': addGate,
  'select-gate': ({ index }) => { state.gate = Number(index); renderMenu(); },
  'gate-up': () => moveGate(-1),
  'gate-down': () => moveGate(1),
  'remove-gate': () => {
    rememberGates();
    state.gates.splice(state.gate, 1);
    state.gate = Math.min(state.gate, state.gates.length - 1);
    renderMenu();
  },
  'undo-gates': () => { Object.assign(state, state.gateHistory.pop()); renderMenu(); },
  'clear-gates': () => {
    rememberGates();
    state.gates = [];
    state.gate = -1;
    renderMenu();
  },
  'save-race': saveRace,
  'start-race': () => { if (state.gates.length >= 2) fly(state.place, state.raceName.trim() || 'Untitled course'); },
  'walk-back': () => { state.walk.step--; renderWalk(true); },
  'walk-next': () => {
    if (!walkCanContinue()) return;
    if (state.walk.step < 3) {
      state.walk.step++;
      renderWalk(true);
      return;
    }
    if (!places.some(({ id }) => id === state.walk.starter)) {
      const [id, name] = starterPlaces.find(([id]) => id === state.walk.starter);
      const region = { portofino: 'Italy', colorado: 'United States', fira: 'Greece', moon: 'Cesium Moon Terrain' };
      const coords = { portofino: '44.3030, 9.2090', colorado: '38.8721, -104.8868', fira: '36.4170, 25.4316', moon: '3 lunar landing sites' };
      places.push({ id, name, region: region[id], coords: coords[id], cache: 0 });
    }
    selectPlace(state.walk.starter);
    if (modal.open) modal.close();
    showScreen('home');
    location.hash = 'menus';
    document.querySelector('#screens button').focus({ preventScroll: true });
    showNotice(`Welcome aboard · ${selectedPlace().name}`);
  },
  'walk-starter': ({ place }) => {
    state.walk.starter = place;
    document.querySelectorAll('[data-action="walk-starter"]').forEach((control) =>
      control.setAttribute('aria-pressed', control.dataset.place === place));
  },
  'demo-key': (_, control) => {
    const input = control.closest('.walk-body').querySelector('[data-input="api-key"]');
    input.value = ['AIza', 'LiftoffEarth', 'DemoKey', '0000000000'].join('');
    checkKey(input);
  },
  'sim-link': () => {
    if (!state.walk.checks.every(Boolean)) return;
    const attempt = ++linkAttempt;
    state.walk.link = 'Handshake';
    renderWalk();
    setTimeout(() => {
      if (attempt !== linkAttempt) return;
      state.walk.link = 'Linked';
      renderWalk();
    }, 660);
  },
  'catalog-toast': () => showNotice('Free Flight is ready.'),
  'catalog-dialog': () => openConfirm('Clear example cache?', 'Clear the sample tile cache to preview this confirmation pattern.', () => showNotice('Example cache cleared.'), 'Clear cache'),
  'catalog-place': () => {
    selectPlace('portofino');
    showScreen('home');
    location.hash = '#menus';
  },
  'select-brand': ({ index }) => { state.brandMark = Number(index); renderBrand(); },
  'select-icon': ({ index }) => selectIcon(Number(index))
};

function setOption(control) {
  const { setting, value } = control.dataset;
  if (setting === 'brandLockup' || setting === 'brandView') {
    state[setting] = value;
    renderBrand();
    return;
  }
  if (setting === 'catalog') {
    state.catalog = value;
    control.parentElement.querySelectorAll('button').forEach((item) =>
      item.setAttribute('aria-pressed', item === control));
    return;
  }
  if (setting === 'pickerMode') {
    pickerMode = value;
    modalBody.querySelector('#picker-map').dataset.mode = pickerMode;
    control.parentElement.querySelectorAll('button').forEach((item) =>
      item.setAttribute('aria-pressed', item === control));
    return;
  }
  if (setting === 'time') {
    state.minutes = timePresets[timeOptions.indexOf(value)];
    menu.querySelector('#time-slider').value = state.minutes;
    applyFlightStyle();
    return;
  }
  state[setting] = value;
  renderMenu();
  applyFlightStyle();
}

document.addEventListener('click', (event) => {
  const control = event.target.closest('button, [data-launch-map], [data-card]');
  if (!control || control.disabled) return;
  const { action, themeChoice, setting, screen, card } = control.dataset;
  if (action) actions[action]?.(control.dataset, control);
  else if (themeChoice) setTheme(themeChoice);
  else if (setting) setOption(control);
  else if (screen) showScreen(screen);
  else if (card) { selectPlace(card); renderMenu(); }
  else if (control.matches('[data-launch-map]') && event.detail !== 0) {
    const bounds = control.getBoundingClientRect();
    setPin((event.clientX - bounds.left) / bounds.width, (event.clientY - bounds.top) / bounds.height);
  }
});

document.addEventListener('input', ({ target }) => {
  const { input } = target.dataset;
  if (input === 'time') {
    state.minutes = Number(target.value);
    applyFlightStyle();
  } else if (input === 'race-name') state.raceName = target.value;
  else if (input === 'api-key') checkKey(target);
  else if (input === 'catalog-range') document.querySelector('#catalog-value').textContent = `${target.value}%`;
  else if (input === 'catalog-validation') {
    const valid = target.value.trim().length >= 3;
    target.setAttribute('aria-invalid', !valid);
    document.querySelector('#catalog-validation').textContent = valid ? 'Place name accepted.' : 'Enter at least 3 characters.';
  } else if (target.id === 'picker-query') target.setCustomValidity('');
});

document.addEventListener('change', ({ target }) => {
  const { toggle: setting, walkCheck } = target.dataset;
  if (setting) {
    state[setting] = target.checked;
    if (setting === 'fog' || setting === 'headlight') applyFlightStyle();
    if (['fps', 'perf', 'props'].includes(setting)) renderMenu();
  } else if (target.matches('[data-walk-depth]')) {
    state.walk.depth = target.checked;
    document.querySelectorAll('[data-walk-depth]').forEach((input) => { input.checked = target.checked; });
    updateWalkInputs();
  } else if (walkCheck !== undefined) {
    state.walk.checks[Number(walkCheck)] = target.checked;
    document.querySelectorAll(`[data-walk-check="${walkCheck}"]`).forEach((input) => { input.checked = target.checked; });
    if (!target.checked && state.walk.link !== 'Waiting') {
      linkAttempt++;
      state.walk.link = 'Waiting';
      renderWalk();
    }
    updateWalkInputs();
  }
});

menu.addEventListener('toggle', ({ target }) => {
  if (target.matches('.settings')) state.settingsOpen = target.open;
}, true);

modal.addEventListener('submit', (event) => {
  if (event.target.id !== 'picker-form') return;
  event.preventDefault();
  const input = event.target.elements.place;
  const place = input.value.trim() ? addPlace(input.value.trim()) : null;
  if (!place) {
    input.setCustomValidity('Enter a place name, valid coordinates, or a Maps URL containing coordinates.');
    input.reportValidity();
    return;
  }
  selectPlace(place.id);
  modal.close();
  showScreen('home');
  showNotice(`Selected ${place.name}`);
});

document.addEventListener('keydown', (event) => {
  if (modal.open || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
  const { key, target } = event;
  if (target.matches('[data-launch-map]')) {
    const shifts = { ArrowLeft: [-.025, 0], ArrowRight: [.025, 0], ArrowUp: [0, -.025], ArrowDown: [0, .025] };
    const shift = shifts[key];
    if (shift) {
      event.preventDefault();
      const pin = getPin(selectedPlace());
      setPin(pin.x + shift[0], pin.y + shift[1]);
    }
    return;
  }
  if (target.matches('input, textarea, select, a, summary, [contenteditable="true"]')) return;
  if (!menu.contains(target) && target !== document.body && !target.closest('#screens')) return;
  if (state.screen === 'home' && ['ArrowUp', 'ArrowDown'].includes(key)) {
    const sorted = sortPlaces();
    const index = sorted.findIndex(({ id }) => id === state.place);
    const next = sorted[clamp(index + (key === 'ArrowDown' ? 1 : -1), 0, sorted.length - 1)];
    if (!next) return;
    event.preventDefault();
    selectPlace(next.id);
    renderMenu();
    const placeButton = menu.querySelector(`[data-action="select-place"][data-place="${next.id}"]`);
    placeButton?.focus({ preventScroll: true });
    placeButton?.scrollIntoView({ block: 'nearest' });
  } else if (state.screen === 'home' && key === 'Enter' && (!target.matches('button') || target.matches('[data-action="select-place"]'))) {
    event.preventDefault();
    fly(state.place);
  } else if (state.screen === 'race' && !window.LiftoffRaceBuilder && key === ' ' && (!target.matches('button') || target.dataset.action === 'add-gate')) {
    event.preventDefault();
    addGate();
  } else if (state.screen === 'pause') {
    if (key === 'Escape') {
      state.paused = !state.paused;
      renderMenu();
    } else if (key.toLowerCase() === 'b') showScreen('race');
    else if (key.toLowerCase() === 'r') actions['reset-drone']();
  }
});

window.addEventListener('hashchange', updateBoardNav);
document.querySelector('#theme-controls').innerHTML = themeButtons();
document.querySelector('#catalog-segments').outerHTML = segments('Example detail level', detailOptions, 'catalog', state.catalog);
renderMenu();
renderWalk();
renderTokens();
initializeBrand();
renderIcons();
updateBoardNav();
