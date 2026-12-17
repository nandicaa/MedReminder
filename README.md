# MedReminder (C#)

Sistem pengingat minum obat dengan bukti swafoto, seluruhnya ditulis dalam **C# / .NET 10** dan dikerjakan di **VS Code**.

- **Aplikasi Android pasien** (.NET MAUI): alarm di HP tiap jadwal minum, diulang tiap 5 menit selama 30 menit, tetap berbunyi walau aplikasi ditutup.
- **Aplikasi pasien di browser**: fitur yang sama lewat website, untuk pasien tanpa Android (alarm berbunyi selama halaman terbuka).
- **Website pengawas**: keluarga atau perawat memantau kepatuhan, stok, dan dosis terlewat.
- **Server** (ASP.NET Core + MySQL): API, login, jadwal dosis, penanda dosis terlewat. Server dan website **dihosting**; aplikasi Android tinggal diisi alamat hostingnya.

## Isi folder

```
medreminder-csharp/
├── MedReminder.sln              Buka folder ini di VS Code; solusi dimuat otomatis
├── README.md
├── .vscode/                     Tugas: jalankan server, HTTPS, publish untuk hosting, bangun APK Android
├── Dockerfile, docker-compose.yml, .env.example    Untuk hosting di VPS dengan Docker
├── database/
│   ├── schema.sql               Buat database + tabel (XAMPP / komputer sendiri)
│   └── schema-hosting.sql       Tabel saja, untuk database yang dibuat di panel hosting
└── src/
    ├── MedReminder.Core/        Aturan minum (3x1), jadwal, zona waktu, model data, penilaian analisis foto, CSV
    ├── MedReminder.Server/      Server ASP.NET Core: API /api, website, login JWT, keamanan
    │   ├── Program.cs           Titik masuk
    │   ├── Endpoints/           Auth, obat, dosis (sinkronisasi swafoto), pengawas
    │   ├── Services/            Pembuat jadwal dosis, penanda terlewat tiap menit
    │   ├── Security/            Token JWT, hash password, batas percobaan masuk
    │   ├── Data/                Koneksi MySQL
    │   └── appsettings.json     Pengaturan database dan rahasia login
    ├── MedReminder.UI/          Tampilan Blazor (dipakai website DAN aplikasi Android)
    │   ├── Pages/               Halaman awal, aplikasi pasien, website pengawas
    │   ├── Services/            Logika pasien (antrean offline, alarm), klien API, format waktu
    │   └── wwwroot/             Tampilan (css), fungsi kamera/suara (js), model AI analisis foto (vendor, ±22 MB)
    └── MedReminder.Mobile/      Aplikasi Android (.NET MAUI)
        └── Platforms/Android/   Alarm (AlarmManager), notifikasi layar penuh, izin kamera, nyala ulang HP
```

Bagian yang memakai JavaScript hanya `MedReminder.UI/wwwroot/js` (akses kamera, suara, penyimpanan di browser) dan pustaka model AI di `wwwroot/vendor`. Semua logika aplikasi ada di C#.

## Yang perlu dipasang (sekali)

1. **.NET 10 SDK**: https://dotnet.microsoft.com/download
2. **VS Code** dengan ekstensi **C# Dev Kit** dan **.NET MAUI** (VS Code menawarkannya otomatis saat folder dibuka).
3. **MySQL**: XAMPP (cukup MySQL-nya) untuk mencoba di komputer.
4. Untuk aplikasi Android: jalankan tugas **Android: pasang workload MAUI** (atau `dotnet workload install maui-android`). Android SDK bisa dipasang lewat ekstensi .NET MAUI (perintah *.NET MAUI: Configure Android*) atau dengan memasang Android Studio.

## Menjalankan di komputer

1. Di XAMPP Control Panel, klik **Start** pada **MySQL**.
2. Buka `http://localhost/phpmyadmin` (Apache perlu menyala sebentar), tab **Import**, pilih `database/schema.sql`.
   Berkas ini menghapus tabel MedReminder lama lalu membuat ulang. Data dari versi JavaScript tidak bisa dipakai lagi karena cara penyimpanan password berubah.
3. Buka folder ini di VS Code. Jalankan **Terminal > Run Task... > MedReminder: jalankan server** (atau tekan `Ctrl+Shift+B`).
4. Buka `http://localhost:3000`. Untuk mengecek apakah database, model analisis, dan kamera siap, buka `http://localhost:3000/status` (halaman khusus pemasang, tidak ditampilkan ke pasien atau pengawas).
   - Aplikasi pasien: `http://localhost:3000/pasien`
   - Website pengawas: `http://localhost:3000/pengawas`

Pengaturan database ada di `src/MedReminder.Server/appsettings.json` (`ConnectionStrings:MedReminder`). Untuk XAMPP bawaan (user `root` tanpa password) tidak perlu diubah. Rahasia login untuk pengembangan sudah diisi di `appsettings.Development.json`.

Untuk debug dengan breakpoint: tab **Run and Debug**, pilih **Server MedReminder (debug)**.

## Aplikasi Android

1. Sambungkan HP dengan kabel USB dan aktifkan **USB debugging** (Pengaturan > Opsi pengembang).
2. Jalankan tugas **Android: jalankan di HP (USB)**. Untuk berkas APK yang bisa dibagikan: **Android: buat APK** (hasilnya di `src/MedReminder.Mobile/bin/Release/net10.0-android/publish/`, berkas `id.medreminder.app-Signed.apk`).
3. Di aplikasi, ketuk **Isi alamat**:
   - Server yang sudah dihosting: alamat website-nya, misalnya `medreminder.contoh.com` (otomatis memakai https).
   - Server di komputer sendiri: alamat IP komputer dan port, misalnya `192.168.1.5:3000` (lihat IP dengan `ipconfig`). HP dan komputer harus di Wi-Fi yang sama, dan Windows Firewall harus mengizinkan port 3000.
4. Masuk atau daftar sebagai pasien, lalu ikuti **Langkah awal**. **Aktifkan suara dan notifikasi** meminta izin notifikasi, alarm tepat waktu (Android 12 ke atas), dan layar penuh (Android 14 ke atas), lalu membunyikan alarm uji 3 detik kemudian.

Supaya pasien tidak perlu mengetik alamat, isi `DefaultServer` di `src/MedReminder.Mobile/MobileApiEndpoint.cs` dengan alamat hosting sebelum membangun APK.

Cara kerja di HP:

| Kejadian | Yang dilakukan aplikasi |
|---|---|
| Jadwal dimuat | Alarm 7 hari ke depan dijadwalkan dengan AlarmManager (bunyi pada jam minum + 5 ulangan tiap 5 menit) |
| Alarm tiba | Notifikasi layar penuh dengan suara alarm dan getar, tampil di atas layar kunci |
| Notifikasi diketuk | Aplikasi terbuka langsung di kamera untuk dosis itu |
| Swafoto diambil | Alarm dan notifikasi dosis itu dihentikan |
| HP dinyalakan ulang / jam diubah | Alarm dijadwalkan ulang |
| Tidak ada internet | Jadwal terakhir dan konfirmasi tersimpan di HP, dikirim saat tersambung lagi |

Beberapa merek HP (Xiaomi, Oppo, Vivo, Samsung dengan penghemat baterai) bisa menahan alarm. Kalau alarm terlambat, atur MedReminder ke **Tidak dibatasi** di pengaturan baterai.

## Hosting

Yang dihosting hanya **server** (`src/MedReminder.Server`) beserta database MySQL. Website pasien dan pengawas ikut di dalamnya. Syarat layanan hosting:

- mendukung **ASP.NET Core 10**,
- menyediakan **MySQL** (atau MariaDB),
- mengizinkan **WebSocket** (dipakai tampilan Blazor; di Plesk/IIS biasanya perlu dinyalakan),
- memberi **HTTPS** (wajib agar kamera bisa dipakai dari browser HP).

Pilihan yang umum:

**A. VPS dengan Docker** (paling mudah diatur sendiri)
1. Salin folder ini ke VPS. Salin `.env.example` menjadi `.env`, lalu ganti semua nilai `GANTI_...`.
2. Jalankan `docker compose up -d --build`. MySQL dibuat dan tabel diimpor otomatis. Website berjalan di port 8080.
3. Pasang domain dan HTTPS lewat Nginx, Caddy, atau panel VPS, diarahkan ke `http://localhost:8080`.

**B. Hosting Windows (Plesk/IIS) atau layanan cloud (misalnya Azure App Service)**
1. Jalankan tugas **MedReminder: siapkan untuk hosting (publish)**. Hasilnya di folder `publish/`.
2. Buat database MySQL di panel hosting, lalu impor `database/schema-hosting.sql` lewat phpMyAdmin.
3. Unggah isi folder `publish/` ke hosting.
4. Isi pengaturan di panel hosting (variabel lingkungan) atau di `appsettings.json` yang diunggah:

| Pengaturan | Isi |
|---|---|
| `ConnectionStrings__MedReminder` | `Server=...;Port=3306;Database=...;User ID=...;Password=...` dari panel hosting |
| `Jwt__Secret` | Teks acak minimal 32 karakter. Jangan pakai contoh dari README. |
| `TrustProxy` | `true` bila hosting memakai proxy (hampir selalu), supaya alamat IP pengguna dan https terbaca benar |

Server menolak berjalan bila `Jwt__Secret` belum diganti. Banyak layanan hosting memberi nomor port lewat variabel `PORT`; server memakainya otomatis.

## HTTPS di jaringan lokal (opsional)

Untuk mencoba kamera dari **browser** HP sebelum dihosting (aplikasi Android tidak membutuhkan ini):
1. Jalankan tugas **MedReminder: buat sertifikat HTTPS**.
2. Jalankan tugas **MedReminder: jalankan server (HTTPS)**.
3. Di HP buka `https://192.168.1.5:3443/pasien` (ganti dengan IP komputer) dan terima peringatan sertifikat sekali.

## Tampilan

Tampilan memakai **Bootstrap 5.3** dengan hiasan klinik (banner bergradasi, garis detak jantung, motif palang medis) (disimpan di `src/MedReminder.UI/wwwroot/lib/bootstrap`, jadi tetap jalan tanpa internet dan di Android) dengan warna medis:

- **Biru** (`#0b6fc2`) untuk bilah atas, tombol utama, dan identitas aplikasi (logo palang medis).
- **Kuning** hanya untuk "minum sekarang", **cyan** untuk sudah diminum, **merah** untuk terlewat.
- Tombol memakai kelas Bootstrap asli (`btn btn-primary`, `btn-outline-secondary`, `btn-sm`, ...). Warna disetel di bagian akhir `wwwroot/css/app.css`.
- Mode gelap mengikuti pengaturan perangkat. Tanpa animasi hias.
- Halaman `/status` memuat pemeriksaan sistem untuk pemasang.

## Dering alarm

Pengguna bisa memilih dering sendiri di tab **Pengawas** (bagian **Dering alarm**). Pilihan hanya berlaku di perangkat itu dan tidak dikirim ke server.

- **Android:** tombol **Pilih nada dering** membuka pemilih nada bawaan HP (nada alarm, nada dering, notifikasi, atau berkas musik sendiri). **Pakai nada bawaan HP** mengembalikan ke nada alarm HP. Android tidak mengizinkan nada kanal notifikasi diubah setelah dibuat, jadi tiap pilihan baru membuat kanal baru (`RingPrefs` dan `Notifications.RebuildChannel` di `MedReminder.Mobile/Platforms/Android`).
- **Browser:** empat nada bawaan (Bip, Lonceng, Dering klasik, Lembut) yang dibuat dengan Web Audio, atau **nada sendiri** dari file audio (mp3, wav, ogg, m4a; maksimal 1,2 MB, disimpan di browser). Tombol **Dengar** memperdengarkan tiap pilihan.
- **Getar** dan **volume naik pelan-pelan** (khusus browser) bisa dimatikan.

## Alur pemakaian

1. **Pengawas mendaftar** di website pengawas.
2. **Pasien mendaftar** di aplikasi Android atau browser dan menyetujui penggunaan data.
3. **Langkah awal**: tambah obat dengan aturan minum seperti `3x1`, aktifkan suara dan notifikasi, coba kamera, tautkan pengawas lewat email.
4. **Saat jadwal tiba**, alarm berbunyi dan diulang tiap 5 menit selama 30 menit. Pasien menekan **Ambil foto dan konfirmasi**, mengikuti tantangan pose, lalu berswafoto sambil memegang obat. **Swafoto wajib**; tidak ada pilihan melewatinya.
5. Aplikasi memeriksa wajah, foto duplikat, pose, dan obat di foto. Dosis tercatat diminum dan stok berkurang.
6. Lewat 30 menit tanpa swafoto, server mencatat dosis terlewat.
7. **Pengawas** melihat panel Perlu perhatian, kepatuhan, stok, jadwal hari ini, dan riwayat dosis termasuk hasil analisis.

## Jadwal dari aturan minum

Server membuat satu baris di tabel `doses` untuk setiap dosis: dosis pertama pada jam minum pertama, lalu tiap 24 jam dibagi kali sehari, menurut zona waktu pasien.

| Aturan | Jarak | Contoh dari 06:00 |
|---|---|---|
| 2x1 | 12 jam | 06:00, 18:00 |
| 3x1 | 8 jam | 06:00, 14:00, 22:00 |
| 4x1 | 6 jam | 06:00, 12:00, 18:00, 00:00 |

Angka kedua adalah jumlah tiap minum (`2x½` = setengah tablet). Saat obat diubah, hanya dosis mendatang yang dibuat ulang; dosis yang sedang jatuh tempo dan riwayat tidak berubah.

## Analisis foto

Model AI berjalan di perangkat pasien (di dalam aplikasi Android atau browser), tanpa internet. Penilaiannya ditulis dalam C# (`MedReminder.Core/Poses.cs` dan `MedReminder.Core/Analysis.cs`). Semua pemeriksaan selesai sebelum dosis dicatat.

| Pemeriksaan | Cara kerja | Bila gagal |
|---|---|---|
| Wajah | BlazeFace mencari wajah yang cukup besar. | Foto ditolak. |
| Foto duplikat | Sidik foto 16x16 dibandingkan dengan foto yang sudah tercatat. | Foto ditolak. |
| Pose acak | Satu dari 7 pose dipilih acak. Pose tangan (jempol, tanda V, telunjuk, telapak terbuka) diperiksa HandTrack dari bentuk jari. Pose wajah (tutup satu mata, buka mulut, kepala miring) diperiksa FaceMesh. | Diminta foto ulang. |
| Obat: botol (sirup) | CenterNet mencari botol, Tesseract (Indonesia dan Inggris) membaca label. Cukup salah satu: botol terlihat, atau label cocok dengan nama obat. | Diminta foto ulang. |
| Obat: pil, tablet, kapsul | Nama obat di kemasan, atau benda kecil mirip pil di telapak tangan. | Diminta foto ulang. |
| Obat: lainnya | Tidak diperiksa; cukup wajah dan pose. | |

Setelah 3 kali pose atau obat tidak terlihat, pasien boleh tetap mencatat dosis. Dosis itu **ditandai untuk pengawas**: tandanya terlihat di riwayat pengawas dan di daftar "Perlu perhatian". Jalan keluar ini ada supaya pasien yang benar-benar minum obat tidak tercatat terlewat hanya karena kamera atau model salah membaca, misalnya di ruangan gelap.

Bila model tidak bisa dimuat di perangkat, pemeriksaan pose dan obat dicatat "tidak diverifikasi" dan tidak menghalangi. Hasil ini membantu pengawas, tapi tidak membuktikan obat benar-benar ditelan.

Database lama diperbarui otomatis saat server dinyalakan (kolom `pose_check` dan `med_check`). Bila akun database tidak punya izin `ALTER`, jalankan `database/upgrade-pose-obat.sql` sekali.

## Keamanan

- Password disimpan sebagai hash PBKDF2 (ASP.NET Core Identity). Setelah 8 kali password salah dalam 15 menit, percobaan masuk ditahan 15 menit; pendaftaran dibatasi 10 per jam per alamat.
- Login memakai token JWT (HS256) yang berlaku 7 hari.
- Header keamanan di setiap jawaban; data API tidak disimpan di cache; HSTS saat memakai https.
- Pengawas hanya bisa membuka pasien yang menautkannya. Foto bukti tidak pernah dikirim ke server; di perangkat, foto disimpan terenkripsi (AES-GCM).
- Server memberi stempel waktunya sendiri pada setiap konfirmasi dan mencatat bila jam perangkat selisih lebih dari 5 menit.

## Daftar API

Semua alamat diawali `/api`. Kecuali daftar, masuk, dan cek kesehatan, kirim header `Authorization: Bearer <token>`. Data JSON memakai nama `snake_case` dan waktu UTC.

| Metode | Alamat | Untuk | Isi |
|---|---|---|---|
| GET | `/health` | semua | Cek server dan tabel database |
| POST | `/auth/register` | semua | `{ name, email, password, role, consent, timezone }` |
| POST | `/auth/login` | semua | `{ email, password, role }` → `{ token, user }` |
| GET | `/auth/me` | semua | Akun yang sedang masuk |
| GET | `/medications` | pasien | Obat aktif, jam minum, stok cukup berapa hari |
| POST | `/medications` | pasien | `{ name, type, unit, note, rule, first_time, start_date, duration_days, stock, min_stock }` |
| PUT | `/medications/{id}` | pasien | Ubah obat |
| POST | `/medications/{id}/refill` | pasien | `{ amount }` tambah stok |
| DELETE | `/medications/{id}` | pasien | Nonaktifkan obat |
| GET | `/doses?from=ISO&to=ISO` | pasien | Jadwal dosis (maks. 14 hari) |
| GET | `/doses/history?days=30` | pasien | Riwayat dan kepatuhan |
| POST | `/doses/sync` | pasien | Konfirmasi swafoto `{ sent_at, updates: [{ dose_id, status: "diminum", device_time, pose, face_check, pose_check, med_check, analysis, analysis_confidence }] }` |
| GET/POST | `/links` | pasien | Lihat / tautkan pengawas `{ email }` |
| DELETE | `/links/{supervisorId}` | pasien | Lepas tautan |
| GET | `/supervisor/overview` | pengawas | Perlu perhatian + ringkasan pasien |
| GET | `/supervisor/patients/{id}` | pengawas | Detail pasien |
| GET | `/supervisor/patients/{id}/doses` | pengawas | Riwayat maks. 100 dosis, filter `days`, `status`, `medication_id`, `warning=1` |

## Catatan

- Aplikasi pasien di browser berjalan lewat sambungan langsung ke server (Blazor Server). Kalau internet putus, halaman menampilkan pesan menyambung kembali; mode offline penuh hanya ada di aplikasi Android.
- Kalau `dotnet build MedReminder.sln` gagal karena workload MAUI belum dipasang, bangun server saja dengan tugas **MedReminder: jalankan server**, atau pasang workload dengan tugas **Android: pasang workload MAUI**.
