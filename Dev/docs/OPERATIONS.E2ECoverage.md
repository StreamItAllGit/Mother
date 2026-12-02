# Operations Coverage Ledger — Stage 2 E2E (`OPERATIONS.E2ECoverage.md`)

> **Machine-Readable Ledger:** `Dev\docs\tests\e2e_coverage.json` (gitignored) | **Perf History:** `Dev\docs\tests\e2e_perf_history.json` (gitignored) | **Last E2E Seed:** `20261119` (`v0.3.0`)

Tracks interactive UI routes, topbar/dialog controls, CLI/installer modes, and shipped `FEATURES.md` capabilities for **Mother**. Surfaces driven in [`0.3.0.2026-11-19.-.stage2-sandbox-e2e-receipt.json`](reports/0.3.0.2026-11-19.-.stage2-sandbox-e2e-receipt.json) are marked `VERIFIED` unless linked source files changed locally (`STALE_DIFF`).

---

## 1. Summary Counts

| Total Inventoried | `VERIFIED` | `STALE_DIFF` | `UNTESTED` | `FAILED` | Last Random Seed | Overdue Perf Checks (`>= 3` runs / `> 14d`) |
| :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| `16` | `4` | `3` | `9` | `0` | `20261119` | `0` *(first perf baseline pending next `/e2e-qa` run)* |

---

## 2. Installer, CLI & Daemon Entrypoints

| `surfaceId` | Mode / Entrypoint | Linked Evidence / Files | Status | Last Verified |
| :--- | :--- | :--- | :---: | :--- |
| `installer.wizard_v2` | `InstallerWizardForm` (`Foundation.Automation` pointer + keyboard) | `Dev/Mother.Installer/{Program.cs,MotherInstallerRunner.cs,installer.manifest.json}` | `VERIFIED` | `v0.3.0` (`2026-11-19`) |
| `installer.silent_lifecycle` | `Mother-Setup-v0.3.0-win-x64.exe` (`--silent`, `--verify`, `--uninstall --purge-data`) | `Dev/Mother.Installer/{Program.cs,MotherInstallerRunner.cs}` | `VERIFIED` | `v0.3.0` (`2026-11-19`) |
| `cli.release_automation_fail_closed` | Release `ExitCode = 2` on `--automation-port` (`Mother.exe` & `Setup.exe`) | `Dev/Mother.App/Program.cs`, `Dev/Mother.Installer/Program.cs` | `VERIFIED` | `v0.3.0` (`2026-11-19`) |
| `cli.diagnose` | `Mother.exe --diagnose` (`Fleet Doctor` JSON `"overall": "pass"`) | `Dev/Mother.Core/Features/Doctor/FleetDoctorService.cs`, `Dev/Mother.App/Program.cs` | `VERIFIED` | `v0.3.0` (`2026-11-19`) |
| `mode.tray_and_browser_launch` | `--tray-only`, `--browser`, single-instance tray sentinel | `Dev/Mother.App/TrayHostContext.cs`, `Dev/Mother.Launcher/Program.cs` | `UNTESTED` | `—` |

---

## 3. Web Shell Routes & Sister Tab Surfaces

| `surfaceId` | Route / Tab | Selector / Flag | Status | Last Verified |
| :--- | :--- | :--- | :---: | :--- |
| `route.fleet_empty_state` | Fleet Overview (`0`-App Empty State) | `button[data-route="fleet"]`, `--window` | `STALE_DIFF` | `v0.3.0` (`2026-11-19`) |
| `tab.sister_app_proxy` | Dynamic Sister App Tab (`echo-app`) | `#app-tab-strip`, `#sister-frame`, `--suite-tab echo-app` | `STALE_DIFF` | `v0.3.0` (`2026-11-19`) |
| `route.settings_v2` | Suite Settings (`schemaVersion: 2`) | `button[data-route="settings"]`, `--suite-tab route:settings` | `STALE_DIFF` | `v0.3.0` (`2026-11-19`) |
| `route.traffic_cop` | Traffic Cop & Coexistence | `button[data-route="traffic-cop"]` | `UNTESTED` | `—` |
| `route.doctor_power` | Doctor & Power | `button[data-route="doctor"]` | `UNTESTED` | `—` |
| `mode.mobile_pwa_nav` | Mobile PWA Bottom Navigation (`<= 820px`) | `#mobile-bottom-nav`, `manifest.webmanifest`, `sw.js` | `UNTESTED` | `—` |

---

## 4. Shell Controls, Dialogs & Terminal

| `surfaceId` | Control / Feature | DOM Selector | Status | Last Verified |
| :--- | :--- | :--- | :---: | :--- |
| `control.omni_search_dialog` | Omni-Search Palette (`Ctrl+K`) | `#btn-omni-search`, `#omni-dialog` | `UNTESTED` | `—` |
| `control.hotkeys_dialog` | Keyboard Shortcuts (`?`) | `#btn-hotkeys`, `#hotkey-dialog` | `UNTESTED` | `—` |
| `control.docked_terminal` | Docked Diagnostic Terminal (`Ctrl+\``) | `#terminal-host` | `UNTESTED` | `—` |
| `control.qr_access_modal` | Offline ISO/IEC 18004 SVG QR Drawer | `#btn-qr-access`, `#detail-drawer` | `UNTESTED` | `—` |
| `control.stop_all_button` | Topbar Emergency `Stop All` | `#btn-stop-all` | `UNTESTED` | `—` |

---

## 5. Next `/e2e-qa` Focus

1. Re-verify the `3` `STALE_DIFF` routes (`route.fleet_empty_state`, `tab.sister_app_proxy`, `route.settings_v2`) once pending `Mother.Core` / `Mother.Server` edits are tested.
2. Expand `Dev\tools\stage2_mother_e2e.py` to exercise the `9` `UNTESTED` interactive surfaces (`traffic-cop`, `doctor`, `omni-dialog`, `hotkey-dialog`, `terminal-host`, `qr-access`, `stop-all`, `mobile-bottom-nav`, `--tray-only`/`--browser`) and populate host-load-banded metrics in `Dev\docs\tests\e2e_perf_history.json`.
