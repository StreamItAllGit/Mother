# Project Charter: Mother

- **Studio / Group:** `Personal`
- **Project Lead:** `Stream`
- **Role & Cluster:** `product` · `Mother Suite` (`SIS`, `v0.3.0`)
- **Last Reviewed:** `2026-11-30`

---

## 1. Identity & Mission

A universal, pluggable Windows suite daemon, reverse-proxy API gateway, and disk I/O traffic cop that coordinates background worker apps through a single tray icon and web shell.

### Core Value Pillars
- **Single Tray Sentinel & 4-Mode UI:** Hosts `0..N` dynamically discovered apps inside one Titanium Sky (`#38bdf8`) WebView2 shell (with interactive browser fallback if WebView2 runtime is absent), dynamic tab switching (`Alt+1..9`), standalone pop-out windows (`--window`), browser tabs (`--browser`), and a responsive mobile PWA.
- **Autonomous Cold-Wake & Idle Hibernation:** Keeps `Cold` (`on-demand`) apps at `0 MB` RAM until requested via UI, API, or `schedules[]`, then hibernates them automatically once idle; headless workers (`internalPort <= 0`) fail closed cleanly with `503 NO_HTTP_ENDPOINT`.
- **Disk Traffic Cop & Coexistence Broker:** Inspects PID-safe `.hklock` sentinels to purge stale locks, defers colliding schedules (`POST /api/v1/scheduler/defer`), and aligns shared storage presets via `.coexistence.json` (`schemaVersion: 2`).
- **Safe Post-Run Power Coordinator:** Inhibits OS sleep until every supervised app reports zero active/queued jobs and zero live locks, then starts a 60-second cancellable countdown before `Sleep` or `Shutdown`.
- **Offline QR Pairing, Doctor & Settings v2 Rollback:** Includes offline ISO/IEC 18004 SVG QR pairing (`/api/v1/suite/qr.svg`), a docked `Ctrl+\`` diagnostic terminal, SQLite WAL telemetry with `VACUUM INTO` backups, non-destructive `data/config/settings.json` (`schemaVersion: 2`) migration, and a 20-snapshot rollback history (`Ctrl+S`).

---

## 2. Explicit Non-Goals & Hard Boundaries

1. **Production & Data Isolation:** Automated tests and development runs execute strictly against isolated temporary directories (`--data-dir`, `--config`, `--log-dir`, `--port 0`) without mutating live user deployments.
2. **Zero Scope Creep Inside Active Milestones:** Secondary ideas and post-milestone enhancements route to Upcoming Milestones or the Icebox in [ROADMAP.md](ROADMAP.md) rather than destabilizing active builds.
3. **Zero Silent Secret or PII Exposure:** Credentials, tokens, and workstation-private paths remain strictly outside version control and release packages.

---

## 3. Engineering & Design Heuristics

- Reuse proven studio SDKs (`Foundation`, `OddlotKit`, `reEngine`) and clean modular slices (`<= 250–400` code-only SLOC) before introducing net-new infrastructure.
- Keep documentation (`README.md`, `FEATURES.md`, `ROADMAP.md`, `CHANGELOG.md`, and `Dev/docs/`) synchronized in lockstep with shipped code on every version cut.

---

## Department Ownership & Delegation (Tier 3 Project Roster)

Inherits Tier 1 (`47_DEPARTMENTS_AND_OWNERSHIP.md`) and Studio Tier 2 (`Personal/_PersonalBible/P08_DEPARTMENTS_AND_OWNERSHIP.md`). Strictly 1 Accountable Lead per active department; unused departments carry an explicit `N/A` reason.

| ID | Department | 1 Accountable Lead | Delegated Sub-Duties & Helpers |
| :--- | :--- | :--- | :--- |
| `DEP-01` | Executive Vision & Governance (EXEC) | Stream | Portfolio ops rollup & compliance prep (Miles) |
| `DEP-02` | Project Management & Scheduling (PM) | Stream | Milestone pacing & state parity (Miles) |
| `DEP-03` | Research, R&D & Prior Art (RND) | Miles | Genre/product direction & greenlight calls (Stream) |
| `DEP-04` | Product & Game Design (DESIGN) | Stream | Living DESIGN*.md stewardship & systems math (Miles) |
| `DEP-05` | World, Narrative & Copy (NARRATIVE) | Stream | Copy drafting, _TellusBible lockstep & anti-slop review (Miles) |
| `DEP-06` | Visual Art & Brand (ART) | Stream | Asset pipelines, lossless renders & budgets (Miles) |
| `DEP-07` | Audio & AV Signal (AUDIO) | Miles | Creative audio & music taste sign-off (Stream) |
| `DEP-08` | UI/UX & Controls (UX) | Miles | Layout, feel & accessibility sign-off (Stream) |
| `DEP-09` | Systems & Software Architecture (ARCH) | Miles | Architectural scope & boundary review (Stream) |
| `DEP-10` | Core Engineering & Builds (ENG) | Miles | Zero-warning 250/400/600 SLOC builds; milestone sign-off (Stream) |
| `DEP-11` | Data, Schemas & Persistence (DATA) | Miles | Schema collision /grill-me decisions (Stream) |
| `DEP-12` | Performance & Optimization (PERF) | Miles | Target hardware & performance budget sign-off (Stream) |
| `DEP-13` | Quality Assurance & Testing (QA) | Miles | Stage 2 Sandbox E2E & 2-tier logs; v1.0.0 playtest sign-off (Stream) |
| `DEP-14` | Security, Clean-Room & Bible Gates (SEC_GOV) | Miles | Public visibility flips & exception sign-off (Stream) |
| `DEP-15` | Release Engineering & Packaging (REL) | Miles | Release push approval on gated/public repos (Stream) |
| `DEP-16` | Documentation & Knowledge (DOCS) | Miles | Root Quartet, Manual Shelf & manual Notion syncs (Stream) |
| `DEP-17` | Website & Storefronts (WEB_STORE) | Miles | Storefront pricing & reveal approval (Stream) |
| `DEP-18` | Marketing, Positioning & PR (MKT) | Miles | Trailers, positioning & Reveal Gate sign-off (Stream) |
| `DEP-19` | Socials, Community & Merch (SOC_COMM) | Miles | Explicit publish/blast & merch SKU approval (Stream) |
| `DEP-20` | Pre-Launch Analysis & Readiness (PRE_LAUNCH) | Miles | Final launch Go/No-Go decision (Stream) |
| `DEP-21` | Post-Launch Analysis & Live Support (POST_LAUNCH) | Miles | Minor/major roadmap prioritization (Stream) |
| `DEP-22` | Legal, Finance & Business Ops (BIZ_LEGAL) | Miles | Bank/payout execution, filings & legal signatures (Stream) |
