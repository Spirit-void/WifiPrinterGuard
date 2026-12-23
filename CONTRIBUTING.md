# Contributing to WiFi Printer & Scanner Guard

Thank you for your interest in contributing! This project aims to stay **lightweight, universal across printer/scanner brands, and 100% local (zero telemetry)**.

## How to Contribute

1. **Fork** the repository and create a feature branch (`git checkout -b feat/my-improvement`).
2. Keep changes **brand-agnostic** — avoid hardcoding model names, local IP addresses, MAC addresses, or office WiFi SSIDs.
3. Build cleanly with zero warnings:
   ```powershell
   dotnet build WifiPrinterGuard.csproj -c Release
   ```
4. Test both **English (`ENGLISH_DEFAULT`)** and **Indonesian (default)** builds when changing UI strings via `L10n.T(id, en)`.
5. Open a **Pull Request** describing the issue solved or feature added, and include which printer/scanner model you tested with (without sharing serial numbers or personal IPs).

## Reporting Issues

When opening a bug report, please include:
- Windows version (e.g., Windows 11 24H2)
- Printer/scanner brand & connection type (Standard TCP/IP, WSD, Vendor port, eSCL, WIA)
- Relevant sanitized snippet from `%AppData%\WifiPrinterGuard\app.log` (remove any personal filenames or sensitive network details before posting).
