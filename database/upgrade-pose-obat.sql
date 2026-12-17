-- Pembaruan untuk database MedReminder yang dibuat sebelum pemeriksaan pose dan obat ditambahkan.
-- Server menjalankan perubahan ini sendiri saat dinyalakan. File ini untuk dijalankan manual bila
-- akun database server tidak punya izin ALTER. Jalankan sekali saja.
ALTER TABLE doses
  ADD COLUMN pose_check ENUM('ok','tidak_cocok','tidak_diverifikasi') NULL AFTER face_check,
  ADD COLUMN med_check  ENUM('ok','tidak_terdeteksi','tidak_diperiksa') NULL AFTER pose_check;
