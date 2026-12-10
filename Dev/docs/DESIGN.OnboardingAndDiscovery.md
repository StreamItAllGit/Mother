# Mother — Design Spoke: Zero-Update Onboarding, Discovery & Security

**Parent Hub:** [DESIGN.md](DESIGN.md)  
**Maturity:** `Active Living Spec` (`v0.3.0` Precedence & Empty State Implemented · `v0.4.0` Dynamic Onboarding & Guards Locked)  
**Target Milestone:** `v0.3.0` -> `v0.4.0`  
**Last Updated:** 2026-12-02

---

## 1. Purpose & Design Goals

Any manifest-compliant HTTP daemon or headless CLI worker should integrate with `Mother` **without editing or recompiling `Mother`**. Registration and discovery must remain deterministic, support live background installation/removal of sister apps without manual restarts, and reject untrusted paths, shell injection, or cross-origin requests before spawning child processes.

---

## 2. Manifest Discovery Precedence & Schema Normalization

`ManifestRegistryService` evaluates manifest sources in strict **highest-to-lowest first-wins (`TryAdd` by lowercase `appId`)** precedence:

| Priority | Source | Mode Behavior |
| :---: | :--- | :--- |
| **1 (Highest)** | `<DataDir>\manifests\*.json` | Operator-managed and `+ Register App` entries; always overrides auto-discovered installs. |
| **2** | `<ProgramsRoot>\<App>\` (`suite.manifest.json`, `mother.manifest.json`, or `app\...`) | Shared suite umbrella directory (`<DataDir>\mock-apps` in isolated test mode). |
| **3** | Registry (`HKCU\Software\StreamItAll\Mother\Apps\*\InstallDir`) | Reads isolated hive in Stage 2 sandbox, live HKCU in prod, suppressed in Stage 1 tests. |
| **4** | `MotherSettings.CustomManifestRoots` | Operator-configured custom roots; validated against sandbox/isolation boundaries. |
| **5 (Lowest)** | Legacy `<Drive>:\Programs\<App>\` | Read-only legacy fallback; strictly skipped from probing host drives during isolated/sandbox runs. |

- **Dual-Schema Compatibility:** Normalizes `suite.manifest.json` (`schemaVersion: 2`, `camelCase`) and legacy `mother.manifest.json` (`v1`, `snake_case`, mapping `always-on` -> `warm` and `on-demand` -> `cold`).
- **Canonical Path Keys:** Registration writers persist canonical `targetInstallDir` and `productionSubpath` keys (never writing legacy `installDir` aliases, while preserving read tolerance).

---

## 3. Live Auto-Discovery Behavior (Hot-Install & Removal)

When a sister app installer drops or updates a manifest while `Mother` is already running:

1. **Debounced Filesystem Watch + Fallback Poll:** Watch `<DataDir>\manifests\` and `<ProgramsRoot>` with a `~500ms` debounce window, backed by a low-frequency periodic check (e.g., `30s`) inside the background supervision loop so registry/drive changes never go unnoticed.
2. **Diff & Non-Disruptive Sync:** When the resolved app set or manifest versions change, call `Supervisor.SyncManifests(...)`—gracefully draining/stopping any removed worker before dropping it from active supervision (`_children`) so zero orphan child processes remain.
3. **Live UI Update + Subtle Toast:** Broadcast an SSE `fleet_changed` event (`app_status` / fleet refresh) so `Fleet Overview` and the outer tab strip update immediately without a manual reload, accompanied by a non-intrusive toast notification announcing the newly discovered or removed app.

---

## 4. `+ Register App` Hybrid Drawer, CLI & REST Flows

### UI Onboarding Flow (`+ Register App` Right Drawer)
Clicking **`+ Register App`** (from `Fleet Overview` header or the `#fleet-empty-state` onboarding card) opens a hybrid slide-over drawer supporting two seamless entry paths in one surface:
1. **Import / Paste Existing Manifest:** Pick a local `suite.manifest.json` file/folder or paste JSON directly to auto-populate fields.
2. **Guided Form Builder (for generic/CLI tools like `demo-worker`, `media-tool`):** Fill structured fields (`appId`, `name`, `targetInstallDir`, `executable`, `workerArgs`, `internalPort` or `0` for headless CLI, `residency`: `warm`/`cold`/`disabled`, `brandAccent` hex, optional `icon`, `targetDrives`, `sharedMounts`).
3. **Live Validation & Preview:** Shows real-time `ManifestValidator` pass/fail checks and a read-only JSON preview of the normalized `v2` manifest before saving to `<DataDir>\manifests\<appId>.json`.

### CLI & REST Registration Contracts
- **CLI Verbs:**
  - `--validate-manifest <path>` — Validates a candidate manifest offline and prints structured diagnostics (`ExitCode 0` valid, `2` invalid).
  - `--register-app <path>` — Validates and writes normalized `<DataDir>\manifests\<appId>.json` (`targetInstallDir` containment enforced).
  - `--unregister-app <appId>` — Removes managed `<DataDir>\manifests\<appId>.json` cleanly.
- **REST Endpoints:**
  - `POST /api/v1/suite/apps/register` — Validates body via `ManifestValidator`, persists `<DataDir>\manifests\<appId>.json`, reloads registry, syncs `ProcessSupervisor`, and returns `201`/`200` (or `400 VALIDATION_FAILED` with 3-part remediation details).
  - `DELETE /api/v1/suite/apps/{appId}` — If managed in `<DataDir>\manifests\`, gracefully drains/stops any running worker first, deletes the managed JSON, and updates the fleet. If the app was auto-discovered externally from `ProgramsRoot` / HKCU, the API refuses deletion with **`409 MANAGED_EXTERNALLY`** (advising `residency = disabled`), while the UI presents **`Disable`** rather than **`Delete`** on externally managed rows.

---

## 5. Security, Containment & Launch Guardrails

Before exposing runtime app registration, every candidate manifest and mutating API call passes strict fail-closed validation:

1. **`ManifestValidator` Rules:**
   - **Slug Regex:** `appId` must match `^[a-z0-9][a-z0-9-]{1,31}$` (blocks traversal, spaces, uppercase drift, reserved names like `mother`).
   - **Path Containment:** Rejects UNC paths (`\\...`), `..` traversal segments, and executables resolving outside `targetInstallDir` unless explicitly allowlisted as a runtime binary (`python`, `python3`, `py`, `node`, `dotnet`) whose entry script resolves inside `targetInstallDir`.
   - **Shell & Injection Rejection:** Rejects shell interpreters (`cmd`, `cmd.exe`, `powershell`, `pwsh`, `mshta`, `rundll32`, `wscript`, `cscript`) as `executable` and blocks shell metacharacters (`&`, `|`, `;`, `>`, `<`, `` ` ``, `$()`, `%...%` command chains) in `executable` and `workerArgs`.
   - **Port Guard:** Rejects `internalPort == motherPort` (self-proxy loop), negative ports below `0`, and privileged/invalid non-zero ports (`1..1023`), while permitting `0` (`internalPort <= 0`) for headless CLI workers.
2. **`WorkerLaunchCommandBuilder` Hardening:**
   - Neutralizes legacy `cmd.exe /c` batch wrappers and validates working directory containment before `Process.Start`.
   - Passes `--managed-by-mother --bind 127.0.0.1 --port <effectivePort>` cleanly for HTTP workers; returns `503 NO_HTTP_ENDPOINT` on HTTP proxy routes when `effectivePort <= 0`.
3. **`LoopbackCsrfGuardMiddleware`:**
   - Validates `Host` and `Origin` (or `Referer` when `Origin` is absent on same-origin calls) on all mutating `/api/v1/*` routes (`POST`, `PUT`, `PATCH`, `DELETE`), allowing only `127.0.0.1:<port>`, `localhost:<port>`, or configured Tailscale Serve origin—blocking cross-site browser requests with `403 CSRF_ORIGIN_REJECTED`.

---

## 6. Locked Decisions & Acceptance Criteria

- **Tab Icon Policy (`Q-01`, Locked `2026-12-09`):** Allow either a short Unicode glyph (`<= 4` grapheme clusters) or a local relative `.png`/`.svg` asset inside `targetInstallDir` (`<= 64 KB`), served through `/api/v1/suite/apps/{appId}/icon` with `Content-Security-Policy: sandbox` and `X-Content-Type-Options: nosniff` (remote `http(s)://` URLs and oversized data URIs rejected).

### Acceptance Criteria
- [ ] Path traversal, UNC executables, `cmd.exe`/`powershell.exe`, command-metacharacter injection, `internalPort == motherPort`, and cross-origin `POST`/`DELETE` requests fail closed (`400` / `403` / `ExitCode 2`).
- [ ] Unregistering a running managed app drains its worker process cleanly (`0` orphan processes) while auto-discovered sibling apps return `409 MANAGED_EXTERNALLY`.
- [ ] Installing or registering a valid app updates the Fleet Overview and dynamic `Alt+1..9` tabs live and persists across daemon restarts.
