-- Pembaruan untuk database MedReminder yang dibuat sebelum fitur email, lupa password, jam minum sendiri,
-- dan mode pendamping. Data lama TIDAK dihapus.
--
-- Server juga menjalankan perubahan ini sendiri saat dinyalakan. File ini untuk dijalankan manual,
-- misalnya bila akun database di hosting tidak punya izin ALTER / CREATE.
-- Aman dijalankan berkali-kali: kolom, indeks, dan tabel yang sudah ada dilewati.
--
-- Cara pakai: pilih database medreminder di phpMyAdmin -> tab Import -> pilih file ini -> Import.
-- Atau: mysql -u root -p medreminder < upgrade-fitur-baru.sql

DROP PROCEDURE IF EXISTS mr_tambah_kolom;
DROP PROCEDURE IF EXISTS mr_tambah_indeks;

DELIMITER //
CREATE PROCEDURE mr_tambah_kolom(IN tabel VARCHAR(64), IN kolom VARCHAR(64), IN definisi VARCHAR(255))
BEGIN
  IF NOT EXISTS (SELECT 1 FROM information_schema.COLUMNS
                 WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = tabel AND COLUMN_NAME = kolom) THEN
    SET @sql = CONCAT('ALTER TABLE `', tabel, '` ADD COLUMN `', kolom, '` ', definisi);
    PREPARE s FROM @sql; EXECUTE s; DEALLOCATE PREPARE s;
    -- Dosis terlewat yang sudah ada sebelum fitur email tidak dikirim lagi
    IF tabel = 'doses' AND kolom = 'notified' THEN
      UPDATE doses SET notified = 1 WHERE status = 'terlewat';
    END IF;
  END IF;
END //
CREATE PROCEDURE mr_tambah_indeks(IN tabel VARCHAR(64), IN indeks VARCHAR(64), IN definisi VARCHAR(255))
BEGIN
  IF NOT EXISTS (SELECT 1 FROM information_schema.STATISTICS
                 WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = tabel AND INDEX_NAME = indeks) THEN
    SET @sql = CONCAT('ALTER TABLE `', tabel, '` ADD KEY `', indeks, '` ', definisi);
    PREPARE s FROM @sql; EXECUTE s; DEALLOCATE PREPARE s;
  END IF;
END //
DELIMITER ;

-- Kolom dari pembaruan pose dan obat (upgrade-pose-obat.sql), ikut di sini supaya cukup satu file
CALL mr_tambah_kolom('doses', 'pose_check', "ENUM('ok','tidak_cocok','tidak_diverifikasi') NULL AFTER face_check");
CALL mr_tambah_kolom('doses', 'med_check', "ENUM('ok','tidak_terdeteksi','tidak_diperiksa') NULL AFTER pose_check");

-- Fitur baru
CALL mr_tambah_kolom('users', 'notify_email', 'TINYINT(1) NOT NULL DEFAULT 1 AFTER consent_at');
CALL mr_tambah_kolom('medications', 'custom_times', 'TINYINT(1) NOT NULL DEFAULT 0 AFTER schedule_times');
CALL mr_tambah_kolom('medications', 'every_days', 'TINYINT UNSIGNED NOT NULL DEFAULT 1 AFTER custom_times');
CALL mr_tambah_kolom('doses', 'confirmed_by', 'INT UNSIGNED NULL AFTER analysis_confidence');
CALL mr_tambah_kolom('doses', 'notified', 'TINYINT(1) NOT NULL DEFAULT 0 AFTER confirmed_by');
CALL mr_tambah_kolom('supervisor_links', 'can_confirm', 'TINYINT(1) NOT NULL DEFAULT 0 AFTER supervisor_id');
CALL mr_tambah_indeks('doses', 'idx_dose_notify', '(status, notified, scheduled_at)');

DROP PROCEDURE mr_tambah_kolom;
DROP PROCEDURE mr_tambah_indeks;

CREATE TABLE IF NOT EXISTS email_outbox (
  id          BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
  to_email    VARCHAR(190) NOT NULL,
  subject     VARCHAR(200) NOT NULL,
  body_text   TEXT NOT NULL,
  created_at  DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  next_try_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  attempts    TINYINT UNSIGNED NOT NULL DEFAULT 0,
  sent_at     DATETIME NULL,
  last_error  VARCHAR(255) NULL,
  KEY idx_outbox_pending (sent_at, next_try_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS password_resets (
  id          BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
  user_id     INT UNSIGNED NOT NULL,
  token_hash  CHAR(64) NOT NULL,
  expires_at  DATETIME NOT NULL,
  used_at     DATETIME NULL,
  created_at  DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  UNIQUE KEY uq_reset_token (token_hash),
  KEY idx_reset_user (user_id),
  CONSTRAINT fk_reset_user FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
