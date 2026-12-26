# Security Policy

## Supported Versions

| Version | Supported |
| ------- | --------- |
| 2.0.x   | Yes       |
| 1.0.x   | No        |

## Reporting a Vulnerability

If you discover a security vulnerability in **Sertach UI**, please do **not** open a public issue.
Instead, report it privately via GitHub Security Advisories on this repository:

`https://github.com/SertacKahraman/sertach-ui/security/advisories/new`

Please include:
- A clear description of the issue and potential impact.
- Reproduction steps or a minimal proof of concept.
- Affected version and Windows build.

We aim to acknowledge reports within 48 hours and provide a fix or mitigation promptly.

## Security Architecture

- **Pure native `.NET 10` / Win32** with zero embedded Chromium or WebView2 runtime.
- **Custom Widget JSON sandbox:** Widgets are purely declarative JSON (no dynamic code execution). Payload size is capped at 64 KB, element count at 128, nesting depth at 8, and geometry values are range-clamped. HTTP data sources block private, loopback, link-local, CGNAT, multicast, cloud-metadata, and `.local` / `.internal` targets both at URL validation time and at TCP connect time (`ConnectCallback`, redirects disabled). Button `openUrl` actions only permit public `http://`, `https://`, or safe `ms-settings:` URIs.
- **Fail-closed auto-updater:** Releases downloaded from GitHub Releases are verified as valid PE executables and must pass strict **SHA-256 checksum verification** (updates missing an expected checksum are rejected).
- **Safe Windows shell recovery:** Original taskbar AppBar state is persisted to `%LOCALAPPDATA%\sertachUI\taskbar-state.json` and can be restored immediately via `Ctrl + Alt + Shift + R` or `SertachUI.exe --restore`.
