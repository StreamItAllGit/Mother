# Product Design Document: Mother

**Archetype:** `DESKTOP_SUITE` (`SIS`) + `TOOL_DAEMON` Mixin  
**Status:** `Active Living Spec`  
**Current Baseline:** `v0.3.0` · **Active Design Target:** `v0.4.0` (Full Vision through `v2.0.0`)  
**Last Updated:** 2026-12-02  
**Charter & Reference Anchors:** [CHARTER.md](CHARTER.md) · [ROADMAP.md](ROADMAP.md) · [ARCHITECTURE.md](ARCHITECTURE.md) · [INTERFACES.md](INTERFACES.md) · [FEATURES.md](FEATURES.md)

---

## 1. Executive Summary & Core Vision

- **Elevator Pitch:** `Mother` (`:5100`) is a universal, pluggable Windows suite daemon, reverse-proxy API gateway, and disk I/O traffic cop that coordinates `0..N` background worker applications through a single system tray sentinel and Titanium Sky (`#38bdf8`) web shell.
- **Primary Operator & Context:** Power users, home-lab/media operators, and third-party tool developers running multi-app local workflows on Windows 10/11 (`win-x64`) who want one clean control plane instead of scattered tray icons, colliding overnight disk jobs, and uncoordinated OS sleep timers.
- **Core Design Pillars:**
  1. **Zero Hardcoded App Defaults (`0..N` Pluggability):** `Mother` ships with zero baked-in product lists. Fresh installs boot into an actionable 0-App Empty State (`Fleet Doctor` = `"pass"`) and scale dynamically as manifests are discovered or registered.
  2. **One Tray Icon, Four Seamless Presentation Modes:** Unifies embedded WebView2 desktop tabs (`Alt+1..9`), pop-out windows (`--window`), desktop browser sessions (`--browser`), and Tailscale-scoped Mobile PWAs behind one loopback gateway (`127.0.0.1:5100`).
  3. **Resource & Power Arbitration Without Thrashing:** `Cold` workers stay at `0 MB` idle RAM until needed; `.hklock` sentinels and `.coexistence.json` coordinate drive access; and OS sleep is inhibited until every supervised worker hits zero active/queued jobs and zero live locks.
  4. **Local-First Containment & Zero-Surprise Upgrades:** Every configuration write, sandbox/isolated test run, and opt-in update fails closed before mutating live user data or interrupting active jobs.

---

## 2. What Mother Is, What It Isn't & What It Could Be Someday

> Living design specifications capture the complete product vision—current behavior, intentional boundaries, and long-term horizon—without prematurely trimming future capabilities. Milestone slicing is maintained separately in [ROADMAP.md](ROADMAP.md).

### What Mother Is
- A single-host Windows suite supervisor (`Mother.exe` launcher + `Mother.App` tray/WebView2 shell + Kestrel reverse-proxy gateway on `:5100`).
- A symmetric coordinator for any manifest-compliant HTTP web service or headless CLI worker (`suite.manifest.json` `v2` / legacy `mother.manifest.json` `v1`).
- A disk-lock traffic cop, schedule coordinator, coexistence broker, post-run power manager, and read-only DPAPI vault metadata inspector.

### What Mother Isn't (Explicit Non-Goals & Hard Boundaries)
1. **Not a Forced Silent Auto-Updater:** `Mother` never kills active jobs, overwrites binaries, or restarts supervised services without explicit operator confirmation and lock-quiesce verification.
2. **Not a Wrapper for Standalone Non-Suite Apps:** Arbitrary desktop GUI games or unrelated hardware utilities that do not expose suite manifests/endpoints stay decoupled via files or CLI rather than forced under daemon supervision.
3. **Not a Centralized App Storefront or Binary Catalog:** `Mother` never hosts or curates a central third-party software marketplace; dynamic onboarding reads user-supplied manifests, local installs, and explicit repository release metadata directly.
4. **Not a Cloud Relay or Public Internet Server:** Loopback (`127.0.0.1`) and optional Tailscale CGNAT (`100.64.0.0/10`) only—no public WAN listener, no telemetry phoning home, and no central cloud control plane.
5. **Not a Cross-OS Daemon Host (Pre-`1.0`):** Native Linux and macOS supervisor ports remain intentionally parked outside the Windows `v1.0.0` baseline.

### What Mother Could Be Someday (Full-Vision Horizon)
- **Zero-Update App Onboarding (`v0.4.0`):** Hybrid UI drawer (`+ Register App`), CLI/REST registration, strict `ManifestValidator` + `LoopbackCsrfGuardMiddleware` containment, and live auto-discovery (`FileSystemWatcher` + fallback poll + SSE push) so new installs appear automatically.
- **Multi-App Burn-In & Read-Only Update Radar (`v0.5.0`):** Single-flight Cold-Wake locking, drive-root `.hklock` scanning across all `TargetDrives`, parallel shutdown drain, ETag-cached GitHub Release checking, and `tailscale serve` HTTPS PWA pairing guidance.
- **Safe Staged Suite & App Updater (`v0.6.0`):** TLS 1.2+/SSRF/Zip-Slip guarded `.partial` transfers, `SHA256SUMS.txt` + Authenticode verification, `VACUUM INTO` pre-upgrade snapshots, detached self-update trampoline, and automatic health-probed rollback.
- **Peer-to-Peer LAN/Tailscale Mesh (`v1.1.0` -> `v2.0.0`):** Decentralized peer discovery over LAN/Tailscale—starting with read-only multi-workstation fleet telemetry aggregation (`v1.1.0`) and evolving into opt-in peer Cold-Wake job routing and shared NAS `.hklock` arbitration (`v2.0.0`), with zero central cloud server or public WAN exposure.

---

## 3. Spoke Routing Map

All design chapters sit flat in `Dev\docs\` for fast lookup across subsystems:

| Domain / Spoke | Maturity | Target Horizon | Document | Summary |
| :--- | :--- | :--- | :--- | :--- |
| **Shell, 4-Mode UI & Accessibility** | `Active Living Spec` | `v0.3.0` + `v0.4.0`–`v0.5.0` | [DESIGN.ShellAndUX.md](DESIGN.ShellAndUX.md) | Tray sentinel, 4 UI modes, Titanium Sky shell (`dark`/`light`/`system`, custom `brandAccent`), shortcuts, 4 UI states, WebView2 fallback, Tailscale/QR pairing. |
| **Onboarding, Discovery & Security** | `Active Living Spec` | `v0.3.0` + `v0.4.0` | [DESIGN.OnboardingAndDiscovery.md](DESIGN.OnboardingAndDiscovery.md) | `0..N` dynamic core, 5-tier precedence, live auto-discovery (`FileSystemWatcher` + poll + SSE), `+ Register App` hybrid drawer, `ManifestValidator` & CSRF guards. |
| **Coexistence, Supervision & Power** | `Active Living Spec` | `v0.3.0` + `v0.5.0` | [DESIGN.CoexistenceAndSupervision.md](DESIGN.CoexistenceAndSupervision.md) | `Warm`/`Cold`/`Disabled` lifecycle, single-flight Cold-Wake, circuit breaker, `.hklock` Traffic Cop, `.coexistence.json` v2, Post-Run Power Coordinator, Doctor. |
| **Updates, Containment & Peer Mesh** | `Draft` | `v0.5.0`–`v2.0.0` | [DESIGN.UpdatesAndResilience.md](DESIGN.UpdatesAndResilience.md) | Read-only Update Radar (`Local-Only` fallback), opt-in Staged Updater (explicit `Apply` click + quiesce + rollback), 3-mode sandbox isolation, P2P Tailscale mesh. |

---

## 4. High-Level Technical Direction & Target Contracts

- **Target Stack & Reuse:** `.NET 8` (`net8.0-windows`) Windows Forms + WebView2 host (`Mother.App`, self-contained `win-x64`), NativeAOT/single-file root launcher (`Mother.Launcher`), ASP.NET Core Kestrel gateway (`Mother.Server`), and SQLite WAL + DPAPI core (`Mother.Core`), built atop pinned `Foundation` runtime libraries and vanilla JS/CSS web components (zero bundler overhead).
- **Logical Layer Separation:**
  - `Mother.Core`: Pure domain logic, configuration precedence (`CLI > Env > data/config/settings.json > Defaults`), SQLite WAL persistence, manifest validation, process supervision, and lock/power coordination (zero WinForms/WebView2 dependencies).
  - `Mother.Server`: Loopback/Tailscale Kestrel endpoints, CSRF guard, reverse proxy (`307` canonicalization, `X-Forwarded-Prefix`, `503 NO_HTTP_ENDPOINT`), SSE event bus, and static PWA shell.
  - `Mother.App` & `Mother.Launcher`: Single-instance OS mutex, single tray icon, WebView2 shell + missing-runtime fallback, and clean-root path rebasing.
- **Target Data & Failure-Mode Contracts:**
  - Atomic `.tmp` -> `.bak` writes for `data\config\settings.json` (`schemaVersion: 2`) with 20-snapshot rollback (`data\config_history\`) and unknown-key preservation.
  - Forward-only SQLite migrations (`Dev\migrations\000N_*.sql`) with `VACUUM INTO` online backups and `PRAGMA quick_check` diagnostics.
  - Deterministic exit codes (`0` success, `1` fatal/doctor fail, `2` validation or Release automation guard, `3` sandbox/isolation escape, `130` `SIGINT`).

---

## 5. Open Design Questions (`[OPEN: ...]`)

| ID | Target Horizon | Question / Trade-Off | Impacted Spoke | Status |
| :--- | :--- | :--- | :--- | :--- |
| `Q-01` | `v0.4.0` | Custom third-party tab icons allow either a short Unicode glyph (`<= 4` grapheme clusters) or a local relative `.png`/`.svg` inside `targetInstallDir` (`<= 64 KB`), served via sandboxed `/api/v1/suite/apps/{appId}/icon` (remote URLs & oversized data URIs rejected). | [DESIGN.OnboardingAndDiscovery.md](DESIGN.OnboardingAndDiscovery.md) | Resolved (`2026-12-09`) |
| `Q-02` | `v0.5.0` | `[OPEN: Multi-drive .hklock polling interval vs FileSystemWatcher overhead on removable drives that spin down when idle (Target: v0.5.0)]` | [DESIGN.CoexistenceAndSupervision.md](DESIGN.CoexistenceAndSupervision.md) | Open |
| `Q-03` | `v1.1.0` | `[OPEN: Peer-to-peer LAN/Tailscale node discovery protocol (manual peer list + QR vs mDNS/Tailscale API) (Target: v1.1.0)]` | [DESIGN.UpdatesAndResilience.md](DESIGN.UpdatesAndResilience.md) | Parked post-`1.0` |

---

## 6. Design Decision & Change Log

| Date | Horizon | Summary of Design Decision or Revision | Affected Docs |
| :--- | :--- | :--- | :--- |
| `2026-11-30` | `v0.3.0` -> `v0.4.0` | Synthesized initial baseline `DESIGN.md` from shipped architecture, features, and roadmap. | `DESIGN.md` |
| `2026-12-02` | `v0.3.0` -> `v2.0.0` | Expanded into full Hub + 4 flat spokes; resolved live auto-discovery UX, hybrid `+ Register App` drawer, explicit operator `Apply Update` confirmation (`Local-Only` fallback), `themeMode`/`brandAccent`/Discord webhook behavior, P2P Tailscale mesh vision, and fixed broken `ROADMAP.md` link. | `DESIGN.md`, `DESIGN.ShellAndUX.md`, `DESIGN.OnboardingAndDiscovery.md`, `DESIGN.CoexistenceAndSupervision.md`, `DESIGN.UpdatesAndResilience.md` |
