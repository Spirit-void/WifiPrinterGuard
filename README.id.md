<p align="center">
  <img src="assets/banner.svg" alt="WiFi Printer & Scanner Guard Banner" width="100%"/>
</p>

<p align="center">
  <a href="https://github.com/Spirit-void/WifiPrinterGuard/releases"><img src="https://img.shields.io/github/v/release/Spirit-void/WifiPrinterGuard?style=for-the-badge&color=22C55E" alt="Latest Release"/></a>
  <img src="https://img.shields.io/badge/Privasi-100%25%20Lokal%20LAN-0EA5E9?style=for-the-badge" alt="100% Lokal LAN"/>
  <img src="https://img.shields.io/badge/.NET-10.0%20WinForms-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10"/>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D6?style=for-the-badge&logo=windows&logoColor=white" alt="Windows 10/11"/>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-F59E0B?style=for-the-badge" alt="MIT License"/></a>
</p>

<p align="center">
  <a href="README.md">🇺🇸 English</a> &nbsp;|&nbsp; <strong>🇮🇩 Bahasa Indonesia</strong>
</p>

---

**WiFi Printer & Scanner Guard** adalah aplikasi System Tray Windows yang sangat ringan (~830 KB), *open-source*, dan 100% lokal (tanpa telemetri) untuk menjaga **printer & scanner WiFi tetap stabil** — terutama pada jaringan `Printer ⇄ Router ⇄ Laptop` yang sering tiba-tiba *Offline*, IP DHCP berubah-ubah, antrean print macet, atau fitur scan jaringan bermasalah.

Dirancang universal untuk **semua merek printer & scanner** (Epson, Brother, HP, Canon, Ricoh, Xerox, Kyocera, serta perangkat Mopria / AirScan / Standard TCP/IP / WIA lainnya).

---

## Masalah yang Diselesaikan

| Masalah Umum Printer WiFi | Solusi di WiFi Printer & Scanner Guard |
| :--- | :--- |
| **Tiba-tiba "Offline" / Paused** saat printer bangun dari sleep | **Auto-Heal Watchdog** memantau via ICMP ping aman (dengan retry wake-up) dan otomatis menonaktifkan `WorkOffline` / `Paused`. |
| **Port WSD sering putus & SNMP false Offline** | **Optimasi Port 1-Klik** memindahkan printer ke Standard TCP/IP (`9100` RAW / `515` LPR) dan mematikan `SNMPEnabled`. |
| **Router mengubah IP DHCP printer** | **Auto-Track MAC Address** menyimpan MAC Address printer otomatis (`SendARP` / ARP / registry port), melacak IP baru di LAN, dan otomatis memperbarui TCP/IP Port! |
| **Antrean print macet (`Error` / `Printing` / `Deleting`)** | **Spooler Guard** mendeteksi antrean yang diam tanpa progres dan me-restart Spooler otomatis (ditambah tombol **Bersihkan Paksa Spooler** untuk menghapus file `.SPL`/`.SHD` korup). |
| **Scan lewat WiFi ribet / tidak terdeteksi WIA** | **Scanner WiFi Universal (eSCL / AirScan + WIA)** mendeteksi scanner otomatis via IP & mDNS, **otomatis memilih Tray Atas (ADF) jika ada kertas atau Kaca (Flatbed) jika kosong**, mendukung A4/F4/A3/Letter/Legal, Duplex, dan simpan sebagai 1 PDF gabungan atau banyak file terpisah! |

---

## Fitur Utama

### 1. Monitor WiFi & Watchdog Aman (Tidak Mengganggu Print)
- Pemantauan rutin hanya menggunakan **ICMP Ping ringan** lengkap dengan statistik **Packet Loss %** & rata-rata **Ping (ms)** — **tidak pernah** menembak port print `9100`/`515` di background sehingga tidak mengganggu dokumen yang sedang dicetak.
- Tombol **Cek Port Diagnostik** terpisah untuk memeriksa port `80, 443, 515, 631, 9100` kapan saja saat troubleshooting.
- Header status **WiFi real-time** (SSID aktif, sinyal %, channel/band, IP lokal) + tombol 1-klik **Matikan WiFi Power Saving Laptop** agar tidak *micro-disconnect*.

### 2. Profil Multi-Printer & Perlindungan Ganti IP (DHCP)
- Pengaturan IP Manual & MAC Address disimpan **terpisah per printer**, sehingga Anda bebas menambah atau berganti printer kapan pun di masa depan.
- Mendukung port Standard TCP/IP, EpsonNet Print Port, Brother (`BRW`/`BRN`), WSD, serta pembelajaran MAC Address otomatis untuk semua merek.

### 3. WiFi Scanner Universal (eSCL / AirScan + WIA)
- **Deteksi Otomatis:** Menemukan scanner lewat IP printer, mDNS/Bonjour (`_uscans._tcp` & `_uscan._tcp`), dan Windows WIA.
- **Sumber Kertas `Otomatis`:** Mengecek sensor kertas di Tray Atas (ADF) secara real-time — otomatis menarik semua lembar jika ada kertas di atas, atau memindai dari Kaca (Flatbed) jika tray atas kosong.
- **Mode Multi-Halaman Manual di Kaca:** Scan lembar demi lembar secara manual di kaca dengan konfirmasi lanjut halaman.
- **Opsi Penyimpanan Fleksibel:**
  - **Gabung jadi 1 File PDF (Multi-halaman)**, atau
  - **Pisah Banyak File (1 Halaman = 1 File)** dalam format `PDF`, `JPG`, atau `PNG`.
- **Adaptasi Kemampuan Scanner:** DPI otomatis mengikuti resolusi asli scanner, mendukung **Duplex (bolak-balik)**, serta perhitungan otomatis `XOffset` pada ADF penjepit tengah (misalnya scan A4 di tray ADF printer A3 agar pinggiran tidak terpotong).

### 4. Izin Administrator Permanen (Bebas Popup UAC — Opsional)
- Cukup klik **Aktifkan Izin Admin Permanen (1x Setup)** di tab **Pengaturan & Log**:
  - Mendaftarkan Windows Scheduled Task (`RunLevel = Highest`) untuk startup otomatis di System Tray **tanpa popup UAC**.
  - Membuat shortcut Desktop **`WiFi Printer Guard (Admin)`** untuk buka manual **tanpa popup UAC**.
  - Bisa dihapus kapan saja lewat tombol **Hapus Task Admin**.

---

## Cara Menggunakan

### Cara 1 — Download Langsung (Direkomendasikan)
1. Buka halaman [**Releases**](https://github.com/Spirit-void/WifiPrinterGuard/releases) dan unduh:
   - `WifiPrinterGuard-v2.0.0-win-x64-ID.zip` *(Bahasa Indonesia)*
   - `WifiPrinterGuard-v2.0.0-win-x64-EN.zip` *(English)*
2. Ekstrak lalu jalankan `WifiPrinterGuard.exe`.
   - *Syarat:* Windows 10/11 (64-bit) & [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
3. *(Disarankan 1x setup)* Di tab **Pengaturan & Log**:
   - Klik **Aktifkan Izin Admin Permanen (1x Setup)** (1x klik UAC terakhir, setelah itu permanen bebas UAC).
   - Klik **Matikan WiFi Power Saving Laptop**.

### Cara 2 — Build dari Source Code
```powershell
git clone https://github.com/Spirit-void/WifiPrinterGuard.git
cd WifiPrinterGuard

# Build versi Bahasa Indonesia (default)
dotnet publish WifiPrinterGuard.csproj -c Release -r win-x64 --no-self-contained `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=None -p:DebugSymbols=false -o publish/ID

# Build versi Bahasa Inggris
dotnet publish WifiPrinterGuard.csproj -c Release -r win-x64 --no-self-contained `
  -p:DefineConstants=ENGLISH_DEFAULT `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=None -p:DebugSymbols=false -o publish/EN
```

---

## Privasi & Keamanan

- **100% Lokal di Jaringan Anda:** Tidak ada koneksi internet keluar, tidak ada telemetri, tidak ada upload data atau hasil scan ke server mana pun.
- Semua konfigurasi (`settings.json`), log (`app.log`), dan file scan tersimpan lokal di komputer Anda sendiri.
- Detail lengkap di [SECURITY.md](SECURITY.md).

---

## Lisensi

Dirilis sebagai perangkat lunak *open-source* di bawah [**Lisensi MIT**](LICENSE).
