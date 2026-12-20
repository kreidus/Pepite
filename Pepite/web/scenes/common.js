// Shared helpers for Pépite's built-in scenes.
const P = new URLSearchParams(location.search);
const param = (k, d) => (P.has(k) ? P.get(k) : d);
const num = (k, d) => { const v = parseFloat(param(k, d)); return isNaN(v) ? d : v; };
const bool = (k, d) => { const v = param(k, d ? '1' : '0'); return v === '1' || v === 'true'; };
const hex = (k, d) => { let v = param(k, d); if (!v.startsWith('#')) v = '#' + v; return v; };
const rgb = h => { const n = parseInt(h.slice(1), 16); return [(n >> 16) & 255, (n >> 8) & 255, n & 255]; };

// Audio: 128 values (64 left + 64 right), smoothed. bass/mid/treble in 0..1.
const audio = { data: new Array(128).fill(0), bass: 0, mid: 0, treble: 0, level: 0 };
if (window.wallpaperRegisterAudioListener) {
  window.wallpaperRegisterAudioListener(a => {
    audio.data = a;
    const band = (from, to) => { let s = 0; for (let i = from; i < to; i++) s += (a[i] + a[i + 64]) / 2; return s / (to - from); };
    audio.bass = band(0, 6); audio.mid = band(6, 24); audio.treble = band(24, 64);
    audio.level = band(0, 64);
  });
}

// Mouse in CSS pixels; null until the mouse moves over the desktop.
const mouse = { x: null, y: null, down: false };
addEventListener('mousemove', e => { mouse.x = e.clientX; mouse.y = e.clientY; });
addEventListener('mousedown', () => { mouse.down = true; });
addEventListener('mouseup', () => { mouse.down = false; });

// Animation loop capped at `fps`, sleeping while the wallpaper is paused.
function run(frame, fps = 60) {
  let last = 0;
  const step = t => {
    if (window.pepite && window.pepite.paused) { setTimeout(() => requestAnimationFrame(step), 300); return; }
    if (t - last >= 1000 / fps - 2) { const dt = Math.min(0.1, (t - last) / 1000 || 0); last = t; frame(dt, t / 1000); }
    requestAnimationFrame(step);
  };
  requestAnimationFrame(step);
}
