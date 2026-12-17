/* MisioFlix — Jellyfin Web player toolbar Back -> Home.
 * Only intercepts the native ArrowBackIcon while a visible video is playing.
 * One direct route transition, no episode/season lookup, browser history,
 * player stop override, timers or full-page reload. Jellyfin owns its native
 * playback teardown and reporting; Home owns its saved position restoration.
 */
(() => {
  'use strict';
  if (window.__MISIOFLIX_PLAYER_BACK_088__) return;
  window.__MISIOFLIX_PLAYER_BACK_088__ = true;

  const route = '#/home';
  // Reject duplicate clicks as the native player tears down. Weak references
  // do not retain discarded video elements. Playback in a reused video resets
  // the marker, including overlays that do not change the underlying hash.
  const redirected = new WeakSet();

  function activeVideo() {
    const playerRoute = /^#\/(video|playback|player)([?/]|$)/i.test(window.location.hash);
    return Array.from(document.querySelectorAll('video')).find(video =>
      (playerRoute || (!video.ended && video.readyState >= 1)) &&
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

  document.addEventListener('play', event => {
    redirected.delete(event.target);
  }, true);

  document.addEventListener('click', event => {
    const button = playerBackButton(event.target);
    if (!button) return;
    const video = activeVideo();
    if (!video) return;
    const alreadyHome = window.location.hash === route;
    // A native overlay opened on Home may not change the hash. In that case
    // Jellyfin must close it itself; assigning the same hash would do nothing.
    if (alreadyHome && !redirected.has(video)) return;
    event.preventDefault();
    event.stopPropagation();
    event.stopImmediatePropagation?.();
    if (alreadyHome) return;
    redirected.add(video);
    window.location.hash = route;
  }, true);
})();
