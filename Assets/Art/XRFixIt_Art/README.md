# Aset 3D XR FixIt

Aset ini disiapkan terpisah untuk integrasi ke scene oleh anggota 5. Scene utama dan prefab kamar/laptop asli tidak diubah.

## NPC

Gunakan `Prefabs/Client_NPC`. Karakter Kenney ber-rig Humanoid; animasi Quaternius juga diimpor sebagai Humanoid. Animator berada pada anak `Character`. State: `Idle`, `Talking`, `Walk`, `Interact`, dan `PickUp`. `ClientAnimationPresenter` mengikuti fase cerita dan dialog ketika objek story dan dialogue tersedia. Panggil `PlayIdle`, `PlayTalking`, `PlayKnock`, `PlayHandOver`, atau `PlayReceive` untuk mengendalikan gerakan dari luar.

`Interact` digunakan sebagai pendekatan mengetuk, dan `PickUp` sebagai pendekatan menerima/menyerahkan. Keduanya bukan animasi khusus; posisi tangan terhadap pintu/laptop dan perpindahan laptop harus disesuaikan saat integrasi. Karakter menggunakan skala sekitar 1,7 m; cek kembali saat ditempatkan di kamar. Posisikan NPC dan atur kapan ia terlihat sesuai alur story.

## Komponen

- `Spare_Battery` dan `Spare_RAM` menggunakan mesh dan material komponen asli prefab laptop. Belum memiliki interaksi grab/snap: hubungkan dengan sistem anggota 2.
- `Thermal_Paste_Syringe`, `Storage_Box`, `ThermalPaste_Old`, dan `ThermalPaste_Fresh` adalah prop visual low-poly. Atur posisi dan rotasi paste di atas CPU; hubungkan dua GameObject tersebut ke field `oldPasteVisual` dan `freshPasteVisual` pada `ThermalPasteZone` saat integrasi.
- `Door_Room`, `Door_Cabinet`, dan `Door_Cabinet_Back` menggunakan mesh kamar asli dengan pivot di tepi daun pintu. Animator berisi `Closed`, `Open`, dan `Close`. Tempatkan pada posisi pintu asli dan sembunyikan mesh statis yang digantikannya. Periksa arah putar/engsel untuk tiap daun dan hubungkan ke interaksi tim terkait.

Material dan dimensi harus diperiksa dalam scene dengan pencahayaan proyek. Prop bukan prefab gameplay lengkap; collider, sistem inventaris, interaksi, dan posisi akhir menjadi bagian integrasi.

## Sumber

Karakter dan tekstur: Kenney Animated Characters Protagonists, CC0. Animasi: Quaternius Universal Animation Library Standard, CC0. Salinan lisensi berada di `Assets/Art/Characters/Client_Source`. Model baterai, RAM, dan pintu berasal dari aset proyek ini.
