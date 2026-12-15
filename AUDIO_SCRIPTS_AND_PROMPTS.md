# Script Voice Acting (ElevenLabs) & Prompt Backsound (Suno AI)

Dokumen ini berisi naskah siap pakai untuk di-generate di **ElevenLabs** (2 karakter terpisah: **Miha** dan **Klien**) serta prompt instrumental untuk **Suno AI** (2 Backsound).

Setelah file `.mp3` / `.wav` selesai di-generate, simpan di folder `Assets/Audio/Voice/` dan `Assets/Audio/BGM/` (atau kirimkan ke repo) sesuai penamaan file di bawah agar mudah dipasang ke `StorySequenceController` dan `BacksoundManager`.

---

## 1. Script ElevenLabs — Suara Miha (Asisten Robot)
> **Saran Voice ElevenLabs:** Suara perempuan muda yang ramah, ceria, ekspresif, sedikit enerjik (gaya asisten AI / companion). Bahasa: Indonesia.

### `miha_01_wakeup.mp3` (Act 1 — Bangun Tidur)
```text
Halo selamat siang.. gimana tidurmu hari ini? Nyenyak?? Ayo bangun, masih ada kerjaan dan laptop klien yang harus dikerjain..
```

### `miha_02_door_reminder.mp3` (Act 2 — Opsional jika player lama tidak buka pintu)
```text
Eh, kayaknya ada yang ngetok pintu tuh. Coba dicek dulu, mungkin kliennya udah datang.
```

### `miha_03_ready_to_start.mp3` (Act 3 — Di depan laptop sebelum mulai kerja)
```text
Sudah siap.. kita mulai!
```

### `miha_04_mission_done.mp3` (Act 4 — Misi selesai)
```text
Mantap! Laptopnya udah beres dan aman. Kerja bagus!
```

---

## 2. Script ElevenLabs — Suara Klien / NPC Pelanggan
> **Saran Voice ElevenLabs:** Suara kasual mahasiswa/pekerja (berbeda karakter suara dengan Miha), nada agak khawatir/mengeluh di awal lalu lega di akhir. Bahasa: Indonesia.

### `client_01_greeting.mp3` (Act 2 — Pembuka setelah pintu dibuka)
```text
Permisi, Kak! Maaf mengganggu istirahatnya, saya mau minta tolong servis laptop nih.
```

### `client_02_complaint_battery.mp3` (Variasi Misi 1 — Ganti Baterai)
```text
Jadi gini, laptop saya baterainya udah drop parah. Baru dicabut dari charger sebentar aja langsung mati. Tolong diganti baterainya ya, Kak.
```

### `client_02_complaint_ram.mp3` (Variasi Misi 2 — Tambah RAM)
```text
Jadi gini, laptop saya belakangan lemot banget buat buka banyak aplikasi sekaligus. Tolong ditambahin RAM-nya ya, Kak, biar nggak nge-lag lagi.
```

### `client_02_complaint_paste.mp3` (Variasi Misi 3 — Repasta CPU)
```text
Jadi gini, laptop saya gampang banget panas, kipasnya sampai kenceng banget terus tiba-tiba nge-lag. Kayaknya perlu di-repasta deh CPU-nya, tolong dicek ya, Kak.
```

### `client_03_thanks.mp3` (Act 4 — Penutup setelah misi selesai)
```text
Wah, makasih banyak ya, Kak! Laptopnya sekarang udah normal lagi. Sangat membantu!
```

---

## 3. Prompt Suno AI — 2 Backsound (Instrumental Only)
> **Pengaturan Penting di Suno AI:**
> - Aktifkan toggle **Instrumental** (tanpa vokal/lirik sama sekali).
> - Pilih model terbaru (mis. v3.5 / v4) agar instrumen bersih dan tidak bertabrakan dengan suara dialog TTS/ElevenLabs.

### BGM 1 — Fase Bangun Tidur / Santai (`bgm_01_wakeup_chill.mp3`)
Digunakan saat player baru bangun tidur, berinteraksi di kamar, hingga sebelum mulai memperbaiki laptop.

**Prompt Suno AI (Copy-Paste):**
```text
Warm cozy lo-fi chillhop, gentle Rhodes electric piano, soft acoustic guitar pluck, light vinyl crackle, relaxing afternoon bedroom atmosphere, calm and welcoming, slow 80 BPM, seamless background music, instrumental only, no vocals
```

---

### BGM 2 — Fase Mengerjakan / Repair Mode (`bgm_02_repair_focus.mp3`)
Digunakan setelah Miha berkata *"Sudah siap.. kita mulai!"* selama proses membongkar dan memperbaiki laptop.

**Prompt Suno AI (Copy-Paste):**
```text
Soft productive lo-fi electronic focus music, subtle marimba and warm synth plucks, light steady percussive groove, clean tech workshop vibe, calm concentration without distraction, 98 BPM, loop-friendly background music, instrumental only, no vocals
```
