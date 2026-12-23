# Security & Privacy Policy

## Privacy First — 100% Local Network Only

**WiFi Printer & Scanner Guard** is designed with strict local-only privacy:

- **Zero Telemetry / Zero Cloud:** The application never sends analytics, crash reports, printer names, IP addresses, or scanned documents to any external server.
- **LAN-Only Traffic:** All network communication stays strictly inside your local WiFi/Ethernet subnet (ICMP ping, local ARP lookup, mDNS `224.0.0.251:5353`, and direct HTTP/HTTPS eSCL calls to your local scanner).
- **Local Storage Only:** Configuration (`settings.json`) and activity logs (`app.log`) are stored strictly on your machine under `%AppData%\WifiPrinterGuard\`, and scanned documents are saved directly to your chosen local folder.

## About Permanent Administrator Mode (Optional)

Certain Windows print management actions — restarting the `Spooler` service, switching a printer port from WSD to Standard TCP/IP, disabling SNMP status polling, clearing corrupt spool files, or adjusting Windows WiFi Power Saving — require Administrator privileges.

- By default, the app runs as a **standard user** (`asInvoker`).
- If you opt in to **Enable Permanent Admin (1-Click Setup)**, it registers two Windows Scheduled Tasks (`WifiPrinterGuard_AdminLauncher` and optionally `WifiPrinterGuard_AutoStart`) under your interactive user account with `RunLevel = Highest` so Windows does not repeatedly prompt UAC.
- You can remove these tasks cleanly at any time via the **Remove Admin Task** button inside the **Settings & Log** tab.

## Reporting a Vulnerability

If you discover a security issue, please open a private security advisory on GitHub or report it responsibly via the repository's Security tab.
