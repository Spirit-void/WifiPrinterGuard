<p align="center">
  <img src="assets/banner.svg" alt="WiFi Printer & Scanner Guard Banner" width="100%"/>
</p>

<p align="center">
  <a href="https://github.com/Spirit-void/WifiPrinterGuard/releases"><img src="https://img.shields.io/github/v/release/Spirit-void/WifiPrinterGuard?style=for-the-badge&color=22C55E" alt="Latest Release"/></a>
  <img src="https://img.shields.io/badge/Privacy-100%25%20Local%20LAN-0EA5E9?style=for-the-badge" alt="100% Local LAN"/>
  <img src="https://img.shields.io/badge/.NET-10.0%20WinForms-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10"/>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D6?style=for-the-badge&logo=windows&logoColor=white" alt="Windows 10/11"/>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-F59E0B?style=for-the-badge" alt="MIT License"/></a>
</p>

<p align="center">
  <strong>English</strong> &nbsp;|&nbsp; <a href="README.id.md">🇮🇩 Bahasa Indonesia</a>
</p>

---

**WiFi Printer & Scanner Guard** is a lightweight (~830 KB), zero-telemetry Windows System Tray utility designed to keep **WiFi printers and network scanners** rock-solid — even when your printer goes through a router with changing DHCP IP addresses, WiFi sleep modes, unstable WSD ports, or stuck Windows Print Spooler queues.

Works universally across **any printer/scanner brand** (Epson, Brother, HP, Canon, Ricoh, Xerox, Kyocera, and any Mopria / AirScan / Standard TCP/IP / WIA device).

---

## Why This Tool Exists

Printing and scanning over WiFi (`Printer ⇄ Router ⇄ Laptop`) often fails randomly on Windows because of five common issues:

| Common WiFi Printer Problem | How WiFi Printer & Scanner Guard Fixes It |
| :--- | :--- |
| **Random "Offline" / Paused status** after printer sleep | **Auto-Heal Watchdog** monitors via safe ICMP ping (with sleep wake-up retry) and clears `WorkOffline` / `Paused` automatically. |
| **Unstable WSD ports & SNMP false-offline** | **1-Click Port Optimizer** switches to Standard TCP/IP (`9100` RAW or `515` LPR) and disables `SNMPEnabled`. |
| **Router changes printer's DHCP IP address** | **MAC Address Auto-Tracker** learns your printer's hardware MAC (`SendARP` / ARP / Vendor registry), rediscovers new LAN IPs automatically, and auto-syncs Standard TCP/IP ports! |
| **Stuck print jobs (`Error` / `Printing` / `Deleting`)** | **Spooler Guard** detects stalled queues with zero page progress and restarts Print Spooler (plus a **Force Clear Spooler** option to wipe corrupt `.SPL`/`.SHD` files). |
| **Broken/missing Windows network scanner drivers** | **Universal WiFi eSCL (AirScan/Mopria) + WIA Scanner** discovers scanners automatically via IP & mDNS, auto-detects Top Feeder (ADF) vs Flatbed glass, handles A4/F4/A3/Letter/Legal + Center-justified ADF guides, Duplex, and saves as merged multi-page PDF or separate files! |

---

## Key Features

### 1. Safe WiFi Watchdog & Stability Monitor
- **Non-intrusive monitoring:** Uses lightweight ICMP ping with rolling **Packet Loss %** and **Average RTT (ms)** metrics — never spams TCP print ports `9100`/`515` in the background loop so active print jobs are never interrupted.
- **On-Demand Port Diagnostics:** Safely inspect ports `80, 443, 515, 631, 9100` whenever you want to troubleshoot connectivity.
- **Live WiFi Header:** Shows active SSID, signal %, channel/band (`2.4GHz` / `5/6GHz`), and local IPv4.
- **1-Click Laptop WiFi Power Saving Optimizer:** Sets Windows Wireless Adapter Power Saving Mode to *Maximum Performance* to prevent micro-disconnects during large prints/scans.

### 2. Multi-Printer Profiles & DHCP MAC Guard
- **Per-Printer Profiles:** Switch between office, home, or future printers freely — IP, MAC, and port settings are stored independently per printer.
- **Universal Brand Support:** Automatically parses Standard TCP/IP ports, EpsonNet Print Ports, Brother `BRW`/`BRN` MAC ports, WSD ports, and learns MAC addresses via native `iphlpapi.dll` (`GetIpNetTable` + `SendARP`).

### 3. Universal WiFi eSCL (AirScan / Mopria) & WIA Scanner
- **Zero-Driver LAN Discovery:** Combines printer IP lookup, parallel HTTPS/HTTP eSCL probing, **mDNS / Bonjour (`_uscans._tcp`, `_uscan._tcp`)**, and Windows **WIA**.
- **Auto Paper Source Detection (`Auto`):** Automatically checks the scanner's live ADF sensor — feeds all sheets from the **Top Feeder (ADF)** when paper is loaded, or scans from the **Flatbed glass** when empty.
- **Manual Multi-Page Flatbed Mode:** Scan multiple sheets one by one on the flatbed glass with a prompt after each sheet, then save together.
- **Flexible Multi-Page Output:** Save as a **Single Merged Multi-Page PDF** or **Separate Files (1 Page = 1 File)** in `PDF`, `JPG`, or `PNG`.
- **Smart Capability Adaptation:** Dynamically reads each scanner's exact supported DPIs, Duplex support, max bed size, and ADF paper guide justification (`Left` / `Center` / `Right`) so A4 scans on A3 center-fed ADFs are never cropped.
- **Accurate PDF Engine:** Built-in zero-dependency multi-page PDF writer that inspects JPEG SOF headers (`/DeviceGray` vs `/DeviceRGB` vs `/DeviceCMYK`) so grayscale and B&W PDFs never corrupt.

### 4. Permanent Administrator Mode (Zero UAC Prompts — Optional)
- **1-Click Setup via Windows Task Scheduler (`RunLevel = Highest`):**
  - Starts silently in the System Tray on Windows login with full Administrator privileges (**0 UAC popups**).
  - Creates a Desktop & Start Menu shortcut (`WiFi Printer Guard (Admin)`) for UAC-free manual launching.
  - Allows Auto-Heal, Spooler Recovery, and Auto-Sync TCP/IP Port to run smoothly without interrupting you.
  - Easily reversible anytime via **Remove Admin Task**.

---

## Architecture Overview

```mermaid
flowchart LR
    subgraph LAN["Local WiFi / LAN (100% Offline)"]
        P["WiFi Printer & Scanner<br/>(Any Brand: eSCL / RAW 9100 / LPR 515)"]
        R["WiFi Router<br/>(DHCP / ARP / mDNS)"]
        P <--> R
    end

    subgraph PC["Windows 10 / 11 Laptop (WifiPrinterGuard)"]
        W["NetworkWatchdog<br/>ICMP Ping • Packet Loss • ARP/MAC • mDNS"]
        PS["PrinterService<br/>WMI • Port Optimizer • Spooler Guard"]
        SS["ScannerService<br/>eSCL (HTTPS/HTTP) • Auto ADF/Flatbed • Multi-Page PDF • WIA"]
        AD["AdminPrivilegeService<br/>Optional Task Scheduler (UAC-Free Highest)"]
        UI["WinForms Dashboard & System Tray"]
    end

    R <--> W
    R <--> SS
    UI --> W
    UI --> PS
    UI --> SS
    UI --> AD
    PS -->|"Spooler / WMI / Port"| OS["Windows Print Subsystem"]
```

---

## Quick Start

### Option A — Download Pre-Built Binary (Recommended)
1. Go to [**Releases**](https://github.com/Spirit-void/WifiPrinterGuard/releases) and download either:
   - `WifiPrinterGuard-v2.0.0-win-x64-EN.zip` *(English UI)*
   - `WifiPrinterGuard-v2.0.0-win-x64-ID.zip` *(Bahasa Indonesia UI)*
2. Extract and run `WifiPrinterGuard.exe`.
   - *Requirement:* Windows 10/11 (64-bit) with [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) (Windows automatically prompts a 1-click download if missing).
3. *(Recommended 1-time setup)* Open **Settings & Log**:
   - Click **Enable Permanent Admin (1-Click Setup)** to eliminate future UAC popups and add a Desktop shortcut.
   - Click **Disable Laptop WiFi Power Saving** for steadier WiFi transfers.

### Option B — Build From Source
```powershell
git clone https://github.com/Spirit-void/WifiPrinterGuard.git
cd WifiPrinterGuard

# Build English version (single-file ~830 KB)
dotnet publish WifiPrinterGuard.csproj -c Release -r win-x64 --no-self-contained `
  -p:DefineConstants=ENGLISH_DEFAULT `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=None -p:DebugSymbols=false -o publish/EN

# Build Indonesian version (default)
dotnet publish WifiPrinterGuard.csproj -c Release -r win-x64 --no-self-contained `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=None -p:DebugSymbols=false -o publish/ID
```

---

## Project Structure

```text
WifiPrinterGuard/
├── Models/
│   └── PrinterModels.cs           # Printer profiles, capabilities, scan options & settings
├── Services/
│   ├── AdminPrivilegeService.cs   # Task Scheduler permanent Admin (UAC-free) & WiFi power tuning
│   ├── L10n.cs                    # Compile-time bilingual localization (ID / EN)
│   ├── NetworkWatchdog.cs         # Safe ICMP watchdog, ARP/SendARP MAC tracker, mDNS & WiFi monitor
│   ├── PrinterService.cs          # WMI print queue, multi-vendor port detection, TCP/IP & spooler tools
│   ├── ScannerService.cs          # Universal eSCL/AirScan + WIA scanner & multi-page PDF engine
│   └── SettingsService.cs         # Per-printer JSON profile storage & rotating file logger
├── UI/
│   ├── MainForm.cs                # 3-tab Dashboard (Monitor, WiFi Scanner, Settings & Log)
│   ├── TrayApplicationContext.cs  # System Tray lifecycle, icon cache & single-instance wakeup
│   └── TrayIconFactory.cs         # Dynamic status-badge tray icon renderer
├── Program.cs                     # Single-instance mutex & UIPI-friendly window wakeup
└── WifiPrinterGuard.csproj        # .NET 10 WinForms project file
```

---

## Privacy & Security

- **100% Local & Offline:** Makes zero external internet connections — no telemetry, no analytics, no cloud uploads.
- **No Sensitive Data Stored in Repo:** All printer profiles, logs, and scans stay strictly on your own computer (`%AppData%\WifiPrinterGuard\` and your chosen Scan folder).
- Read [SECURITY.md](SECURITY.md) for full details.

---

## Contributing & License

Contributions, bug reports, and brand-compatibility improvements are very welcome! See [CONTRIBUTING.md](CONTRIBUTING.md).

Licensed under the [**MIT License**](LICENSE).
