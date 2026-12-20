// Pépite bridge, injected into every web and scene wallpaper before the page's own scripts.
// - window.wallpaperRegisterAudioListener(cb): cb receives 128 values in 0..1
//   (64 bands for the left channel, then 64 for the right), about 30 times a second.
// - window.pepite.paused: true while the wallpaper is paused (fullscreen game, user pause).
//   window.wallpaperPropertyListener.setPaused(bool) is also called if the page defines it.
// - Mouse moves and clicks on the empty desktop arrive as regular pointer/mouse events.
(() => {
  if (window.pepite) return;
  const audioListeners = [];
  let paused = false;

  window.pepite = { get paused() { return paused; } };

  window.wallpaperRegisterAudioListener = cb => {
    if (typeof cb !== 'function') return;
    audioListeners.push(cb);
    try { chrome.webview.postMessage('audio:on'); } catch (e) {}
  };

  function fire(kind, x, y) {
    const target = document.elementFromPoint(x, y) || document.body || document.documentElement;
    if (!target) return;
    const init = { clientX: x, clientY: y, screenX: x, screenY: y, bubbles: true, cancelable: true,
                   view: window, button: 0, buttons: kind === 'down' ? 1 : 0, pointerType: 'mouse', isPrimary: true };
    const types = kind === 'move' ? ['pointermove', 'mousemove']
                : kind === 'down' ? ['pointerdown', 'mousedown']
                : ['pointerup', 'mouseup', 'click'];
    for (const t of types) {
      const E = t.startsWith('pointer') && window.PointerEvent ? PointerEvent : MouseEvent;
      target.dispatchEvent(new E(t, init));
    }
  }

  try {
    chrome.webview.addEventListener('message', ev => {
      const m = ev.data;
      if (!m || typeof m !== 'object') return;
      if (m.type === 'audio') {
        for (const cb of audioListeners) { try { cb(m.data); } catch (e) {} }
      } else if (m.type === 'pause') {
        paused = !!m.value;
        const l = window.wallpaperPropertyListener;
        if (l && typeof l.setPaused === 'function') { try { l.setPaused(paused); } catch (e) {} }
        window.dispatchEvent(new CustomEvent('pepite-pause', { detail: paused }));
      } else if (m.type === 'mouse') {
        const r = window.devicePixelRatio || 1;
        fire(m.kind, m.x / r, m.y / r);
      }
    });
  } catch (e) {}
})();
