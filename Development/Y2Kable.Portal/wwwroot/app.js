// All credentials are browser-managed HttpOnly cookies. No persistent JS state.
export function flattenCatalog(items, ancestors = []) {
  if (!Array.isArray(items)) return [];
  return items.flatMap(item => {
    const children = Array.isArray(item.children) ? item.children : [];
    return [{ ...item, ancestors, leaf: children.length === 0 }, ...flattenCatalog(children, [...ancestors, item.title])];
  });
}

export function filterCatalog(items, query = '') {
  const term = query.trim().toLocaleLowerCase();
  return flattenCatalog(items).filter(item => [item.title, item.description, item.seriesTitle, ...item.ancestors].join(' ').toLocaleLowerCase().includes(term));
}

export function playbackSource(item, mode, nonce) {
  if (!item?.id) return { type: 'unavailable' };
  const id = encodeURIComponent(item.id);
  if (mode === 'live') return item.available === true && nonce
    ? { type: 'hls', url: `/view/v1/live/${id}/master.m3u8?session=${encodeURIComponent(nonce)}` }
    : { type: 'unavailable' };
  return item.browserPlayback === 'direct' && !item.children?.length
    ? { type: 'direct', url: `/view/v1/media/${id}` }
    : { type: 'unsupported' };
}

export function restrictHlsUrl(value, origin) {
  const url = new URL(value, origin);
  if (url.origin !== origin || !['http:', 'https:'].includes(url.protocol) || url.username || url.password || url.hash || !url.pathname.startsWith('/view/v1/live/') || /%2f|%5c|%25/i.test(url.pathname) || [...url.searchParams.keys()].some(key => /token|secret|authorization/i.test(key))) {
    throw new Error('The live stream returned an unsafe address. Playback was stopped.');
  }
  return url.href;
}

export function createApi(origin, fetcher = globalThis.fetch) {
  return async (path, { method = 'GET', body } = {}) => {
    if (!/^https?:\/\//.test(origin) || !/^\/view\/v1\/[a-zA-Z0-9_/?=&%.:-]+$/.test(path) || new URL(path, origin).origin !== origin || !new URL(path, origin).pathname.startsWith('/view/v1/')) throw new Error('Open the local server address to connect.');
    let response;
    try {
      response = await fetcher(path, {
        method, credentials: 'same-origin', redirect: 'error', cache: 'no-store',
        headers: { Accept: 'application/json', ...(method !== 'GET' ? { 'Content-Type': 'application/json' } : {}) },
        ...(method !== 'GET' ? { body: JSON.stringify(body ?? {}) } : {}),
        signal: AbortSignal.timeout(8000)
      });
    } catch { throw new Error('Cannot reach the server. Check this device’s connection and the server, then retry.'); }
    if (!response.ok) {
      const message = response.status === 429 ? 'Too many attempts. Wait a few minutes before trying again.'
        : [401, 403].includes(response.status) ? 'Access is no longer available. Connect again or ask the server owner for help.'
        : 'The server could not complete this request. Please retry.';
      throw Object.assign(new Error(message), { status: response.status });
    }
    return response.status === 204 ? null : response.json();
  };
}

export function emptyState(phase = 'connecting', message = 'Checking this browser’s connection…') {
  return { phase, message, policy: null, status: null, channels: [], catalog: [], current: null, selected: null, query: '', loaded: false, channelsError: '' };
}

export function accessState(state, { policy, error }) {
  if (error) return emptyState([401, 403].includes(error.status) ? 'unauthenticated' : 'offline', error.message || 'Connection unavailable. Please retry.');
  if (!policy?.profileId || typeof policy.revision !== 'string' || typeof policy.bedtimeBlocked !== 'boolean' || typeof policy.kidMode !== 'boolean') return emptyState('offline', 'The server could not confirm viewing access. Please retry.');
  if (policy.bedtimeBlocked) return { ...emptyState('bedtime', `Viewing is paused for bedtime.${policy.resumeAt ? ` Available again: ${policy.resumeAt}.` : ''}`), policy };
  const changed = state.policy?.revision !== policy.revision || state.policy?.kidMode !== policy.kidMode || state.policy?.profileId !== policy.profileId || state.phase !== 'connected';
  return { ...(changed ? emptyState() : state), phase: 'connected', message: 'Connected. Choose a channel or a library title.', policy };
}

export function createMonitor({ api, render, stop, play = async () => {}, nonce = () => `${Date.now().toString(36)}-${Math.random().toString(36).slice(2).padEnd(16, '0')}`, schedule = setInterval, cancel = clearInterval }) {
  let state = emptyState();
  let prototypeRestricted = null;
  let tune = 0, epoch = 0, disposed = false, policyBusy = false, statusBusy = false, mutationBusy = false;
  const timers = [];
  const emit = () => { state = { ...state, prototypeRestricted }; if (!disposed) render(state); };
  const valid = ticket => !disposed && ticket === epoch;
  function fail(error) {
    epoch++;
    stop();
    state = accessState(state, { error });
    emit();
  }
  async function loadData() {
    const ticket = epoch;
    try {
      let channelsError = '';
      const [status, channels, catalog] = await Promise.all([
        api('/view/v1/status'),
        api('/view/v1/channels').catch(error => {
          if (![502, 503, 504].includes(error.status)) throw error;
          channelsError = 'Live television is unavailable. You can still browse your library. Ask the server owner to check live television.';
          return [];
        }),
        api('/view/v1/catalog')
      ]);
      if (!valid(ticket)) return;
      if (!status || !Array.isArray(channels) || !Array.isArray(catalog)) throw new Error('The server returned incomplete viewing information. Please retry.');
      if (!valid(ticket)) return;
      state = { ...state, status, channels, catalog, channelsError, loaded: true };
      emit();
    } catch (error) { if (valid(ticket)) fail(error); }
  }
  async function refreshPolicy(path = '/view/v1/policy', reload = false) {
    if (disposed || mutationBusy || policyBusy || (state.phase === 'unauthenticated' && path !== '/view/v1/session')) return;
    policyBusy = true;
    const ticket = epoch;
    try {
      if (prototypeRestricted === null || reload) {
        const access = await api('/view/v1/access');
        if (!valid(ticket)) return;
        if (typeof access?.prototypeRestricted !== 'boolean' || typeof access.authenticated !== 'boolean') throw new Error('The server could not confirm development access. Please retry.');
        prototypeRestricted = access.prototypeRestricted;
        if (prototypeRestricted && !access.authenticated) {
          epoch++; stop(); state = emptyState('unauthenticated', 'Enter the development access code to watch.'); emit(); return;
        }
      }
      const policy = await api(path);
      if (!valid(ticket)) return;
      const next = accessState(reload ? emptyState() : state, { policy });
      if (next.phase !== 'connected' || next.catalog !== state.catalog) { epoch++; stop(); }
      state = next;
      emit();
    } catch (error) { if (valid(ticket)) fail(error); }
    finally { policyBusy = false; }
    if (!disposed && state.phase === 'connected' && !state.loaded) await loadData();
  }
  async function refreshStatus() {
    if (disposed || statusBusy || state.phase !== 'connected') return;
    statusBusy = true;
    const ticket = epoch;
    try {
      const status = await api('/view/v1/status');
      if (!valid(ticket)) return;
      if (valid(ticket)) {
        state = { ...state, status }; emit();
        const selected = state.selected;
        if (selected?.mode === 'live') {
          const current = await api(`/view/v1/channels/${encodeURIComponent(selected.id)}/current`).catch(error => { if (error.status === 404) return null; throw error; });
          if (valid(ticket) && state.selected === selected) { state = { ...state, current }; emit(); }
        }
      }
    } catch (error) { if (valid(ticket)) fail(error); }
    finally { statusBusy = false; }
  }
  return {
    get state() { return state; }, refreshPolicy, refreshStatus, fail,
    retry() { return refreshPolicy('/view/v1/session', true); },
    stopPlayback() { tune++; stop(); state = { ...state, selected: null, current: null }; emit(); },
    search(query) { state = { ...state, query: state.phase === 'connected' ? query : '' }; emit(); },
    async select(id, mode) {
      if (state.phase !== 'connected' || mutationBusy || policyBusy) return;
      const selectionTicket = ++tune;
      stop();
      await refreshPolicy();
      if (state.phase !== 'connected' || selectionTicket !== tune || disposed) return;
      const item = mode === 'live' ? state.channels.find(item => item.id === id) : flattenCatalog(state.catalog).find(item => item.id === id && item.leaf);
      if (!item) return;
      const selected = { id, mode, title: item.title ?? item.name };
      state = { ...state, selected, current: null };
      emit();
      const ticket = epoch;
      try {
        await play(playbackSource(item, mode, nonce()));
        if (mode === 'live' && valid(ticket) && state.selected === selected) {
          const current = await api(`/view/v1/channels/${encodeURIComponent(id)}/current`).catch(error => { if (error.status === 404) return null; throw error; });
          if (valid(ticket) && state.selected === selected) { state = { ...state, current }; emit(); }
        }
      } catch (error) { if (valid(ticket)) fail(error); }
    },
    async login(body) {
      if (disposed || mutationBusy || policyBusy) { body.code = ''; return; }
      mutationBusy = true;
      const ticket = ++epoch;
      stop(); state = emptyState('connecting', 'Checking development access…'); emit();
      try {
        const pending = api('/view/v1/prototype-login', { method: 'POST', body });
        body.code = '';
        await pending;
        if (!valid(ticket)) return;
        mutationBusy = false;
        await refreshPolicy('/view/v1/session');
      } catch (error) { if (valid(ticket)) fail(error); }
      finally { body.code = ''; mutationBusy = false; }
    },
    async logout() {
      if (disposed || mutationBusy || prototypeRestricted !== true) return;
      mutationBusy = true;
      const ticket = ++epoch;
      stop(); state = emptyState('unauthenticated', 'Locking this browser…'); emit();
      const unconfirmed = 'Lock was not confirmed. Check the server, then retry Lock this browser.';
      try {
        await api('/view/v1/prototype-logout', { method: 'POST', body: {} });
        if (!valid(ticket)) return;
        const access = await api('/view/v1/access');
        if (!valid(ticket)) return;
        if (typeof access?.prototypeRestricted !== 'boolean' || typeof access.authenticated !== 'boolean') throw new Error('Incomplete access response');
        prototypeRestricted = access.prototypeRestricted;
        state.message = !prototypeRestricted ? 'Development access is not restricted. Check connection to continue watching.'
          : access.authenticated ? unconfirmed : 'This browser is locked.';
      } catch { if (valid(ticket)) state.message = unconfirmed; }
      finally { mutationBusy = false; emit(); }
    },
    async start() {
      emit();
      if (!timers.length) timers.push(schedule(() => refreshPolicy(), 3000), schedule(refreshStatus, 15000));
      await refreshPolicy('/view/v1/session');
    },
    dispose() { disposed = true; epoch++; timers.splice(0).forEach(cancel); stop(); }
  };
}

export const unsupportedMessage = 'Available in the library. Browser playback for this file format is not included in this first version.';

export function createPlayer(video, { origin, Hls, report, denied }) {
  let hls = null, generation = 0, active = false, onPlaying = null;
  function stop() {
    generation++; active = false;
    if (onPlaying) { video.removeEventListener('playing', onPlaying); onPlaying = null; }
    if (hls) { const old = hls; hls = null; old.destroy(); }
    video.pause(); video.removeAttribute('src'); video.load();
  }
  video.addEventListener('error', () => {
    if (!active) return;
    const message = video.error?.code === 4 || video.error?.code === 3
      ? 'This browser could not play the file’s format or codecs. No browser conversion is included.'
      : 'Playback stopped. The stream or connection may be unavailable. Check the connection and choose the title again.';
    stop(); report(message);
  });
  return {
    stop,
    async play(source) {
      stop();
      if (source.type === 'unsupported') { report(unsupportedMessage); return; }
      if (source.type === 'unavailable') { report('This channel is not available right now. Choose another channel.'); return; }
      active = true;
      const ticket = generation;
      onPlaying = () => {
        if (!active || ticket !== generation || video.paused || video.readyState < 3) return;
        report(source.type === 'hls' ? 'Playing live television… Approximately 30 seconds behind live; a short stream history may reduce that delay.' : 'Playing this title.');
      };
      video.addEventListener('playing', onPlaying);
      report(source.type === 'hls' ? 'Loading live television… Approximately 30 seconds behind live; a short stream history may reduce that delay.' : 'Loading this title… File format support also depends on the browser’s codecs.');
      if (source.type === 'hls') {
        const url = restrictHlsUrl(source.url, origin);
        if (video.canPlayType('application/vnd.apple.mpegurl')) video.src = url;
        else if (Hls?.isSupported()) {
          const BaseLoader = Hls.DefaultConfig.loader;
          class SameOriginLoader extends BaseLoader {
            load(context, config, callbacks) {
              try { context.url = restrictHlsUrl(context.url, origin); }
              catch (error) { stop(); report(error.message); throw error; }
              super.load(context, config, callbacks);
            }
          }
          hls = new Hls({ loader: SameOriginLoader, enableWorker: false, xhrSetup: (xhr, requestUrl) => { restrictHlsUrl(requestUrl, origin); xhr.withCredentials = true; } });
          hls.on(Hls.Events.ERROR, (_event, data) => {
            if (ticket !== generation) return;
            const status = data.response?.code ?? data.networkDetails?.status;
            if ([401, 403].includes(status)) { stop(); denied(Object.assign(new Error('Viewing access ended. Connect again or ask the server owner.'), { status })); }
            else if (data.fatal) { stop(); report('The live stream could not be played. Check the server connection, then choose the channel again.'); }
          });
          hls.loadSource(url); hls.attachMedia(video);
        } else { stop(); report('Live playback is unavailable in this browser. Try an up-to-date browser, or ask the server owner to check the local player files.'); return; }
      } else video.src = source.url;
      try { await video.play(); }
      catch { if (ticket === generation) report('Playback did not start. Press Play in the video controls. If it still fails, this browser may not support the stream or its codecs.'); }
    }
  };
}

const renderedViews = new WeakMap();

export function renderState(doc, state, actions) {
  const $ = id => doc.getElementById(id);
  const text = (id, value) => { const element = $(id); if (element.textContent !== String(value ?? '')) element.textContent = value ?? ''; };
  const node = (tag, value, className = '') => { const element = doc.createElement(tag); element.textContent = value ?? ''; element.className = className; return element; };
  const connected = state.phase === 'connected';
  const previous = renderedViews.get(doc) ?? {};
  text('connection-message', state.message);
  text('connection-label', ({ connected: 'Connected', connecting: 'Connecting', bedtime: 'Bedtime', unauthenticated: 'Access needed', offline: 'Connection unavailable' })[state.phase]);
  $('connection-label').setAttribute('data-state', state.phase);
  $('access-panel').hidden = state.prototypeRestricted !== true || connected || state.phase === 'bedtime';
  $('access-submit').disabled = state.phase === 'connecting';
  $('logout').hidden = state.prototypeRestricted !== true;
  $('logout').disabled = state.phase === 'connecting';
  text('server-name', connected ? state.status?.serverName || 'Loading server…' : 'Not connected');
  text('server-state', connected && state.status ? 'Responding' : 'Not checked');
  text('live-state', state.policy?.kidMode ? 'Unavailable in Kid Mode' : connected && state.status ? (state.status.tunarrOnline ? 'Available' : 'Live television unavailable') : 'Not checked');
  text('policy-state', state.policy ? (state.phase === 'bedtime' ? 'Bedtime — viewing paused' : state.policy.kidMode ? 'Kid Mode is on' : 'Viewing allowed') : 'Not checked');
  text('checked-at', connected && state.status?.checkedAt ? state.status.checkedAt : 'Not checked');
  text('catalog-state', connected && state.loaded ? 'Library received' : 'Not checked');
  text('selected-title', state.selected?.title || 'Your television');
  text('current-program', state.current ? [state.current.title, state.current.episodeCode, state.current.description].filter(Boolean).join(' · ') : state.selected?.mode === 'live' ? 'Current program information is not available yet.' : '');
  $('player-empty').hidden = Boolean(state.selected);
  text('player-empty', connected ? 'Choose a channel or a library title to watch.' : state.phase === 'bedtime' ? 'Viewing is paused for bedtime.' : 'Connect this browser to watch.');
  if (!state.selected) text('player-message', connected ? 'Ready when you are. Playback starts only when you choose a title.' : state.message);
  $('search').disabled = !connected;
  if ($('search').value !== state.query) $('search').value = state.query;
  $('stop').disabled = !state.selected;
  if (previous.channels !== state.channels || previous.phase !== state.phase || previous.selected !== state.selected || previous.policy?.kidMode !== state.policy?.kidMode) {
    $('channels').replaceChildren();
    if (state.policy?.kidMode) $('channels').append(node('p', 'Live TV is unavailable in Kid Mode in this first website. Allowed library titles remain available.', 'empty'));
    else if (!connected || !state.loaded) $('channels').append(node('p', connected ? 'Loading channels…' : 'Connect to see your channels.', 'empty'));
    else if (!state.channels.length) $('channels').append(node('p', state.channelsError || 'No channels are available for this browser.', 'empty'));
    else for (const channel of state.channels) {
      const button = node('button', '', 'channel'); button.type = 'button'; button.disabled = !channel.available;
      button.append(node('span', channel.number, 'channel-number'), node('span', channel.name, 'channel-name'));
      if (!channel.available) button.append(node('small', 'Unavailable'));
      button.setAttribute('aria-pressed', String(state.selected?.mode === 'live' && state.selected.id === channel.id));
      button.addEventListener('click', () => actions.select(channel.id, 'live'));
      $('channels').append(button);
    }
  }
  if (previous.catalog !== state.catalog || previous.query !== state.query || previous.phase !== state.phase || previous.loaded !== state.loaded) {
    $('catalog').replaceChildren();
    const leaf = (item, ancestors = []) => {
      const entry = node('article', '', 'library-item');
      entry.append(node('h3', item.title), node('p', [item.kind, item.duration, ...ancestors].filter(Boolean).join(' · '), 'metadata'));
      if (item.description) entry.append(node('p', item.description, 'description'));
      if (item.browserPlayback === 'direct') {
        const button = node('button', 'Watch', 'watch'); button.type = 'button'; button.setAttribute('aria-label', `Watch ${item.title}`);
        button.addEventListener('click', () => actions.select(item.id, 'library')); entry.append(button);
      } else entry.append(node('p', unsupportedMessage, 'format-note'));
      return entry;
    };
    const branch = item => {
      if (!item.children?.length) return leaf(item);
      const details = node('details', '', 'library-group');
      details.append(node('summary', item.title));
      const children = node('div', '', 'library-children');
      for (const child of item.children) children.append(branch(child));
      details.append(children); return details;
    };
    if (!connected || !state.loaded) $('catalog').append(node('p', connected ? 'Loading library…' : 'Connect to explore your library.', 'empty'));
    else if (!state.catalog.length) $('catalog').append(node('p', 'No titles are available for this browser. The server owner can check the library and your viewing access.', 'empty'));
    else if (state.query.trim()) {
      const results = filterCatalog(state.catalog, state.query).filter(item => item.leaf);
      if (!results.length) $('catalog').append(node('p', 'No matching titles. Try a different search.', 'empty'));
      for (const item of results) $('catalog').append(leaf(item, item.ancestors));
    } else for (const item of state.catalog) $('catalog').append(branch(item));
  }
  renderedViews.set(doc, state);
}

export function mountPage({ doc = document, win = window, fetcher = globalThis.fetch, schedule = setInterval, cancel = clearInterval } = {}) {
  const $ = id => doc.getElementById(id);
  let monitor;
  const player = createPlayer($('video'), { origin: win.location.origin, Hls: win.Hls,
    report: message => { $('player-message').textContent = message; }, denied: error => monitor.fail(error) });
  monitor = createMonitor({ api: createApi(win.location.origin, fetcher), render: state => renderState(doc, state, { select: (id, mode) => monitor.select(id, mode) }),
    stop: player.stop, play: player.play, schedule, cancel });
  $('transport-state').textContent = win.location.protocol === 'http:' ? 'Trusted LAN HTTP — not encrypted' : 'Local server connection';
  $('search').addEventListener('input', () => monitor.search($('search').value));
  $('stop').addEventListener('click', () => monitor.stopPlayback());
  $('retry').addEventListener('click', () => monitor.retry());
  $('logout').addEventListener('click', () => monitor.logout());
  let submitting = false;
  $('access-form').addEventListener('submit', async event => {
    event.preventDefault();
    if (submitting) return;
    const body = { code: $('prototype-code').value };
    $('prototype-code').value = '';
    $('access-message').textContent = '';
    if (!body.code) { $('access-message').textContent = 'Enter the development access code.'; return; }
    submitting = true; $('access-submit').disabled = true;
    try { await monitor.login(body); }
    finally { body.code = ''; submitting = false; $('access-submit').disabled = false; }
  });
  win.addEventListener('offline', () => monitor.fail(new Error('This device is offline. Reconnect to your network, then retry.')));
  win.addEventListener('pagehide', () => {
    monitor.fail(Object.assign(new Error('Connect this browser to watch.'), { status: 401 })); monitor.dispose();
    $('prototype-code').value = ''; $('access-message').replaceChildren();
  });
  win.addEventListener('pageshow', event => { if (event.persisted) win.location.reload(); });
  doc.addEventListener('visibilitychange', () => { if (doc.hidden) monitor.stopPlayback(); else monitor.refreshPolicy(); });
  return { monitor, player, ready: monitor.start() };
}

if (typeof window !== 'undefined' && typeof document !== 'undefined') mountPage();
