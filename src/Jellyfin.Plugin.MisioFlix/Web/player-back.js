/* MisioFlix — separate player actions: native Back -> Home, Sezon -> current season.
 * No polling or network requests during playback. Jellyfin owns player teardown.
 */
(() => {
  'use strict';
  if (window.__MISIOFLIX_PLAYER_BACK_088__) return;
  window.__MISIOFLIX_PLAYER_BACK_088__ = true;

  const route = '#/home';
  const ID = /^[a-f\d]{32}$/i;
  const redirected = new WeakSet();
  const playerRoute = () => /^#\/(video|playback|player)([?/]|$)/i.test(window.location.hash);
  const playerShell = '.videoPlayerContainer,.htmlvideoplayer,.videoPlayer,[data-testid="video-player"],.videoOsdTop,.osdHeader';
  let video = null, native = null, season = null, observer = null, pending = null;

  const api = () => window.ApiClient || window.ConnectionManager?.getApiClient?.();
  const compact = value => String(value || '').replace(/-/g, '').toLowerCase();

  function activeVideo() {
    return Array.from(document.querySelectorAll('video')).find(video =>
      (playerRoute() || (!video.ended && video.readyState >= 1)) &&
      (!video.getClientRects || video.getClientRects().length > 0) &&
      !video.closest?.('.hide,[hidden]'));
  }

  function playerBackButton(target) {
    const button = target?.closest?.('button[aria-label],button[title]');
    if (!button || button.disabled || button.getAttribute('aria-disabled') === 'true') return null;
    const label = button.getAttribute('aria-label') || button.getAttribute('title') || '';
    // Narrow to the native React toolbar's back button (not MisioFlix details).
    if (!/^(wstecz|back)$/i.test(label.trim())) return null;
    if (!button.querySelector('svg[data-testid="ArrowBackIcon"]')) return null;
    return button;
  }

  function authHeader(currentApi) {
    const token = typeof currentApi?.accessToken === 'function' ? currentApi.accessToken() : currentApi?.accessToken;
    if (typeof token !== 'string' || !token) return null;
    return `MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-player-back", Version="0.4.304", Token="${token.replace(/["\r\n]/g, '')}"`;
  }

  async function currentEpisode(currentApi, signal) {
    const auth = authHeader(currentApi);
    if (!auth) throw new Error('Brak autoryzacji Jellyfin');
    const deviceId = typeof currentApi?.deviceId === 'function' ? currentApi.deviceId() : currentApi?.deviceId;
    if (typeof deviceId !== 'string' || !deviceId.trim()) return null;
    const query = '?deviceId=' + encodeURIComponent(deviceId.trim());
    const response = await fetch('/MisioFlix/api/playback/current-episode' + query, {
      method: 'GET', headers: {Authorization:auth}, credentials:'same-origin', cache:'no-store', signal
    });
    if (response.status === 204) return null;
    if (!response.ok) throw new Error('HTTP ' + response.status);
    const item = await response.json();
    const id = compact(item?.itemId);
    return item?.type === 'Episode' && ID.test(id) ? id : null;
  }

  // Read the parent from Jellyfin itself. In particular, an episode reached
  // through Next in the player may be in a DIFFERENT season from the episode
  // whose details were open when playback began.
  async function seasonOfCurrentEpisode(currentApi, episodeId) {
    const userId = compact(currentApi?.getCurrentUserId?.());
    if (!ID.test(userId) || typeof currentApi?.getJSON !== 'function' ||
        typeof currentApi?.getUrl !== 'function') return null;
    const path = 'Users/' + encodeURIComponent(userId) + '/Items/' + encodeURIComponent(episodeId);
    const item = await currentApi.getJSON(currentApi.getUrl(path));
    if (compact(item?.Id) !== episodeId || String(item?.Type || '').toLowerCase() !== 'episode') return null;
    const seasonId = compact(item?.SeasonId || item?.ParentId);
    return ID.test(seasonId) ? seasonId : null;
  }

  function detailRoute(currentApi, itemId) {
    const serverId = typeof currentApi?.serverId === 'function' ? currentApi.serverId() : currentApi?.serverId;
    const sid = compact(serverId);
    return '#/details?id=' + encodeURIComponent(itemId) +
      (ID.test(sid) ? '&serverId=' + encodeURIComponent(sid) : '');
  }

  function cancelLookup() {
    if (pending) pending.abort();
    pending = null;
    if (season) {
      season.disabled = false;
      season.textContent = 'Sezon';
      season.title = 'Przejdź do sezonu oglądanego odcinka';
    }
  }

  function removeButton() {
    cancelLookup();
    season?.remove();
    season = native = null;
  }

  function release() {
    observer?.disconnect();
    observer = null;
    removeButton();
    video = null;
  }

  function consume(event) {
    event.preventDefault();
    event.stopPropagation();
    event.stopImmediatePropagation?.();
  }

  async function navigateToSeason(button, currentVideo) {
    if (pending || activeVideo() !== currentVideo || redirected.has(currentVideo)) return;
    const controller = new AbortController();
    const currentHash = window.location.hash;
    const currentSrc = currentVideo.currentSrc;
    pending = controller;
    button.disabled = true;
    button.textContent = 'Sezon';
    button.title = 'Ustalanie sezonu…';
    const stillCurrent = () => pending === controller && season === button &&
      button.isConnected && !controller.signal.aborted && window.location.hash === currentHash &&
      currentVideo.currentSrc === currentSrc && activeVideo() === currentVideo;
    try {
      const currentApi = api();
      const user = currentApi?.getCurrentUserId?.();
      const episodeId = await currentEpisode(currentApi, controller.signal);
      if (!stillCurrent()) return;
      const seasonId = episodeId && await seasonOfCurrentEpisode(currentApi, episodeId);
      if (!stillCurrent() || api() !== currentApi || currentApi?.getCurrentUserId?.() !== user) return;
      if (!seasonId) {
        button.textContent = 'Brak sezonu';
        button.title = 'Brak aktywnego odcinka lub dostępnego sezonu';
        return;
      }
      const destination = detailRoute(currentApi, seasonId);
      redirected.add(currentVideo);
      release();
      window.location.hash = destination;
    } catch (error) {
      if (stillCurrent()) {
        button.textContent = 'Sezon – ponów';
        button.title = 'Nie udało się ustalić sezonu. Spróbuj ponownie.';
        console.warn('[MisioFlix Player Season]', error?.message || error);
      }
    } finally {
      if (pending === controller) {
        pending = null;
        button.disabled = false;
      }
    }
  }

  function findNativeBack() {
    const candidates = Array.from(document.querySelectorAll('svg[data-testid="ArrowBackIcon"]'))
      .map(playerBackButton).filter(Boolean);
    const inPlayer = candidates.filter(button => button.closest(playerShell));
    if (inPlayer.length === 1) return inPlayer[0];
    const visible = candidates.filter(button => button.getClientRects().length > 0 && !button.closest('.hide,[hidden]'));
    // Never add a control next to a details-page Back underneath an overlay.
    return playerRoute() && visible.length === 1 ? visible[0] : null;
  }

  function sync() {
    const next = activeVideo();
    if (next && redirected.has(next)) { release(); return; }
    if (!next && !playerRoute()) { release(); return; }
    if (video !== next) { removeButton(); video = next || null; }
    if (!observer && document.body) {
      // Only while the player is present/loading. No document observer on Home.
      observer = new MutationObserver(() => {
        if (season?.isConnected && native?.isConnected &&
            native.nextElementSibling === season && video?.isConnected) return;
        sync();
      });
      observer.observe(document.body, {childList:true, subtree:true});
    }
    if (!video) { removeButton(); return; }
    if (season?.isConnected && native?.isConnected && native.nextElementSibling === season) return;
    removeButton();
    native = findNativeBack();
    if (!native) return;
    season = document.createElement('button');
    season.type = 'button';
    season.className = native.className;
    season.style.cssText = 'width:auto;min-width:0;padding-inline:10px;font-size:0.875rem;font-weight:600;white-space:nowrap;flex-shrink:0;';
    season.setAttribute('data-misioflix-player-season', '');
    season.setAttribute('aria-label', 'Sezon');
    season.setAttribute('aria-live', 'polite');
    season.textContent = 'Sezon';
    season.title = 'Przejdź do sezonu oglądanego odcinka';
    const button = season;
    button.addEventListener('click', event => {
      consume(event);
      if (season === button && video) void navigateToSeason(button, video);
    });
    native.insertAdjacentElement('afterend', button);
  }

  document.addEventListener('play', event => {
    if (event.target?.tagName !== 'VIDEO') return;
    redirected.delete(event.target);
    sync();
  }, true);
  document.addEventListener('loadedmetadata', event => {
    if (event.target?.tagName !== 'VIDEO') return;
    redirected.delete(event.target);
    cancelLookup();
    sync();
  }, true);
  document.addEventListener('emptied', event => {
    if (event.target === video) cancelLookup();
  }, true);
  window.addEventListener('misioflix-player-returned', release);
  window.addEventListener('hashchange', () => {
    release();
    if (playerRoute()) sync();
  });

  document.addEventListener('click', event => {
    const button = playerBackButton(event.target);
    if (!button) return;
    const currentVideo = activeVideo();
    if (!currentVideo) return;
    const alreadyHome = window.location.hash === route;
    if (alreadyHome && !redirected.has(currentVideo)) {
      release();
      return; // Jellyfin closes an overlay already on Home.
    }
    consume(event);
    if (alreadyHome || redirected.has(currentVideo)) return;
    redirected.add(currentVideo);
    release();
    window.location.hash = route;
  }, true);

  // The script may be injected before the player, or into an already open one.
  if (playerRoute()) sync();
})();
