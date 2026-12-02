# Operations Playbook — Timed Input Storyboards & Control Memory (`OPERATIONS.InputPlaybook.md`)

Companion Stage 2 E2E input reference for [`stage2_mother_e2e.py`](../tools/stage2_mother_e2e.py) and [`OPERATIONS.E2ECoverage.md`](OPERATIONS.E2ECoverage.md).

---

## 1. Automation Transport & Coordinate Mapping

- **Automation Endpoints (`DEBUG || MOTHER_TEST_AUTOMATION` only):** Both `Mother.Installer` (`InstallerWizardForm`) and `Mother.App` (`MainForm`) expose `Foundation.Automation` on loopback `--automation-port <int>` guarded by `--automation-token <tok>`. Plain Release builds fail closed with **`ExitCode = 2`**.
- **Tree & Input Routes:** Query `/v1/tree` for control `id`, `controlType`, `text`, `isVisible`, and `isEnabled`; drive clicks via `POST /v1/pointer` (`action: "click"`) and text input via `POST /v1/keyboard` (`action: "type"`).
- **WebView2 & WinForms Boundary:** `InstallerWizardForm` exposes native WinForms controls directly in `/v1/tree`; `MainForm` hosts the HTML/CSS/JS shell inside Microsoft Edge `WebView2`, so `stage2_mother_e2e.py` uses `--suite-tab` / `--window` startup routes plus `/api/v1/suite/*` assertions alongside top-level window focus and `IRenderSurfaceSnapshotProvider` (`POST /v1/snapshot`).

---

## 2. WinForms & WebView2 Control Quirks

1. **Checkbox Double-Toggle Prevention (`stage2_mother_e2e.py:282`):** On WinForms `CheckBox` controls (`chk_launch`, `chk_desk`) and `Details` toggles (`btn_det`), send off-client coordinates (`"x": 2000, "y": 2000`) in `POST /v1/pointer` so `WM_LBUTTONUP` and `Driver.PerformClick()` / `Checked` do not double-toggle the control state.
2. **Non-Blocking WebView2 Snapshot Rule:** Never call blocking `CoreWebView2.CapturePreviewAsync(...).GetAwaiter().GetResult()` inside `WindowSnapshotService`'s `Control.Invoke` UI callback (deadlocks WinForms STA). Wait for `/v1/snapshot` to produce a valid PNG (`width >= 400`, `height >= 300`, `sizeBytes > 6000`, `unique >= 12` sampled bytes).
3. **Install-Path Append Behavior:** `InstallerWizardForm`'s visible `TextBox` starts pre-populated with the base install path; sending `POST /v1/keyboard` (`"text": "Wiz"`) appends cleanly to form `...MotherWiz` without clearing first.

---

## 3. Settle Delays & Polling Windows

| Target Surface | Initial Settle (`min_wait_s`) | Poll / Completion Timeout | Notes |
| :--- | :---: | :---: | :--- |
| `InstallerWizardForm` (`stage2_01_setup_wizard.png`) | `0.8 s` | `20.0 s` snapshot / `300.0 s` install `Finish` | Wait for `Button` `"Finish"` with `isEnabled == true` before clicking exit. |
| `Mother.App` WebView2 Shell (`stage2_02`–`04`) | `2.5 s` | `25.0 s` health + snapshot | Wait for both `/api/v1/suite/health` and `/v1/health` `200` before extra checks and snapshot capture. |
| `exebox-stream` Live Streamer | `—` | `20 fps` (`:5005` WebSocket / `:5004` UDP check) | Always terminate child tree (`_terminate_tree`) in `finally` to prevent orphan processes. |

---

## 4. Proven Stage 2 Storyboard Beats (`v0.3.0`)

| Beat | Target Screen / Mode | Pre-Condition | Action Sequence | Post-Condition Assert |
| :--- | :--- | :--- | :--- | :--- |
| `B01` | Release Fail-Closed & Silent Lifecycle | Packaged `Mother.exe` & `Mother-Setup.exe` | Run `--automation-port`; then `--silent --install-dir ...`, `--verify --silent`, `--uninstall --silent --purge-data` | Automation exits `2`; install/verify/uninstall exit `0` and target `Mother.exe` removed. |
| `B02` | Setup Wizard (`stage2_01_setup_wizard.png`) | Automation `Setup.exe` `/v1/health` `200` | Click `Launch` & `Desktop` checkboxes (`2000,2000`), click `Details` (`2000,2000`), type `"Wiz"` in `TextBox`, snap PNG, click `Install Now` -> wait -> click `Finish` | Process exits `0`; `Mother.exe` & `app/Mother.App.exe` present; hive has `LastInstallBaseDir` + `MotherWiz`. |
| `B03` | 0-App Empty State (`stage2_02_empty_state.png`) | Installed `Mother.exe --window` | Verify `GET /api/v1/suite/apps` is `[]` and `POST /api/v1/suite/doctor/run` returns `"pass"`; click root tree node; snap PNG | Clean 0-app shell rendered (`1344x821` non-blank PNG). |
| `B04` | Mock App Tab & Settings PUT (`stage2_03_echo_app_tab.png`) | Local echo HTTP server + `echo-app.suite.manifest.json` | Launch `--suite-tab echo-app`; `POST /api/v1/suite/apps/reload`; `PUT /api/v1/suite/settings` (`v2`, `idleTimeoutMinutes: 35`); snap PNG | `echo-app` active; `data/config/settings.json` persists `schemaVersion: 2` and `idleTimeoutMinutes: 35`. |
| `B05` | Persisted Settings & Doctor (`stage2_04_settings_v2.png`) | Prior `PUT /api/v1/suite/settings` | Launch `--suite-tab route:settings`; verify `GET /api/v1/suite/settings`; snap PNG; run `--diagnose`; diff host snapshot | `settings.json` values match; `--diagnose` exits `0`; `hostDiffCount == 0`. |
