# Aset 3D XR FixIt

Aset NPC dan lingkungan di folder ini sudah terpasang di `Assets/Scenes/Main_XR_FixIt.unity` pada branch integrasi.

## NPC dan alur cerita

`Prefabs/Client_Casual` memakai karakter Humanoid Kenney dan animasi Quaternius. Animator menyediakan state `Idle`, `Talking`, `Walk`, `Interact`, dan `PickUp`. `ClientAnimationPresenter` menghubungkan animasi dengan dialog dan fase cerita: klien datang dari luar, mengetuk, masuk sambil membawa laptop, menyerahkannya, lalu keluar dan menutup pintu. Setelah servis selesai, klien masuk kembali untuk mengambil laptop dan keluar lagi. `ClientHandIK` mengarahkan tangan saat mengetuk, berbicara, dan memegang laptop.

Di scene, target ketukan dan serah-terima dipasang pada NPC. `Door_Room` menggantikan panel pintu statis dan bergerak bersama engsel serta gagang luar. Koridor luar ditambahkan dengan celah pintu. Plakat putih pada sisi luar pintu disembunyikan agar tidak melayang di tampilan.

## Komponen dan aset lain

- Baterai dan RAM cadangan memakai mesh serta material proyek. Interaksi dan stok lemari ditangani sistem inventaris di `Assets/Scripts/Interactions`.
- `Thermal_Paste_Syringe`, `Storage_Box`, `ThermalPaste_Old`, dan `ThermalPaste_Fresh` adalah prop low-poly. Interaksi thermal paste menggunakan `ThermalPasteZone` dan sistem stok suku cadang.
- `Door_Cabinet` dan `Door_Cabinet_Back` adalah aset pintu lemari. Lemari interaktif dan stok scene memakai prefab gameplay dari sistem inventaris.

## Sumber

Model dan tekstur karakter berasal dari Kenney Animated Characters Protagonists; animasi berasal dari Quaternius Universal Animation Library Standard. Lisensi CC0 keduanya disimpan bersama sumber di `Assets/Art/Characters/Client_Source`. Baterai, RAM, pintu kamar, dan prop lain berasal dari aset proyek.
