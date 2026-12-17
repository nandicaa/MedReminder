// Fungsi browser untuk MedReminder yang tidak bisa dijalankan dari C#:
// kamera, kanvas foto, suara alarm, notifikasi, penyimpanan lokal, enkripsi foto, unduh berkas.
// Semua logika aplikasi ada di C# (MedReminder.UI dan MedReminder.Core); file ini dipanggil lewat IJSRuntime.

const here = new URL('.', import.meta.url).href;

/* ---------- Penyimpanan lokal ---------- */
export function lsGet(k) { try { return localStorage.getItem(k); } catch (e) { return null; } }
export function lsSet(k, v) { try { localStorage.setItem(k, v); return true; } catch (e) { return false; } }
export function lsDel(k) { try { localStorage.removeItem(k); } catch (e) { } }

/* ---------- Info perangkat ---------- */
export function timezone() { try { return Intl.DateTimeFormat().resolvedOptions().timeZone || ''; } catch (e) { return ''; } }
export function isSecure() { return !!window.isSecureContext; }
export async function headOk(path) {
  try { return (await fetch(new URL(path, here).href, { method: 'HEAD' })).ok; } catch (e) { return false; }
}
export function scrollTop() { window.scrollTo(0, 0); }
export function focusFirst(sel) {
  const el = document.querySelector(sel);
  if (el) { const f = el.querySelector('[autofocus], input, select, textarea, button'); if (f) f.focus(); }
}
export function blurActive() { if (document.activeElement && document.activeElement.blur) document.activeElement.blur(); }
export function isTyping() {
  const a = document.activeElement;
  return !!(a && a.closest && a.closest('form') && ['INPUT', 'SELECT', 'TEXTAREA'].includes(a.tagName));
}

// Memberi tahu C# saat halaman terlihat lagi, koneksi kembali, atau Esc ditekan
let watcher = null;
export function watch(dotnet) {
  watcher = dotnet;
  if (window.__mrWatch) return;
  window.__mrWatch = true;
  document.addEventListener('visibilitychange', () => { if (!document.hidden && watcher) watcher.invokeMethodAsync('OnVisible').catch(() => { }); });
  window.addEventListener('online', () => { if (watcher) watcher.invokeMethodAsync('OnVisible').catch(() => { }); });
  document.addEventListener('keydown', (e) => { if (e.key === 'Escape' && watcher) watcher.invokeMethodAsync('OnEscape').catch(() => { }); });
}
export function unwatch(dotnet) { if (watcher === dotnet) watcher = null; }

/* ---------- Suara dan notifikasi ---------- */
// AudioContext hanya boleh dinyalakan dari ketukan pengguna. Setiap ketukan di halaman ikut menyalakannya.
let actx = null;
function ensureAudio() {
  if (!actx) { try { actx = new (window.AudioContext || window.webkitAudioContext)(); } catch (e) { return; } }
  if (actx.state === 'suspended') actx.resume().catch(() => { });
}
document.addEventListener('click', (e) => {
  ensureAudio();
  const g = e.target.closest && e.target.closest('[data-mr-gesture]');
  if (g && g.dataset.mrGesture === 'notify') {
    try { if ('Notification' in window && Notification.permission === 'default') Notification.requestPermission(); } catch (x) { }
  }
}, true);
export function audioReady() { return !!actx && actx.state === 'running'; }
// Dering di browser: beberapa nada bawaan (dibuat dengan Web Audio) atau satu file audio pilihan pengguna
const SOUND_FILE_KEY = 'mr_sound_file';
function osc(out, type, freq, start, dur, peak, attack = 0.02, release = 0.25) {
  const o = actx.createOscillator(), g = actx.createGain();
  o.type = type; o.frequency.value = freq;
  g.gain.setValueAtTime(0, start);
  g.gain.linearRampToValueAtTime(peak, start + attack);
  g.gain.setValueAtTime(peak, start + Math.max(attack, dur - release));
  g.gain.linearRampToValueAtTime(0, start + dur);
  o.connect(g).connect(out); o.start(start); o.stop(start + dur + 0.02);
}
// Tiap nada: [lama detik, fungsi yang menyusun bunyinya]
const PRESETS = {
  // Bip dua nada bergantian (nada asli aplikasi)
  bip: [2.6, (out, t) => { for (let i = 0; i < 8; i++) osc(out, 'triangle', i % 2 ? 660 : 880, t + i * 0.32, 0.28, 0.22, 0.02, 0.1); }],
  // Lonceng: tiga pukulan, bunyi menggema pelan
  lonceng: [3.2, (out, t) => {
    for (let k = 0; k < 3; k++) {
      const s = t + k * 1.0;
      osc(out, 'sine', 784, s, 1.0, 0.22, 0.005, 0.95);
      osc(out, 'sine', 1568, s, 0.7, 0.08, 0.005, 0.65);
      osc(out, 'sine', 2093, s, 0.4, 0.04, 0.005, 0.35);
    }
  }],
  // Dering klasik: dua nada serentak, putus-putus seperti telepon
  klasik: [3.2, (out, t) => {
    for (let b = 0; b < 2; b++) for (let i = 0; i < 4; i++) {
      const s = t + b * 1.6 + i * 0.18;
      osc(out, 'sine', 440, s, 0.13, 0.2, 0.005, 0.03); osc(out, 'sine', 480, s, 0.13, 0.2, 0.005, 0.03);
    }
  }],
  // Lembut: empat nada naik, pelan dan tidak mengagetkan
  lembut: [4.2, (out, t) => {
    for (let r = 0; r < 2; r++) [523.25, 659.25, 783.99, 1046.5].forEach((f, i) => osc(out, 'sine', f, t + r * 2.1 + i * 0.4, 0.9, 0.2, 0.06, 0.7));
  }],
};
let fileAudio = null, fileTimer = null, fileStop = null;
function stopFile() {
  clearInterval(fileTimer); clearTimeout(fileStop);
  if (fileAudio) { try { fileAudio.pause(); } catch (e) { } fileAudio = null; }
}
function playFile(ramp) {
  const url = lsGet(SOUND_FILE_KEY);
  if (!url) return false;
  try {
    fileAudio = new Audio(url);
    fileAudio.volume = ramp ? 0.3 : 1;
    fileAudio.play().catch(() => { });
    if (ramp) { let v = 0.3; fileTimer = setInterval(() => { v = Math.min(1, v + 0.1); if (fileAudio) fileAudio.volume = v; }, 400); }
    fileStop = setTimeout(stopFile, 12000);
    return true;
  } catch (e) { return false; }
}
export function beep(preset, ramp) {
  if (!audioReady()) return false;
  stopFile();
  if (preset === 'file' && playFile(!!ramp)) return true;
  const [dur, make] = PRESETS[preset] || PRESETS.bip;
  const t0 = actx.currentTime;
  const master = actx.createGain();
  master.gain.setValueAtTime(ramp ? 0.3 : 1, t0);
  if (ramp) master.gain.linearRampToValueAtTime(1, t0 + dur * 0.8);
  master.connect(actx.destination);
  make(master, t0);
  return true;
}
export function stopSound() { stopFile(); }
// File audio dari <input type="file">, disimpan di browser ini (maksimal 1,2 MB)
export async function soundFromInput(el) {
  const f = el && el.files && el.files[0];
  if (!f) return { ok: false, name: null, error: 'Tidak ada file yang dipilih.' };
  if (!/^audio\//.test(f.type) && !/\.(mp3|wav|ogg|m4a|aac)$/i.test(f.name)) return { ok: false, name: null, error: 'Pilih file audio (mp3, wav, ogg, atau m4a).' };
  if (f.size > 1.2 * 1024 * 1024) return { ok: false, name: null, error: 'File terlalu besar (maksimal 1,2 MB). Pakai potongan nada yang lebih pendek.' };
  const url = await new Promise((res) => { const r = new FileReader(); r.onload = () => res(r.result); r.onerror = () => res(null); r.readAsDataURL(f); });
  if (!url || !lsSet(SOUND_FILE_KEY, url)) return { ok: false, name: null, error: 'Penyimpanan browser penuh. Hapus foto bukti lama atau pilih file yang lebih kecil.' };
  try { el.value = ''; } catch (e) { }
  return { ok: true, name: f.name, error: null };
}
export function soundFileExists() { return !!lsGet(SOUND_FILE_KEY); }
export function soundClear() { lsDel(SOUND_FILE_KEY); stopFile(); }
export function vibrate() { try { if (navigator.vibrate) navigator.vibrate([400, 200, 400]); } catch (e) { } }
export function notify(title, body, tag) {
  try { if ('Notification' in window && Notification.permission === 'granted') new Notification(title, { body, tag }); } catch (e) { }
}

/* ---------- Unduh berkas ---------- */
export function download(name, mime, text) {
  const a = document.createElement('a');
  a.href = URL.createObjectURL(new Blob([text], { type: mime }));
  a.download = name;
  document.body.appendChild(a); a.click(); a.remove();
  setTimeout(() => URL.revokeObjectURL(a.href), 2000);
}
export function openUrl(url) { window.open(url, '_blank', 'noopener'); }

/* ---------- Model analisis ---------- */
let analysisP = null;
function analysis() {
  if (!analysisP) {
    analysisP = new Promise((ok) => {
      if (window.MRAnalysis) return ok(window.MRAnalysis);
      const s = document.createElement('script');
      s.src = new URL('analysis.js', here).href;
      s.onload = () => ok(window.MRAnalysis || null);
      s.onerror = () => { analysisP = null; ok(null); };
      document.head.appendChild(s);
    });
  }
  return analysisP;
}
export async function preload(type) { const a = await analysis(); if (a) a.preload(type); }

/* ---------- Kamera ---------- */
let stream = null, video = null, big = null, pending = null;
export function camStop() {
  if (stream) { stream.getTracks().forEach((t) => t.stop()); stream = null; }
  video = null;
}
// "ok", "insecure" (bukan https/localhost), atau "denied"
export async function camStart(el) {
  camStop();
  try {
    if (!window.isSecureContext || !navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) return 'insecure';
    const s = await navigator.mediaDevices.getUserMedia({ video: { facingMode: 'user', width: { ideal: 720 } }, audio: false });
    if (!el || !document.contains(el)) { s.getTracks().forEach((t) => t.stop()); return 'closed'; }
    stream = s; video = el;
    el.srcObject = s;
    await el.play().catch(() => { });
    return 'ok';
  } catch (e) {
    return 'denied';
  }
}

function hash16(src) {
  const c = document.createElement('canvas'); c.width = 16; c.height = 16;
  const x = c.getContext('2d'); x.drawImage(src, 0, 0, 16, 16);
  const px = x.getImageData(0, 0, 16, 16).data, g = [];
  for (let i = 0; i < px.length; i += 4) g.push(px[i] * 0.3 + px[i + 1] * 0.59 + px[i + 2] * 0.11);
  const avg = g.reduce((a, b) => a + b, 0) / g.length;
  return g.map((v) => (v > avg ? '1' : '0')).join('');
}

// Ambil foto: foto besar TANPA dicerminkan untuk analisis (agar tulisan label terbaca),
// foto kecil dicerminkan seperti pratinjau untuk disimpan sebagai bukti.
// Mengembalikan { faces, faceBoxes, hash } atau null bila kamera belum siap.
export async function camSnap() {
  const v = video;
  if (!v || !v.videoWidth) return null;
  const bw = Math.min(960, v.videoWidth), bh = Math.round((v.videoHeight * bw) / v.videoWidth);
  big = document.createElement('canvas'); big.width = bw; big.height = bh;
  big.getContext('2d').drawImage(v, 0, 0, bw, bh);
  const w = 360, h = Math.round((bh * w) / bw);
  const c = document.createElement('canvas'); c.width = w; c.height = h;
  const cx = c.getContext('2d'); cx.translate(w, 0); cx.scale(-1, 1); cx.drawImage(big, 0, 0, w, h);
  pending = c.toDataURL('image/jpeg', 0.72);

  // Pemeriksaan wajah: model BlazeFace, cadangan FaceDetector bawaan browser
  let faces = null, boxes = [];
  const a = await analysis();
  const fr = a ? await a.countFaces(big) : null;
  if (fr) { faces = fr.count; boxes = fr.boxes; }
  else if ('FaceDetector' in window) {
    try { const f = await new window.FaceDetector({ fastMode: true, maxDetectedFaces: 3 }).detect(c); faces = f.length; } catch (e) { }
  }
  return { faces, faceBoxes: boxes, hash: hash16(c) };
}

// Isyarat pose (tangan dan wajah) dari foto terakhir, atau null bila model tidak tersedia (penilaiannya di C#)
export async function camPose() {
  const a = await analysis();
  if (!big || !a || !a.poseSignals) return null;
  return a.poseSignals(big);
}

// Data mentah untuk analisis obat dari foto terakhir (penilaiannya di C#)
export async function camSignals(type, faceBoxes) {
  const out = { bottle: null, text: null, grid: null, gridWidth: 0, gridHeight: 0, faceBoxes: [] };
  const a = await analysis();
  if (!big || !a || type === 'lain') return out;
  if (type === 'botol') out.bottle = await a.bottleScore(big);
  out.text = await a.readText(big);
  if (type !== 'botol') {
    const W = 160, H = Math.round((big.height / big.width) * W);
    const c = document.createElement('canvas'); c.width = W; c.height = H;
    const x = c.getContext('2d'); x.drawImage(big, 0, 0, W, H);
    const px = x.getImageData(0, 0, W, H).data;
    let s = '';
    for (let i = 0; i < px.length; i += 8192) s += String.fromCharCode.apply(null, px.subarray(i, i + 8192));
    out.grid = btoa(s); out.gridWidth = W; out.gridHeight = H;
    const sx = W / big.width, sy = H / big.height;
    out.faceBoxes = (faceBoxes || []).map((b) => [b[0] * sx, b[1] * sy, b[2] * sx, b[3] * sy]);
  }
  return out;
}
export function camForget() { big = null; pending = null; }

/* ---------- Foto bukti: dienkripsi AES-GCM, hanya di perangkat ini ---------- */
const b64e = (buf) => { const u = new Uint8Array(buf); let s = ''; for (let i = 0; i < u.length; i += 8192) s += String.fromCharCode.apply(null, u.subarray(i, i + 8192)); return btoa(s); };
const b64d = (s) => { const b = atob(s), u = new Uint8Array(b.length); for (let i = 0; i < b.length; i++) u[i] = b.charCodeAt(i); return u.buffer; };
async function photoKey() {
  const raw = lsGet('mr_photo_key');
  if (raw) return crypto.subtle.importKey('raw', b64d(raw), 'AES-GCM', false, ['encrypt', 'decrypt']);
  const k = await crypto.subtle.generateKey({ name: 'AES-GCM', length: 256 }, true, ['encrypt', 'decrypt']);
  lsSet('mr_photo_key', b64e(await crypto.subtle.exportKey('raw', k)));
  return k;
}
function photos(key) { try { return JSON.parse(lsGet(key) || '{}') || {}; } catch (e) { return {}; } }
// Simpan foto terakhir sebagai bukti dosis; false bila penyimpanan penuh
export async function photoCommit(key, doseId) {
  if (!pending) return false;
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const data = await crypto.subtle.encrypt({ name: 'AES-GCM', iv }, await photoKey(), new TextEncoder().encode(pending));
  const all = photos(key);
  all[doseId] = { iv: b64e(iv), data: b64e(data) };
  pending = null;
  return lsSet(key, JSON.stringify(all));
}
export function photoIds(key) { return Object.keys(photos(key)).map(Number); }
export function photoClear(key) { lsDel(key); }
// Tampilkan foto di elemen <img>; false bila foto hilang atau rusak
export async function photoShow(key, doseId, img) {
  const o = photos(key)[doseId];
  if (!o || !img) return false;
  try {
    const p = await crypto.subtle.decrypt({ name: 'AES-GCM', iv: new Uint8Array(b64d(o.iv)) }, await photoKey(), b64d(o.data));
    img.src = new TextDecoder().decode(p);
    return true;
  } catch (e) {
    return false;
  }
}
