# Mother — Design Spoke: Coexistence, Supervision & Post-Run Power

**Parent Hub:** [DESIGN.md](DESIGN.md)  
**Maturity:** `Active Living Spec` (`v0.3.0` Core Implemented · `v0.5.0` Multi-App Scale Hardening Scoped)  
**Target Milestone:** `v0.3.0` -> `v0.5.0`  
**Last Updated:** 2026-12-02

---

## 1. Purpose & Design Goals

Background suite apps often compete for the same physical drives, CPU/GPU headroom, and overnight OS sleep windows. `Mother` acts as the impartial arbiter: keeping on-demand workers asleep at `0 MB` RAM until needed, preventing concurrent heavy disk thrashing via PID-safe `.hklock` sentinels, and ensuring Windows never sleeps mid-job or stays awake needlessly after all work finishes.

---

## 2. Process Residency, Single-Flight Cold-Wake & Crash Circuit Breaker

| Residency Mode | Startup Behavior | Proxy / Schedule Trigger | Idle Behavior |
| :--- | :--- | :--- | :--- |
| **`warm`** (`always-on`) | Starts with `Mother` daemon. | Always ready on `127.0.0.1:<port>`. | Stays running; restarts up to breaker limit on crash. |
| **`cold`** (`on-demand`) | Remains stopped (`0 MB` RAM). | Wakes on tab click, `/app/<id>/` or `/api/v1/apps/<id>/*` request, `Wake` CTA, or `schedules[]`. | Hibernates gracefully (`5s` drain) after `idleTimeoutMinutes` (`15m` default) at `0` active/queued jobs. |
| **`disabled`** | Stopped; never launched. | Returns `503 APP_DISABLED` on proxy calls; schedules skipped. | Remains stopped. |

### Reliability & Scale Contracts
- **Windows Job Object Containment (`JobObjectGuard`):** Supervised workers run inside `Mother`'s Job Object so parent crashes cannot leave orphan background daemons—while parallel `StopAllAsync` (`Task.WhenAll`) ensures all workers get a clean graceful drain window before `MotherRuntime.Dispose()` (`1500ms` budget) exits.
- **Single-Flight Cold-Wake Locking:** Concurrent HTTP/API/UI/schedule wake requests for the same `appId` serialize behind a per-app `SemaphoreSlim` so two requests never double-spawn the same worker.
- **3x/60s Crash-Loop Circuit Breaker:** Three worker exits within `60s` open the circuit breaker (`error` state, diagnostic alert raised), pausing auto-restarts until the operator remedies the fault and runs manual `wake <appId>`.
- **Long-Lived SSE Proxy Streaming:** Reverse-proxied SSE streams bypass short 30-second HTTP request timeouts while bounding request-body buffering.

---

## 3. Monotonic UTC Scheduler & Drive Traffic Cop

### `schedules[]` & `runIfMissed`
- Each manifest may declare `schedules[]` entries evaluated in monotonic UTC (`scheduler-state.json`).
- If a scheduled window is missed while the workstation or daemon was offline and `runIfMissed: true`, `Mother` triggers a catch-up wake once coexistence checks pass.
- If a scheduled Cold-Wake fails (e.g., transient startup error or lock contention), `Mother` preserves retry eligibility rather than prematurely advancing `NextRunAtUtc`.

### PID-Safe `.hklock` Arbitrator & Schedule Deferrals
- **Lock Sentinel Format (`<TargetDir>\.<app-id>_<pid>.hklock`):** JSON envelope (`schemaVersion: 1`) recording `pid`, `processStartTimeUtc`, `appId`, `jobId`, `driveMount`, and `acquiredAtUtc`.
- **Live vs. Stale Classification (`HkLockScanner`):** Cross-checks `pid` + `processStartTimeUtc` against live OS processes; dead-PID sentinels are marked `STALE` and safely purged via `Purge Stale Locks` (`POST /api/v1/suite/traffic-cop/purge-stale` or `purge-stale` terminal command), while live locks remain strictly protected.
- **Multi-Drive Scanning:** Scans configured `TargetDrives` roots as well as shared mounts so drive-root locks on removable/storage volumes block conflicting scheduled wakes (`POST /api/v1/scheduler/defer` -> SQLite `schedule_deferrals`).

---

## 4. Coexistence Broker (`.coexistence.json` `v2`)

`FleetCoexistenceArbitrator` continuously evaluates four conflict classes across registered apps:
1. **`PortCollision`:** Two active/configured apps claiming identical loopback ports.
2. **`MutualExclusion`:** Apps declaring `mutuallyExclusiveWith` trying to run simultaneously.
3. **`DriveMountLock`:** An app targeting a drive or `sharedMounts` path currently locked by a peer `.hklock`.
4. **`SettingsDrift`:** Shared storage/schedule presets diverging across apps sharing a root directory.

- **1-Click `Apply Safe-Stagger`:** Writes `<SharedRoot>\.coexistence.json` (`schemaVersion: 2`, `appliedPreset`, `settingsDrift: false`, `targetAppIds` sorted lowercase distinct list of active discovered `appId`s) without hardcoding any fixed suite members.

---

## 5. Post-Run Power Coordinator, Watchdog & Notifications

### Safe Post-Run Power State Machine
```mermaid
stateDiagram-v2
    [*] --> StayAwake
    StayAwake --> Armed: Operator selects Sleep or Shutdown
    Armed --> Inhibited: Active jobs > 0 OR live .hklock > 0
    Inhibited --> IdleWait: All jobs == 0 AND live locks == 0
    IdleWait --> Countdown60s: postRunIdleSeconds elapsed cleanly
    IdleWait --> Inhibited: New job or .hklock appears
    Countdown60s --> Inhibited: New job or .hklock appears
    Countdown60s --> StayAwake: Operator clicks Cancel Countdown or Stop All
    Countdown60s --> ExecutePower: 60s expires cleanly (Sleep / Shutdown)
```

- **Isolation Guard:** In Stage 1 (`APP_ISOLATED_TEST=1`) or Stage 2 (`FOUNDATION_SANDBOX_ROOT`) or `--dry-run`, OS sleep inhibition and final `Sleep`/`Shutdown` transitions are simulated cleanly without affecting the host workstation.
- **Master Watchdog (`\Mother_Watchdog`):** `Mother` owns a single Windows Task Scheduler recovery task replacing per-app watchdogs.
- **Unified Notifications:** Dispatches Windows tray balloon toasts (`shouldShowDesktopToasts`) and optional Discord webhook embeds (`shouldSendDiscordWebhooks` + `discordWebhookUrl`) colored by accent, logged in `notification_history` (live outbound HTTP suppressed in isolated/sandbox/dry-run modes).

---

## 6. Fleet System Doctor & DPAPI Vault Metadata Inspector

- **`Fleet Doctor` (`POST /api/v1/suite/doctor/run` / `--diagnose`):**
  - Verifies SQLite WAL `PRAGMA quick_check` + `PRAGMA user_version`, `Foundation` SDK manifest, discovered manifest validity (`"pass"` even at `0` apps), stale `.hklock` count, `\Mother_Watchdog` status, and crash bundle count.
  - Exposes 1-click **`Backup DB`** (`VACUUM INTO`), **`Export Bundle`** (zero-PII `.zip` with logs, sanitized config, and diagnostics), and **`Auto-Repair`** (registers watchdog + purges stale locks).
- **DPAPI Vault Inspector (`GET /api/v1/suite/secrets/metadata`):**
  - Inspects `secrets.dpapi` vault metadata (`vaultPath`, `appId`, `keyName`, byte size, last modified UTC) across `Mother` and discovered apps—**never** decrypting or exposing secret values over HTTP or in logs.

---

## 7. Open Questions & Acceptance Criteria

- `[OPEN: Multi-drive .hklock polling interval vs FileSystemWatcher overhead on removable drives that spin down when idle (Target: v0.5.0)]`

### Acceptance Criteria
- [ ] Simultaneous Cold-Wake requests for the same `appId` spawn strictly one worker process.
- [ ] Live `.hklock` sentinels defer colliding schedules (`409 COEXISTENCE_CONFLICT` on conflicting wakes) while dead-PID stale locks purge cleanly without deleting live locks.
- [ ] Post-Run Power Coordinator inhibits sleep while any app has active jobs/locks, runs a full cancellable 60-second countdown once idle, and never triggers real host sleep during isolated/sandbox runs.
