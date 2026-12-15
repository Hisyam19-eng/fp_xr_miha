# Pembagian Tugas Tim (5 Orang) — Project XR FixIt (`fp_xr_miha`)

Dokumen ini disusun berdasarkan [rencanaku.md](rencanaku.md) serta struktur project Unity yang sudah ada (`Main_XR_FixIt.unity`, `LaptopDisassemblyManager`, `Kamar_Kosan_Room.prefab`, `MihaAssistantController`). Untuk detail alur cerita dan naskah audio, lihat [STORYBOARD.md](STORYBOARD.md) dan [AUDIO_SCRIPTS_AND_PROMPTS.md](AUDIO_SCRIPTS_AND_PROMPTS.md).

---

## Ringkasan Fitur yang Akan Dibangun
1. **3 Misi Perbaikan Laptop (Random per sesi):**
   - **Misi 1:** Mengganti Battery
   - **Misi 2:** Menambah RAM
   - **Misi 3:** Mengganti Pasta Termal CPU
2. **Alur Cerita & NPC:** Player bangun → NPC mengetok pintu → NPC meminta bantuan memperbaiki laptop (random dari 3 misi) → Player mengerjakan perbaikan → Penyerahan kembali / misi selesai.
3. **Lemari Interaktif & Stok Komponen:** Lemari di kamar kosan bisa dibuka dan berisi persediaan barang (pasta termal, baterai cadangan, RAM, dll.) yang bisa diambil dan dipasang ke laptop.
4. **Voice Acting (NPC & Player):** Dialog suara hasil rekaman *voice actress* untuk NPC dan Player, lengkap dengan subtitle.

---

## Pembagian Tugas 5 Anggota

### 1. Gameplay & Mission System Lead (Logika 3 Misi)
**Fokus:** Membuat sistem misi acak dan logika perbaikan khusus untuk tiap misi di atas `LaptopDisassemblyManager`.
- **Tugas:**
  - Membuat `MissionManager.cs` untuk memilih misi secara acak (Ganti Battery / Tambah RAM / Ganti Pasta Termal), melacak progres, dan menentukan kondisi misi selesai (*win condition*).
  - Mengadaptasi `LaptopDisassemblyManager.cs` & `LaptopDisassemblyPart.cs` agar mendukung:
    - Membedakan komponen **lama/rusak** yang dilepas dengan komponen **baru** yang diambil dari lemari (untuk Misi Battery & RAM).
    - Slot tambahan untuk **Tambah RAM** (jika slot kedua awalnya kosong) atau penggantian modul RAM.
    - Mekanik **Ganti Pasta Termal** (membersihkan pasta lama / mengoleskan pasta baru dari *syringe* pasta termal ke area CPU sebelum memasang heatsink kembali).
  - Menyediakan event/API status misi (mis. `OnMissionAssigned`, `OnMissionStepChanged`, `OnMissionCompleted`) untuk dipakai UI, Story NPC, dan Miha.
- **File Utama:** `Assets/Scripts/Gameplay/MissionManager.cs`, `Assets/Scripts/XR/LaptopDisassemblyManager.cs`, `Assets/Scripts/XR/LaptopDisassemblyPart.cs`.

---

### 2. Lemari Interaktif & Props Inventory
**Fokus:** Mengubah lemari statis menjadi objek interaktif yang bisa dibuka dan berisi komponen yang bisa diambil ke meja kerja.
- **Tugas:**
  - Memodifikasi lemari di `Assets/Prefabs/Kamar_Kosan_Room.prefab` (atau memisahkannya menjadi prefab `Lemari_Interactable.prefab`) agar pintu/lacinya bisa dibuka dan ditutup di VR & Desktop (`XRGrabInteractable` + `HingeJoint`, atau interaksi klik/trigger animasi buka-tutup).
  - Menata rak di dalam lemari dan menempatkan prefab stok barang:
    - Pasta termal CPU (*thermal paste syringe*)
    - Persediaan Battery laptop
    - Persediaan keping RAM
    - Komponen cadangan / properti pendukung lainnya
  - Membuat script `SparePartItem.cs` (bisa dipegang tangan VR/Desktop dan diletakkan/di-snap ke slot laptop yang sesuai, atau dikembalikan ke lemari).
- **File Utama:** `Assets/Prefabs/Kamar_Kosan_Room.prefab`, prefab-prefab barang lemari, `Assets/Scripts/XR/CabinetDoorController.cs`, `Assets/Scripts/XR/SparePartItem.cs`.

---

### 3. Story Flow, Dialog System & Voice Acting Integration
**Fokus:** Alur cerita pembuka, sistem dialog NPC & Player, serta integrasi rekaman suara dari *voice actress*.
- **Tugas:**
  - Merancang naskah dialog singkat untuk *voice actress* (opening bangun tidur, ketukan pintu, perkenalan NPC, 3 variasi permintaan misi, komentar saat misi berjalan/selesai).
  - Membuat `StorySequenceController.cs` untuk mengatur urutan kejadian awal:
    1. Player bangun (posisi/kamera awal bangun + efek *fade-in*).
    2. Suara ketukan pintu berulang sampai pintu dibuka / direspons.
    3. NPC muncul/masuk, berdialog dengan Player, dan memicu `MissionManager` untuk menentukan misi random.
  - Membuat `DialogueManager.cs` yang memutar `AudioClip` suara NPC dan Player secara bergantian sesuai urutan dialog, sekaligus menampilkan teks **Subtitle UI**.
  - Mengedit/memotong (*trim* & normalisasi volume) file audio rekaman *voice actress* menjadi `.wav`/`.ogg` siap pakai di Unity.
- **File Utama:** `Assets/Audio/Voice/`, `Assets/Audio/BGM/`, `Assets/Scripts/Story/StorySequenceController.cs`, `Assets/Scripts/Story/DialogueManager.cs`, `Assets/Scripts/Audio/BacksoundManager.cs`.

---

### 4. 3D Art, Character NPC & Animation
**Fokus:** Menyiapkan aset visual 3D, karakter NPC, barang isi lemari, dan animasi yang belum tersedia di project.
- **Tugas:**
  - Menyiapkan model 3D **NPC Pelanggan** (beserta rig & animasi dasar: *idle*, mengetok/menunggu di pintu, *talking*, menyerahkan/menerima laptop).
  - Membuat/menyiapkan model 3D barang-barang isi lemari yang belum ada di `Laptop_LOQ15IRX9`:
    - Tube/suntikan **Pasta Termal** + mesh/decal pasta termal di atas CPU (kondisi lama/kering vs baru).
    - **Battery** cadangan, **RAM** cadangan, serta kotak/wadah penyimpanan di lemari.
  - Menyiapkan animasi pintu lemari dan pintu kamar (jika perlu dibuka saat NPC mengetok), serta memastikan material & skala sesuai dengan kamar kosan (ringan untuk Pico 4).
  - Menambahkan animasi reaksi pada `Miha_Animator.controller` (opsional: ekspresi bicara/mendengarkan).
- **File Utama:** `Assets/Art/`, `Assets/Animations/`, `Assets/Prefabs/`.

---

### 5. XR Interaction Polish, Miha AI Context, UI & Build QA (Pico 4)
**Fokus:** Menyatukan semua fitur di VR (Pico 4) & Desktop, memperkaya konteks Miha, UI misi, serta testing & build.
- **Tugas:**
  - Memastikan interaksi mengambil barang dari lemari, membuka pintu, dan memasang komponen ke laptop di meja tetap nyaman untuk user di Pico 4 (termasuk mode duduk/berdiri via `ChairSeatController`).
  - Menghubungkan status misi aktif dari `MissionManager` ke `MihaAssistantController.cs` agar Miha bisa menjawab pertanyaan user sesuai misi yang sedang dikerjakan (mis. *"Cara pasang RAM gimana?"* atau *"Pasta termalnya di mana?"*).
  - Membuat UI/HUD ringkas (panel daftar misi aktif, indikator progres, subtitle dialog NPC/Player).
  - Bertanggung jawab atas **integrasi scene `Main_XR_FixIt.unity`**, pengujian di mode Desktop & Pico 4 APK build, serta pengecekan performa (*framerate* & audio).
- **File Utama:** `Assets/Scenes/Main_XR_FixIt.unity`, `Assets/Scripts/AI/MihaAssistantController.cs`, UI Prefabs.

---

## Aturan Kerja Git & Scene (Penting agar Tidak Konflik)
Karena Unity Scene (`.unity`) dan Prefab (`.prefab`) rawan *merge conflict* jika diedit bersamaan:
1. **Gunakan branch terpisah per anggota** (mis. `feat/mission-system`, `feat/cabinet-props`, `feat/story-voice`, `feat/3d-npc-assets`, `feat/xr-ui-qa`).
2. **Jangan mengedit `Main_XR_FixIt.unity` secara bersamaan.** Anggota 1–4 mengerjakan komponennya dalam **Prefab terpisah** atau scene uji coba masing-masing, lalu Anggota 5 menggabungkan ke `Main_XR_FixIt.unity`.
3. **Selalu commit file `.meta`** setiap kali menambah script, audio, atau aset 3D baru.

---

## Target Milestone Singkat
- **Minggu 1 (Fondasi & Aset):** Naskah voice acting selesai & mulai rekaman; model 3D NPC + isi lemari siap; kerangka `MissionManager` & pintu lemari interaktif berjalan.
- **Minggu 2 (Mekanik & Cerita):** 3 misi (Battery, RAM, Pasta) bisa diselesaikan dari awal sampai akhir; alur bangun → ketok pintu → dialog suara NPC/Player terpasang.
- **Minggu 3 (Integrasi & QA):** Seluruh prefab digabung ke `Main_XR_FixIt.unity`, Miha paham konteks misi, uji coba langsung di headset **Pico 4**, dan perbaikan bug.
