# Mother — Design Spoke: Updates, Containment & Future Peer Mesh

**Parent Hub:** [DESIGN.md](DESIGN.md)  
**Maturity:** `Draft` (`3-Mode Sandbox Containment` Implemented in `v0.3.0`; `Update Radar` & `Staged Updater` Scoped for `v0.5.0`–`v0.6.0`; `Peer Mesh` Full Horizon `v1.1.0`–`v2.0.0`)  
**Target Milestone:** `v0.5.0` -> `v2.0.0`  
**Last Updated:** 2026-12-02

---

## 1. Purpose & Design Goals

`Mother` should keep operators informed about new releases for `Mother` and its supervised suite apps without polling aggressively, leaking credentials, or ever surprising a running workflow with an unrequested restart. At the same time, every test, upgrade, and future multi-machine extension must enforce fail-closed containment so production data stays untouched until explicitly authorized.

---

## 2. Read-Only Update Radar (`v0.5.0` Target)

### Passive Check Policy
- **Opt-In & Off-Critical-Path:** Never polls GitHub inside the 5-second `HealthPollerService` loop. Checks run lazily on startup/manual trigger with a persisted `>= 6h` TTL per repository plus a manual-refresh cooldown.
- **Conditional HTTP (`ETag` / `If-None-Match`):** Uses `ETag` headers so unchanged repositories return `304 Not Modified` without burning API quota; respects `403 X-RateLimit-Reset` backoff gracefully and never surfaces unauthenticated `60 req/hr` exhaustion as a daemon error.
- **Optional DPAPI PAT:** Operators with many private/public repos can optionally store a GitHub token encrypted in `secrets.dpapi`.
- **Calm `Local-Only` State:** Registered apps whose `suite.manifest.json` omits `releaseRepo` / `updateFeedUrl` appear calmly in the Update Radar view as **`Local-Only (No Update Feed)`**—never flagged as warnings or errors.

---

## 3. Safe Opt-In Staged Updater & Auto-Rollback (`v0.6.0` Target)

### Operator-Explicit Update Rule
- `shouldAutoStagePatches` defaults to **`false`**.
- Even if an operator opts into background staging, **`Mother` ALWAYS requires an explicit operator click (`Apply Update Now` / `Apply & Restart`)** to install any update. Silent unattended restarts or binary overwrites are permanently out of scope.

### Transport, Verification & Quiesce Pipeline
```mermaid
flowchart LR
    Check["Update Radar\n(ETag / 304)"] --> Stage["SafeGithubHttpHandler\n(TLS 1.2+, SSRF Allowlist, Zip-Slip)"]
    Stage --> Disk["Pre-Flight Space Check\n(1.1x + 512 MB, .partial_<jobId>)"]
    Disk --> Verify["Verify SHA256SUMS.txt\n+ Authenticode Signature"]
    Verify --> Ready["Staged Ready\n(Await Operator 'Apply' Click)"]
    Ready --> Quiesce["Acquire .mother_update_<pid>.hklock\nDefer if Active Jobs or Locks > 0"]
    Quiesce --> Backup["Snapshot data/rollback/v<prev>/\n(VACUUM INTO + integrity_check + settings/manifests)"]
    Backup --> Trampoline["Detached Installer Outside JobObject\n(--silent --wait-pid <pid> --launch)"]
    Trampoline --> Probe{"Post-Upgrade\n/api/v1/suite/health?"}
    Probe -->|200 OK| Done["Clear pending-upgrade.json\nLog update_history"]
    Probe -->|Fail / Timeout| Rollback["Auto-Restore v<prev>\nSurface Recovery Alert"]
```

- **Transport Hardening (`SafeGithubHttpHandler`):** Enforces TLS 1.2+, HTTPS-only URLs, strict domain/redirect allowlists (`github.com` / `objects.githubusercontent.com`, rejecting private/link-local SSRF redirects), required `User-Agent`, and Zip-Slip path sanitization.
- **Fail-Closed File Locks (`WaitForTargetUnlocked`):** If target DLLs or WebView2 handles remain locked after graceful `shutdown` IPC, the installer aborts cleanly and preserves the working install rather than half-overwriting binaries.
- **Audit Trail (`0002_update_history.sql`):** Records staged, applied, deferred, and rolled-back upgrade attempts in SQLite alongside `data\updates\pending-upgrade.json`.

---

## 4. Three-Mode Containment & Deterministic Exit Codes

| Mode | Trigger | Registry & Folder Routing | Escape / Guard Behavior |
| :--- | :--- | :--- | :--- |
| **Stage 1 (Unit/Integration)** | `APP_ISOLATED_TEST=1` or non-default `--data-dir` | `NoOpPlatformRegistry`; isolated IPC mutex/pipe hash; host drives/scheduler/sleep suppressed. | Throws/exits `3` on containment escape. |
| **Stage 2 (4-Drive Sandbox)** | `FOUNDATION_SANDBOX_ROOT` + `SANDBOX_*_DRIVE` (without `APP_ISOLATED_TEST=1`) | `JsonHivePlatformRegistry` (`registry.hive.json`); `KnownFolderPaths`; sandboxed `Programs\` only. | Fails closed with `ExitCode = 3` on any path outside sandbox root. |
| **Production** | Standard launch | Live HKCU, `\Mother_Watchdog`, DPAPI secrets, `127.0.0.1:5100` (+ optional Tailscale CGNAT). | Release binaries strip test automation (`ExitCode = 2` on `--automation-*`). |

---

## 5. Future Horizon: Peer-to-Peer LAN/Tailscale Mesh (`v1.1.0` -> `v2.0.0`)

To describe what `Mother` **could become someday** after `v1.0.0` stabilizes single-workstation operations:

- **Architecture Principle — Decentralized P2P Mesh Over Tailscale/LAN Only:** Peer `Mother` nodes communicate directly machine-to-machine over Tailscale tailnet (`100.64.0.0/10`) or trusted local LAN. There is **no central cloud server**, **no external account requirement**, and **no public WAN exposure**.
- **Phase 1 (`v1.1.0` — Read-Only Multi-Node Telemetry Aggregation):**
  - Each workstation's `Mother` remains autonomous (`127.0.0.1:5100`).
  - Opt-in peer cards display read-only health, uptime, drive capacity, active `.hklock` holders, and scheduled job queues from paired peer nodes in one unified fleet timeline.
- **Phase 2 (`v2.0.0` — Opt-In Peer Cold-Wake & Shared NAS Arbitration):**
  - Workstations sharing a NAS/SMB mount can exchange distributed `.hklock` lease intents so Workstation A does not schedule a heavy library pass against a shared NAS volume while Workstation B is writing to it.
  - Operators can trigger opt-in remote Cold-Wake on a peer `Mother` node (for example, waking a dedicated media/encoder box) while keeping local power policies and explicit update approvals strictly per-host.

---

## 6. Open Questions & Acceptance Criteria

- `[OPEN: Peer-to-peer LAN/Tailscale node discovery protocol (manual peer list + QR vs mDNS/Tailscale API) (Target: v1.1.0)]`

### Acceptance Criteria
- [ ] Update Radar handles `304 Not Modified`, `403` rate-limit backoff, offline mode, and `Local-Only` apps without errors or blocking health polling.
- [ ] Tampered `SHA256SUMS.txt`, invalid Authenticode signatures, non-HTTPS/SSRF redirects, Zip-Slip paths, and active `.hklock` holds fail closed before staging or applying updates.
- [ ] Simulated unhealthy post-upgrade boots restore `data\rollback\v<prev>\` automatically, preserving `mother.db` rows and `data\config\settings.json`.
