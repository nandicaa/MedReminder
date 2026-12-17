// Model AI yang berjalan di perangkat pasien (tanpa internet), dipakai dari C# lewat mr.js.
// File ini hanya menjalankan model; penilaian hasil (nama obat cocok atau tidak, perkiraan pil,
// tingkat keyakinan) ada di C#: MedReminder.Core/Analysis.cs.
//
//   countFaces(canvas)  : jumlah wajah besar (BlazeFace)
//   bottleScore(canvas) : skor deteksi "bottle" 0..1 (CenterNet COCO)
//   readText(canvas)    : teks label (Tesseract, bahasa Indonesia + Inggris)
//   poseSignals(canvas) : isyarat tangan dan wajah untuk memeriksa pose (HandTrack + FaceMesh)
window.MRAnalysis = (() => {
  const script = document.currentScript;
  const BASE = new URL('../vendor/', script ? script.src : location.href).href;

  let humanP = null;
  function loadHuman() {
    if (!humanP) {
      humanP = (async () => {
        const mod = await import(BASE + 'human/human.esm.js');
        const Human = mod.Human || mod.default;
        const config = {
          modelBasePath: BASE + 'models/',
          debug: false, async: true, warmup: 'none', cacheSensitivity: 0, filter: { enabled: false },
          face: {
            enabled: true,
            detector: { modelPath: 'blazeface.json', rotation: false, maxDetected: 3, minConfidence: 0.45, return: false },
            mesh: { enabled: false, modelPath: 'facemesh.json' }, iris: { enabled: false }, emotion: { enabled: false }, description: { enabled: false },
            antispoof: { enabled: false }, liveness: { enabled: false }, attention: { enabled: false },
          },
          body: { enabled: false }, gesture: { enabled: false }, segmentation: { enabled: false },
          // Tangan dan face mesh hanya dipakai untuk memeriksa pose (lihat poseSignals)
          hand: {
            enabled: false, rotation: true, minConfidence: 0.4, iouThreshold: 0.2, maxDetected: 2, landmarks: true,
            detector: { modelPath: 'handtrack.json' }, skeleton: { modelPath: 'handlandmark-lite.json' },
          },
          object: { enabled: false, modelPath: 'centernet.json', minConfidence: 0.2, maxDetected: 10 },
        };
        let human;
        // WebGL dulu (cepat); kalau tidak ada, pakai CPU
        for (const backend of ['webgl', 'cpu']) {
          try {
            human = new Human({ ...config, backend });
            await human.load();
            await human.tf.ready();
            break;
          } catch (e) { human = null; }
        }
        if (!human) throw new Error('Model tidak bisa dimuat di perangkat ini');
        return human;
      })();
      humanP.catch(() => { humanP = null; });
    }
    return humanP;
  }

  function withTimeout(p, ms) {
    return Promise.race([p, new Promise((_, no) => setTimeout(() => no(new Error('timeout')), ms))]);
  }

  // { count, boxes } atau null kalau model tidak tersedia
  async function countFaces(canvas) {
    try {
      const human = await withTimeout(loadHuman(), 30000);
      const r = await withTimeout(human.detect(canvas, { face: { enabled: true, mesh: { enabled: false } }, hand: { enabled: false }, gesture: { enabled: false }, object: { enabled: false } }), 15000);
      // Swafoto berisi wajah yang besar. Wajah kecil (mis. huruf O pada label) diabaikan supaya tidak salah terdeteksi.
      const minW = canvas.width * 0.12;
      const faces = (r.face || []).filter((f) => f.box && f.box[2] >= minW && (f.score === undefined || f.score >= 0.5));
      return { count: faces.length, boxes: faces.map((f) => f.box) };
    } catch (e) {
      return null;
    }
  }

  // Skor botol 0..1, atau -1 kalau model tidak tersedia
  async function bottleScore(canvas) {
    try {
      const human = await withTimeout(loadHuman(), 30000);
      const r = await withTimeout(human.detect(canvas, { face: { enabled: false }, hand: { enabled: false }, gesture: { enabled: false }, object: { enabled: true } }), 25000);
      let best = 0;
      for (const o of r.object || []) if (o.label === 'bottle' && o.score > best) best = o.score;
      return best;
    } catch (e) {
      return -1;
    }
  }

  // Isyarat untuk memeriksa pose (penilaiannya di C#: MedReminder.Core/Poses.cs).
  // Foto TIDAK dicerminkan, jadi kiri-kanan sesuai sudut pandang kamera.
  // { hands: ["thumbs up", ...], face: ["blink left eye", "mouth 34% open", ...], roll: derajat, handCount, faceFound }
  // atau null bila model tidak bisa dimuat di perangkat ini.
  // Catatan: Human menyimpan setelan setiap panggilan detect(), jadi setiap fungsi menyebut semua modul yang dipakai.
  async function poseSignals(canvas) {
    try {
      const human = await withTimeout(loadHuman(), 30000);
      const r = await withTimeout(human.detect(canvas, {
        face: { enabled: true, mesh: { enabled: true }, detector: { rotation: true, return: false } },
        hand: { enabled: true }, gesture: { enabled: true }, object: { enabled: false },
      }), 25000);
      const minW = canvas.width * 0.12;
      const faces = (r.face || []).filter((f) => f.box && f.box[2] >= minW);
      faces.sort((a, b) => b.box[2] - a.box[2]);
      const main = faces.length ? (r.face || []).indexOf(faces[0]) : -1;
      const g = r.gesture || [];
      const roll = main >= 0 && faces[0].rotation && faces[0].rotation.angle ? faces[0].rotation.angle.roll * 180 / Math.PI : null;
      return {
        hands: g.filter((x) => 'hand' in x).map((x) => String(x.gesture)),
        face: g.filter((x) => 'face' in x && x.face === main).map((x) => String(x.gesture)),
        roll, handCount: (r.hand || []).length, faceFound: main >= 0,
      };
    } catch (e) {
      return null;
    }
  }

  let ocrP = null;
  function loadScript(src) {
    return new Promise((ok, fail) => {
      const s = document.createElement('script');
      s.src = src; s.onload = ok; s.onerror = () => fail(new Error('Gagal memuat ' + src));
      document.head.appendChild(s);
    });
  }
  function loadOcr() {
    if (!ocrP) {
      ocrP = (async () => {
        if (!window.Tesseract) await loadScript(BASE + 'tesseract/tesseract.min.js');
        return window.Tesseract.createWorker(['ind', 'eng'], 1, {
          workerPath: BASE + 'tesseract/worker.min.js',
          corePath: BASE + 'tesseract/core',
          langPath: BASE + 'tesseract/lang',
          gzip: true,
          logger: () => {},
        });
      })();
      ocrP.catch(() => { ocrP = null; });
    }
    return ocrP;
  }

  // Teks label, atau null kalau tidak bisa dibaca
  async function readText(canvas) {
    try {
      const worker = await withTimeout(loadOcr(), 30000);
      const { data } = await withTimeout(worker.recognize(canvas), 30000);
      return data && data.text ? data.text : '';
    } catch (e) {
      return null;
    }
  }

  // Mulai memuat model di latar belakang saat kamera dibuka, supaya pemeriksaan lebih cepat
  function preload(type) {
    loadHuman().catch(() => {});
    if (type === 'botol' || type === 'pil') setTimeout(() => loadOcr().catch(() => {}), 500);
  }

  return { countFaces, bottleScore, readText, poseSignals, preload };
})();
