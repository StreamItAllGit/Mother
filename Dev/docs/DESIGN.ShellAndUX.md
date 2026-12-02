# Mother — Design Spoke: Shell, 4-Mode UI & Accessibility

**Parent Hub:** [DESIGN.md](DESIGN.md)  
**Maturity:** `Active Living Spec` (`v0.3.0` Implemented · `v0.4.0` Drawer & Theme Polish Scoped)  
**Target Milestone:** `v0.3.0` -> `v0.5.0`  
**Last Updated:** 2026-12-02

---

## 1. Purpose & Design Goals

`Mother` replaces separate system tray icons and disconnected browser tabs with a single, high-signal control shell that adapts smoothly from a desktop WebView2 host down to a mobile companion PWA. Operators should never hunt for hidden commands, lose unsaved settings, or hit a dead-end blank screen—even on a fresh install with zero registered apps or without WebView2 Evergreen installed.

---

## 2. Personas & Top Jobs-to-be-Done

- **Primary Operator:** Runs multiple local worker utilities/services on one Windows workstation (and occasionally checks status from a phone over Tailscale) and needs fast glanceability, predictable keyboard navigation, and zero-friction recovery.
- **Top Jobs-to-be-Done:**
  1. *When managing multiple background tools,* I want one tray icon and one tabbed shell (`Alt+1..9`), so my taskbar and browser stay clutter-free.
  2. *When focusing on one tool,* I want to pop it out into a dedicated desktop window (`--window`) or browser tab (`--browser`), so it behaves like a standalone app while staying supervised.
  3. *When checking overnight jobs from my phone,* I want to scan a local QR code over Tailscale, so I can inspect logs or cancel sleep without walking back to the desk.
  4. *When an app fails or a config edit breaks behavior,* I want a docked terminal (`Ctrl+\``), System Doctor, and 1-click settings rollback (`Ctrl+S`), so recovery takes seconds.

---

## 3. Four UI Presentation Modes & Single Tray Sentinel

| Mode | Launch Trigger | Shell Behavior |
| :--- | :--- | :--- |
| **A. Shared Suite Shell** | `Mother.exe` / `--suite-tab <appId>` | WebView2 desktop window hosting `[Mother]` (`Alt+1`) + `0..N` dynamic app tabs (`Alt+2..9`). |
| **B. Dedicated Pop-Out Window** | `Mother.exe --window <appId>` or UI `Open Standalone` | Standalone WebView2 frame pointed directly at `/app/<appId>/` (or `Mother` route). |
| **C. Desktop Web Browser** | `Mother.exe --browser [<appId>]` | Opens `http://127.0.0.1:5100/` (or `/app/<appId>/`) in the OS default browser. |
| **D. Scoped Mobile PWA** | Phone/tablet browser over Tailscale (`:8500` HTTPS or `:5100` HTTP) | Responsive mobile layout (`<= 820px` bottom nav) + root `/manifest.webmanifest` and per-app `/app/<appId>/manifest.webmanifest` (`scope: "/app/<appId>/"`). |

### WebView2 Runtime-Missing Fallback
- `MainForm` resolves bundled `WebView2Loader.dll` (`app\runtimes\win-x64\native\`).
- If Edge WebView2 Evergreen Runtime is absent on the host machine, `Mother` renders an interactive dark-theme **Desktop Fallback Card** displaying the live local URL with **`Open in Browser`**, **`Get WebView2 Runtime`**, and **`Retry`** actions—never an unhandled crash or blank white window.

### Single System Tray Sentinel
- `Mother` owns the sole suite tray icon (`Global\Mother_Supervisor_Active`) with `TaskbarCreated` recovery after `explorer.exe` restarts.
- Tray menu exposes quick open, per-app residency toggles (`Warm` / `Cold` / `Disabled`), `Open in Suite` / `Pop Out`, `Stop All`, and clean daemon exit.
- Supervised child workers suppress their own tray icons when launched with `--managed-by-mother`.

---

## 4. Information Architecture, Shell Layout & Theme Rules

- **Outer Horizontal Topbar (`48px`):**
  - Dynamic tab strip (`Alt+1..9`): `[Mother]` + each discovered app tab colored by its `brandAccent` CSS variable (`--tab-accent`, defaulting to Titanium Sky `#38bdf8`) and live online indicator dot.
  - Persistent status chips (`PROD` vs `ISOLATED`/`SANDBOX`, `STAY AWAKE` vs `SLEEP <N>S` countdown), **`QR`** pairing button, and **`Stop All`** danger CTA.
- **Collapsible Sidebar (`220px` <-> `56px`, `Ctrl+B`) & Mobile Bottom Nav (`<= 820px`):**
  - Four primary sections: **`Fleet Overview`**, **`Traffic Cop`**, **`Doctor & Power`**, **`Settings`**.
  - Footer utilities: **`Search (Ctrl+K)`** and **`Hotkeys (?)`**.
- **Right Slide-Over Drawers & Native `<dialog>` Modals:**
  - Right drawers host non-destructive inspectors (per-app residency/drives/mounts drawer, QR pairing drawer, and `+ Register App` drawer) without stealing focus unexpectedly.
  - Modals (`Ctrl+K` Omni-Search, `?` Hotkeys) use `<dialog closedby="any">` so `Escape` and backdrop clicks dismiss cleanly.
- **Theme Mode & Custom Accent (`MotherSettings`):**
  - Supports `themeMode`: `"dark"` (default Titanium Sky), `"light"`, or `"system"` (persisted via `color-scheme` meta + `localStorage` flash-prevention) and optional validated `#rrggbb` `brandAccent` override for the `[Mother]` hub tab.

---

## 5. Four Mandatory UI States & Ergonomics Rules

Every primary view (`Fleet Overview`, `Traffic Cop`, `Doctor & Power`, `Settings`) enforces all four UI states:

1. **`Empty / First-Run Onboarding`:** Fresh `0`-app installs render `#fleet-empty-state` explaining dynamic manifest placement (`data/manifests/`, `Mother.Installer`, `--programs-dir`), with primary CTAs (**`Reload Manifests`** and, in `v0.4.0`, **`+ Register App`**).
2. **`Loading / Scanning`:** Async probes, Doctor runs, and manifest reloads announce status cleanly via ARIA live regions and disable duplicate submissions cleanly.
3. **`Populated`:** Universal sortable tables (`sortable-table.js`) with `Intl.Collator` numeric-aware sorting, `tabular-nums` alignment on ports/counts/versions/timestamps, `Select All` bulk checkboxes, and **`Export CSV`** / **`Export JSON`**.
4. **`Error / Offline / Contention`:** Actionable 3-part messaging (What failed, Why, Next fix)—e.g., `503 NO_HTTP_ENDPOINT` for headless CLI workers (`internalPort <= 0`), `409 COEXISTENCE_CONFLICT` when a peer holds an active `.hklock`, or `400 QR_PAYLOAD_INVALID` when a QR URL exceeds `213` UTF-8 bytes.

### Ergonomics Quartet & Microcopy
- **`Ctrl+K`:** Omni-Search across routes, registered apps, locks, and terminal commands.
- **`Ctrl+\``:** Resizable bottom docked diagnostic terminal (`S` / `M` / `L` presets) streaming SSE `log_line` events and running whitelisted suite commands.
- **`Ctrl+S`:** Atomic settings save into `data\config\settings.json` (`schemaVersion: 2`) creating a snapshot in `data\config_history\` (up to `20` retained for 1-click rollback).
- **`?` / `Alt+1..9`:** Keyboard shortcut cheat-sheet and outer tab switching (`?tab=<appId>` / `?route=<section>` deep-link sync).
- **Text Casing & Tooltips:** Title Case headers/nav/buttons, Sentence case labels/toggles, `UPPERCASE` status pills, and 2-line styled tooltips (`Title` + concise explanation).

---

## 6. Mobile Companion Pairing (ISO QR & Tailscale CGNAT)

- `GET /api/v1/suite/qr.svg` generates deterministic, offline **ISO/IEC 18004 (Versions 1–10, ECC Level M, 4-module quiet zone)** high-contrast `#0b0e14` on `#ffffff` SVG codes.
- Network guard (`TailscaleAndQrEndpoints.IsLoopbackOrTailscale`) restricts incoming HTTP requests strictly to `127.0.0.1` loopback or optional Tailscale CGNAT (`100.64.0.0/10`) when `shouldAllowTailscaleBind` is enabled—blocking raw LAN and public internet clients.
- Because mobile browsers require HTTPS for installable service-worker PWAs outside `localhost`, `Mother` pairs with `tailscale serve` HTTPS (`:8500` -> `127.0.0.1:5100`) and guides operators cleanly in the QR drawer.

---

## 7. Acceptance Criteria

- [ ] Desktop shell maintains `0` horizontal overflow across `1344x821` desktop and `<= 820px` mobile viewports in dark, light, and system themes.
- [ ] `0`-app fresh boot renders `#fleet-empty-state` cleanly with zero console errors and passes `Fleet Doctor`.
- [ ] All four ergonomics shortcuts (`Ctrl+K`, `Ctrl+\``, `Ctrl+S`, `?`) and `Alt+1..9` outer tabs operate without page reloads.
- [ ] WebView2 missing-runtime fallback renders actionable browser-launch and download controls without crashing.
