# Storyboard & Alur Cerita — XR FixIt (`fp_xr_miha`)

Dokumen ini menjadi acuan bersama tim untuk alur cerita (**Opsi B: Miha + Klien Ketok Pintu**), transisi 2 backsound, dan integrasi dengan sistem misi (`MissionManager`).

---

## Diagram Alur Cerita (Flowchart)

```mermaid
flowchart LR
    A["1. Bangun Tidur\n(BGM 1: Chill/Santai)"] --> B["Miha Menyapa\n'Halo selamat siang...'"]
    B --> C["2. Suara Ketukan Pintu\n(Loop sampai direspons)"]
    C --> D["3. Klien Masuk & Mengeluh\n(Pilih 1 dari 3 Misi Acak)"]
    D --> E["4. Player Duduk di Depan Laptop\nMiha: 'Sudah siap.. kita mulai'"]
    E --> F["5. Crossfade ke BGM 2\n(Focus / Repair Mode)"]
    F --> G["6. Player Perbaiki Laptop\n(Battery / RAM / Repasta)"]
    G --> H["7. Misi Selesai\nUcapan Miha & Klien + BGM 1"]
```

---

## Rincian Tiap Babak (Act)

### Act 1 — Bangun Tidur (`WakeUp`)
- **Suasana & Audio:** `BGM 1` (*Wake-Up / Santai*) mulai diputar dengan volume lembut.
- **Kejadian:** Player bangun di kamar kosan (*fade-in*).
- **Dialog Miha:**
  > *"Halo selamat siang.. gimana tidurmu hari ini? Nyenyak?? Ayo bangun, masih ada kerjaan dan laptop klien yang harus dikerjain.."*
- **Tujuan Gameplay:** Memberi konteks kepada player untuk bangun dan bersiap menerima pekerjaan.

---

### Act 2 — Ketukan Pintu & Keluh Kesah Klien (`WaitingForDoor` → `ClientComplaint`)
- **Kejadian:**
  1. Terdengar suara **ketukan pintu berulang** sampai player membuka/mendekati pintu (atau menekan tombol interaksi pintu).
  2. Jika player terlalu lama tidak merespons, Miha memberi pengingat singkat.
  3. Pintu terbuka → **Klien (NPC)** muncul dan menyampaikan salam serta **keluh kesah** sesuai misi acak yang dipilih `MissionManager`:
- **3 Variasi Keluh Kesah Klien (Inti Misi):**
  1. **Misi 1 — Ganti Baterai (`ReplaceBattery`):**
     Klien mengeluh baterai laptopnya sudah *drop* parah dan cepat mati saat dicabut dari *charger*, sehingga minta diganti baterai baru.
  2. **Misi 2 — Tambah RAM (`AddRam`):**
     Klien mengeluh laptopnya sangat lambat (*lemot*) saat membuka banyak aplikasi sekaligus, sehingga minta ditambah keping RAM.
  3. **Misi 3 — Repasta CPU (`ReplaceThermalPaste`):**
     Klien mengeluh laptopnya cepat panas (*overheat*), kipas berbunyi kencang, dan performanya turun, sehingga perlu *repasta* thermal paste CPU.

---

### Act 3 — Siap di Depan Laptop & Transisi Backsound (`WaitingAtDesk` → `Working`)
- **Kejadian:** Player menuju meja kerja dan duduk di kursi (`ChairSeatController` terdeteksi duduk / `NotifyPlayerAtDesk()`).
- **Dialog Miha:**
  > *"Sudah siap.. kita mulai!"*
- **Transisi Audio:** Begitu Miha selesai berbicara, **BGM 1 di-crossfade ke BGM 2** (*Focus / Repair Mode*) agar suasana terasa lebih produktif selama proses bongkar pasang laptop.

---

### Act 4 — Pengerjaan & Penyelesaian Misi (`Working` → `Completed`)
- **Kejadian:** Player mengambil komponen pengganti dari lemari (baterai baru / RAM tambahan / thermal paste) dan menyelesaikan perbaikan di meja kerja. Player tetap dapat bertanya ke Miha AI selama proses ini.
- **Saat Misi Selesai (`MissionManager.OnMissionCompleted`):**
  - **Miha** memberi apresiasi singkat.
  - **Klien** mengucapkan terima kasih karena laptopnya sudah kembali normal.
  - **Transisi Audio:** BGM 2 kembali *crossfade* ke **BGM 1** (suasana santai kembali).

---

## Mapping ke Script Unity
- **`Assets/Scripts/Audio/BacksoundManager.cs`**: Mengatur `BGM 1` (Wake-Up), `BGM 2` (Working), *crossfade* antar BGM, serta *audio ducking* otomatis saat suara dialog diputar.
- **`Assets/Scripts/Story/DialogueManager.cs`**: Memutar `AudioClip` suara Miha & Klien secara berurutan lengkap dengan tampilan *Subtitle UI*.
- **`Assets/Scripts/Story/StorySequenceController.cs`**: Menghubungkan urutan Act 1–4 dengan `MissionManager` dan `ChairSeatController`.
